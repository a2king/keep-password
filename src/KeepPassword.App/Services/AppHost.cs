using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using KeepPassword.App.Platform;
using KeepPassword.App.Views;
using KeepPassword.Core.Autofill;
using KeepPassword.Core.Install;
using KeepPassword.Core.Messaging;
using KeepPassword.Core.Security;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Services;

public sealed class AppHost : IDisposable
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly VaultStore _store = new();
    private readonly VaultLocation _location = new();
    private readonly IPasswordFieldDetector _detector;
    private readonly ICredentialFiller _filler;
    private readonly NativeMessagingServer _server;
    private readonly AutofillGate _gate = new();
    private readonly AutoLockMonitor _autoLock;
    private readonly InstanceActivation _activation;
    private readonly CloudSyncCoordinator _cloudSync = new();
    private VaultSession? _session;
    private int _sessionVersion;
    private MainWindow? _main;
    private QuickSearchWindow? _quickSearch;
    private (string Path, IReadOnlyList<QuickSearchIndex> Entries)? _lockedSearchIndex;
    private Platform.Mac.MacOsFocusWatcher? _macFocusWatcher;
    private bool _hotkeyPaused;
    private bool _hotkeyBusy;
    private bool _trayReady;
    private bool _locking;
    private volatile bool _exiting;

    public AppHost(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
        _detector = PlatformAutofill.CreateDetector();
        _filler = PlatformAutofill.CreateFiller();
        _server = new NativeMessagingServer(HandleMessageAsync);
        _autoLock = new AutoLockMonitor(() => LockVault(automatic: true));
        _activation = new InstanceActivation();
        if (!_activation.IsPrimary)
        {
            _exiting = true;
        }
    }

    public void Start()
    {
        if (_exiting)
        {
            _activation.SignalActivate();
            // 这里还在框架初始化阶段，消息循环尚未开始；此时直接 Shutdown 会让随后启动的循环抛出
            // “Dispatcher shut down”并崩溃退出。排队到循环开始后再退出。
            Dispatcher.UIThread.Post(() => _desktop.Shutdown());
            return;
        }

        _activation.StartListening(ShowFromTray);
        if (OperatingSystem.IsMacOS())
            Platform.Mac.MacBrowserRegistration.Current.Check(repair: true);
        else
            NativeHostRegistration.TryRegisterInstalledHost();
        InstallTray();
        _server.Start();
        AppUpdateService.ExitApplication = Shutdown;
        try
        {
            ShowShell();
        }
        catch (Exception)
        {
            Shutdown();
            return;
        }

        InstallShortcuts();
        ShortcutPreferences.Changed += OnShortcutPreferencesChanged;
        if (OperatingSystem.IsMacOS())
        {
            InstallMacFocusWatcher();
            InstallMacReopen();
            InstallMacSettingsMenu();
        }

        _ = AppUpdateService.SilentCheckAsync();
    }

    private void InstallMacFocusWatcher()
    {
        if (!_detector.IsSupported)
        {
            return;
        }

        try
        {
            Platform.Mac.MacOsPasswordFieldDetector.EnsureAccessibility(prompt: false);
            var watcher = new Platform.Mac.MacOsFocusWatcher(_detector);
            watcher.PasswordFieldFocused += field =>
                Dispatcher.UIThread.Post(() => _ = OnMacPasswordFocusedAsync(field));
            _macFocusWatcher = watcher;
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            _macFocusWatcher = null;
        }
    }

    private async Task OnMacPasswordFocusedAsync(DetectedPasswordField field)
    {
        if (_hotkeyPaused || _hotkeyBusy || _locking || _exiting)
        {
            return;
        }

        if (_session is not { IsUnlocked: true })
        {
            return;
        }

        if (!Platform.Mac.MacOsPasswordFieldDetector.EnsureAccessibility(prompt: false))
        {
            return;
        }

        _hotkeyBusy = true;
        SetMacFocusWatcherPaused(true);
        try
        {
            await OnDesktopFieldAsync(field);
        }
        finally
        {
            _hotkeyBusy = false;
            _macFocusWatcher?.ResetOffer(field.FieldKey);
            SetMacFocusWatcherPaused(_hotkeyPaused);
        }
    }

    private void SetMacFocusWatcherPaused(bool paused)
    {
        if (_macFocusWatcher is not null)
        {
            _macFocusWatcher.Paused = paused;
        }
    }

    private void InstallShortcuts()
    {
        if (OperatingSystem.IsMacOS() && _detector.IsSupported)
            Platform.Mac.MacOsPasswordFieldDetector.EnsureAccessibility(prompt: false);

        foreach (var item in ShortcutPreferences.Definitions)
        {
            if (!item.Global || (item.Action == ShortcutAction.Autofill && !_detector.IsSupported))
                continue;

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    AttachWindowsShortcut(item.Action);
                }
                else if (OperatingSystem.IsMacOS())
                {
                    var hotkey = new Platform.Mac.MacOsGlobalHotkey((uint)item.Action + 1);
                    hotkey.Pressed += () => RunGlobalShortcut(item.Action);
                    ShortcutPreferences.Attach(item.Action, hotkey, hotkey.Register, hotkey.Unregister);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                or DllNotFoundException or EntryPointNotFoundException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void AttachWindowsShortcut(ShortcutAction action)
    {
        var hotkey = new Platform.Windows.WindowsGlobalHotkey();
        hotkey.Pressed += () => RunGlobalShortcut(action);
        ShortcutPreferences.Attach(action, hotkey,
            gesture => hotkey.Register(gesture.Win32Modifiers, gesture.VirtualKey), hotkey.Unregister);
    }

    private void RunGlobalShortcut(ShortcutAction action)
    {
        if (_exiting || _locking || _hotkeyPaused || ShortcutPreferences.Capturing
            || ShortcutPreferences.Get(action) is null) return;

        switch (action)
        {
            case ShortcutAction.QuickSearch:
                ToggleQuickSearch();
                break;
            case ShortcutAction.Autofill:
                _ = OnHotkeyAsync();
                break;
            case ShortcutAction.Lock:
                LockVault();
                break;
            case ShortcutAction.ToggleWindow when _main is { } main:
                if (main.IsActive && main.IsVisible && main.WindowState != WindowState.Minimized)
                {
                    if (CanHideToTray) main.Hide();
                    else main.WindowState = WindowState.Minimized;
                }
                else ShowFromTray();
                break;
            case ShortcutAction.Generator or ShortcutAction.Totp when _session is { IsUnlocked: true }:
                ShowFromTray();
                _main?.OpenShortcutPage(action);
                break;
            case ShortcutAction.Generator or ShortcutAction.Totp:
                ShowFromTray();
                break;
        }
    }

    private void OnShortcutPreferencesChanged()
    {
        if (!ShortcutPreferences.LockedQuickSearch)
        {
            _lockedSearchIndex = null;
            if (_session is not { IsUnlocked: true }) _quickSearch?.Close();
        }

        _main?.RefreshShortcutHints();
    }

    private void ToggleQuickSearch()
    {
        if (_quickSearch is { } existing) existing.Close();
        else ShowQuickSearch();
    }

    private void ShowQuickSearch()
    {
        if (_locking || _exiting || _hotkeyPaused || ShortcutPreferences.Capturing) return;
        if (_session is not { IsUnlocked: true } && !ShortcutPreferences.LockedQuickSearch)
        {
            ShowFromTray();
            return;
        }

        if (_quickSearch is { } existing)
        {
            existing.Activate();
            return;
        }

        var path = _location.VaultFile;
        var window = _session is { IsUnlocked: true } session
            ? new QuickSearchWindow(session)
            : new QuickSearchWindow(!DesktopPreferences.Current.PrivateLockedSearch
                && _lockedSearchIndex is { } cached && cached.Path == path ? cached.Entries : null,
                (shortKey, read) => ReadLockedSearchAsync(path, shortKey, read));
        if (_session is null && OperatingSystem.IsMacOS() && DeviceUnlock.Enabled(path))
            window.TouchIdAuthorize = (read, token) => ReadLockedSearchAsync(path, null, read, token);
        _quickSearch = window;
        window.Closed += (_, _) => _quickSearch = null;
        window.Show();
        window.Activate();
    }

    private async Task<object?> ReadLockedSearchAsync(string path, string? shortKey, Func<VaultSession, object?> read, CancellationToken cancellation = default)
    {
        if (path != _location.VaultFile || _exiting || !ShortcutPreferences.LockedQuickSearch)
            throw new InvalidOperationException("保险库已切换，请重新打开快捷搜索。");
        if (!File.Exists(path))
            throw new InvalidOperationException("请先在主窗口创建或打开保险库。");
        var window = _quickSearch;
        if (_session is { IsUnlocked: true } active)
            return read(active);
        var session = await UnlockSharedAsync(shortKey, window, cancellation);
        return read(session);
    }

    // Only explicit device requests pass null. Empty user input never selects biometrics.
    private async Task<VaultSession> UnlockSharedAsync(string? shortKey, QuickSearchWindow? source, CancellationToken cancellationToken)
    {
        var path = _location.VaultFile;
        var version = _sessionVersion;
        if (_main?.CanUnlockExternally != true || _locking || _exiting || _session is not null)
            throw new InvalidOperationException("请先完成客户端的保险库设置或解锁操作。");
        if (!_gate.TryEnter("shared-unlock", out var lease) || lease is null)
            throw new InvalidOperationException("暂时无法验证短密钥，请稍后再试。");

        using (lease)
        {
            var session = await Task.Run(() => shortKey is not null
                ? _store.UnlockWithShortKey(path, shortKey)
                : OperatingSystem.IsMacOS() ? DeviceUnlock.Open(_store, path, 0, cancellationToken,
                    source is null ? "为浏览器扩展解锁 Keep Password 保险库" : "为快捷搜索解锁 Keep Password 保险库")
                : throw new InvalidOperationException(), cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (version != _sessionVersion || path != _location.VaultFile || _locking || _exiting
                    || _main?.CanUnlockExternally != true || _session is not null
                    || (source is not null && (source != _quickSearch || !source.IsAuthorizing || !ShortcutPreferences.LockedQuickSearch)))
                    throw new InvalidOperationException("保险库状态已变化，请重试。");
                if (session.NeedsKeyFileSave)
                    throw new InvalidOperationException("请先在客户端保存加密密钥文件。");
                BeginSession(session, source);
                return session;
            }
            finally
            {
                if (_session != session) session.Dispose();
            }
        }
    }

    private async Task OnHotkeyAsync()
    {
        if (_hotkeyPaused || _hotkeyBusy || _locking || _exiting)
        {
            return;
        }

        _hotkeyBusy = true;
        SetMacFocusWatcherPaused(true);
        try
        {
            if (_session is not { IsUnlocked: true })
            {
                if (_main is not null)
                {
                    await Dialogs.AlertAsync(_main, "Keep Password 已锁定", "请先解锁 Keep Password，再回到目标程序的密码框按快捷键。");
                }

                return;
            }

            if (OperatingSystem.IsMacOS()
                && !Platform.Mac.MacOsPasswordFieldDetector.EnsureAccessibility(prompt: true))
            {
                if (_main is not null)
                {
                    await Dialogs.AlertAsync(_main, "需要辅助功能权限",
                        "请在「系统设置 → 隐私与安全性 → 辅助功能」中允许 Keep Password，然后点击目标程序的密码框（或再按快捷键）。");
                }

                return;
            }

            // 扫控件树可能很慢；放到后台，避免拖死界面。
            var field = await Task.Run(() =>
            {
                try
                {
                    return _detector.DetectForeground().FirstOrDefault();
                }
                catch (Exception)
                {
                    return null;
                }
            });

            if (field is null)
            {
                if (_main is not null)
                {
                    var gesture = ShortcutPreferences.Describe(ShortcutPreferences.Get(ShortcutAction.Autofill));
                    var tip = OperatingSystem.IsMacOS()
                        ? $"请先点击目标程序的密码框，再按 {gesture}。若仍无法识别，请确认已开启辅助功能权限；自绘控件可从保险库复制密码。浏览器网页请使用浏览器扩展。"
                        : $"请先点击目标程序的密码框，再按 {gesture}。浏览器里的网页请使用浏览器扩展；自绘或未开放辅助功能的输入框无法识别，可以从保险库复制密码。";
                    await Dialogs.AlertAsync(_main, "没有识别到密码框", tip);
                }

                return;
            }

            await OnDesktopFieldAsync(field);
            _macFocusWatcher?.ResetOffer(field.FieldKey);
        }
        finally
        {
            _hotkeyBusy = false;
            SetMacFocusWatcherPaused(_hotkeyPaused);
        }
    }

    private void ShowShell()
    {
        _main = new MainWindow(_store, _location, _detector.IsSupported, PauseWatcher, _cloudSync);
        _main.Unlocked += session => BeginSession(session, null);
        _main.QuickSearchRequested += ToggleQuickSearch;
        _main.LockRequested += (_, _) => LockVault();
        _main.Closing += OnMainClosing;
        _desktop.MainWindow = _main;
        if (OperatingSystem.IsMacOS() && _trayReady)
        {
            // Covers close, ⌘W, launch in background and the global toggle shortcut.
            _main.PropertyChanged += (_, change) =>
            {
                if (change.Property == Visual.IsVisibleProperty && !_exiting && OperatingSystem.IsMacOS())
                    Platform.Mac.MacOsAppActivation.SetDockVisible(_main.IsVisible);
            };
        }
        if (OperatingSystem.IsMacOS() && !StartupPreferences.RequestedMinimizedStartup)
            _main.ArmTouchId(afterLock: false);
        _main.Show();
        if (StartupPreferences.RequestedMinimizedStartup)
        {
            ApplyMinimizedStartup();
        }
    }

    private void ApplyMinimizedStartup()
    {
        if (_main is null)
        {
            return;
        }

        // 等托盘装好后再藏窗口；托盘不可用时退化为任务栏最小化。
        Dispatcher.UIThread.Post(() =>
        {
            if (_main is null || _exiting)
            {
                return;
            }

            if (CanHideToTray)
            {
                _main.Hide();
            }
            else
            {
                _main.WindowState = WindowState.Minimized;
            }
        }, DispatcherPriority.Background);
    }

    private void BeginSession(VaultSession session, QuickSearchWindow? source)
    {
        _sessionVersion++;
        if (source is null) _quickSearch?.Close();
        else source.AttachSession(session);
        _lockedSearchIndex = null;
        _session = session;
        AutofillIndexStore.Write(session.VaultPath, session.Entries);
        _cloudSync.Attach(session);
        _main?.ShowVault(session);
        _autoLock.Start(_main);
    }

    public void Dispose()
    {
        _cloudSync.Dispose();
        _autoLock.Dispose();
        _macFocusWatcher?.Dispose();
        _macFocusWatcher = null;
        ShortcutPreferences.Changed -= OnShortcutPreferencesChanged;
        ShortcutPreferences.DetachAll();
        _quickSearch?.Close();
        _server.Dispose();
        _session?.Dispose();
        _activation.Dispose();
    }

    private void OnMainClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_main is null || _main.AllowClose || _exiting)
        {
            return;
        }

        // Allow the default macOS Quit menu (⌘Q) to exit instead of hiding the window.
        if (OperatingSystem.IsMacOS() && e.CloseReason == WindowCloseReason.ApplicationShutdown)
        {
            _exiting = true;
            _session?.Lock();
            return;
        }

        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            Dispatcher.UIThread.Post(Shutdown);
            return;
        }

        e.Cancel = true;
        if (CanHideToTray && DesktopPreferences.Current.HideToTray)
        {
            _main.Hide();
            return;
        }

        _main.WindowState = WindowState.Minimized;
    }

    /// <summary>
    /// 能否把窗口藏进托盘。Linux 上许多桌面（例如未装扩展的 GNOME）没有托盘区，托盘图标创建成功也看不见，
    /// 窗口一旦藏起来就找不回来，所以 Linux 只最小化到任务栏。
    /// </summary>
    private bool CanHideToTray => _trayReady && !OperatingSystem.IsLinux();

    /// <summary>macOS：窗口关到后台后，点程序坞图标重新打开窗口。</summary>
    private void InstallMacReopen()
    {
        if (Application.Current?.TryGetFeature<IActivatableLifetime>() is { } lifetime)
        {
            lifetime.Activated += (_, args) =>
            {
                if (args.Kind == ActivationKind.Reopen && !_exiting)
                {
                    Dispatcher.UIThread.Post(ShowFromTray);
                }
            };
        }
    }

    private void InstallMacSettingsMenu()
    {
        if (Application.Current is not { } app || NativeMenu.GetMenu(app) is not { } menu) return;
        var settings = new NativeMenuItem("设置…")
        {
            Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta)
        };
        settings.Click += (_, _) =>
        {
            if (_exiting || _main is null || ShortcutPreferences.Capturing) return;
            if (!_main.IsVisible || _main.WindowState == WindowState.Minimized) ShowFromTray();
            if (_session is { IsUnlocked: true }) _main.ShowSettingsPage();
            else _main.BringToFront();
        };
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(settings);
    }

    private void LockVault(bool automatic = false)
    {
        _sessionVersion++;
        if (_locking || _session is null)
        {
            return;
        }

        _locking = true;
        var session = _session;
        try
        {
            _autoLock.Stop();
            _quickSearch?.Close();
            _lockedSearchIndex = ShortcutPreferences.LockedQuickSearch && !DesktopPreferences.Current.PrivateLockedSearch
                ? (session.VaultPath, QuickSearchIndex.Capture(session.Entries)) : null;
            if (_main is not null)
            {
                foreach (var owned in _main.OwnedWindows.ToArray())
                {
                    owned.Close();
                }

                _main.ShowUnlockScreen(silent: automatic && OperatingSystem.IsMacOS());
            }
        }
        finally
        {
            _cloudSync.Detach();
            session.Lock();
            _session = null;
            _locking = false;
        }
    }

    private void PauseWatcher(bool paused)
    {
        _hotkeyPaused = paused;
        SetMacFocusWatcherPaused(paused || _hotkeyBusy);
    }

    private void InstallTray()
    {
        if (Application.Current is null)
        {
            return;
        }

        try
        {
            var menu = new NativeMenu();
            var show = new NativeMenuItem("显示");
            show.Click += (_, _) => ShowFromTray();
            var lockItem = new NativeMenuItem("锁定");
            lockItem.Click += (_, _) => LockVault();
            var exit = new NativeMenuItem("退出");
            exit.Click += (_, _) => Shutdown();
            menu.Items.Add(show);
            var search = new NativeMenuItem("快捷搜索");
            search.Click += (_, _) => ShowQuickSearch();
            menu.Items.Add(search);
            menu.Items.Add(lockItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);

            using var iconStream = OperatingSystem.IsMacOS()
                ? Platform.Mac.MacMenuIcon.Create()
                : AssetLoader.Open(new Uri("avares://KeepPassword/Assets/app.ico"));
            var tray = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "Keep Password",
                Menu = menu,
                IsVisible = true
            };
            if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(tray, true);
            tray.Clicked += (_, _) => ShowFromTray();
            TrayIcon.SetIcons(Application.Current, new TrayIcons { tray });
            _trayReady = true;
        }
        catch (Exception)
        {
            _trayReady = false;
        }
    }

    private void ShowFromTray()
    {
        if (_main is null)
        {
            return;
        }

        _main.BringToFront();
        if (OperatingSystem.IsMacOS())
        {
            Platform.Mac.MacOsAppActivation.Activate();
        }
    }

    private void Shutdown()
    {
        _exiting = true;
        _autoLock.Stop();
        ShortcutPreferences.DetachAll();
        _quickSearch?.Close();
        _session?.Lock();
        _session = null;
        if (_main is not null)
        {
            _main.PrepareClose();
            _main.Close();
        }

        _desktop.Shutdown();
    }

    private Task<string> HandleMessageAsync(string json, CancellationToken cancellationToken)
    {
        return Dispatcher.UIThread.InvokeAsync(() => HandleOnUiAsync(json, cancellationToken));
    }

    internal static bool CanRequestTouchId(AutofillRequest request) =>
        string.IsNullOrEmpty(request.ShortKey) && (request.Operation == "browser-spaces"
            || (request.Operation is "fill-candidate" or "fill-otp"
                && request.EntryId.HasValue && request.AccountId.HasValue));

    private async Task<string> HandleOnUiAsync(string json, CancellationToken cancellationToken)
    {
        if (!AutofillProtocol.TryParseDiscover(json, out var request))
        {
            return AutofillProtocol.Serialize(AutofillResponse.Error("无法识别的消息。"));
        }

        _main?.RecordBrowserContact(request.Browser);

        if (request.Operation == "discover-candidates")
        {
            if (_session is { IsUnlocked: true } unlocked)
            {
                var discovered = AutofillCoordinator.DiscoverCandidates(unlocked, request);
                var recent = RecentUsage.For(unlocked);
                foreach (var candidate in discovered.Candidates ?? [])
                {
                    var rank = recent.Rank(candidate.Id, candidate.AccountId);
                    if (rank != int.MaxValue) candidate.RecentRank = rank;
                }
                return AutofillProtocol.Serialize(discovered);
            }

            var cached = AutofillIndexStore.Match(_location.VaultFile, request, out var available);
            if (!available)
            {
                return AutofillProtocol.Serialize(AutofillResponse.Locked());
            }

            return AutofillProtocol.Serialize(cached.Count == 0
                ? AutofillResponse.NoMatch()
                : AutofillResponse.CandidatesList(cached));
        }

        if (request.Operation == "browser-generate")
        {
            return AutofillProtocol.Serialize(new AutofillResponse
            {
                Type = "generated",
                Password = PasswordGenerator.Generate(new PasswordGeneratorOptions { Length = 20, Symbols = true })
            });
        }

        if (request.Operation is "browser-spaces" or "browser-save" or "browser-update" or "fill-candidate" or "fill-otp"
            && _session is not { IsUnlocked: true })
        {
            var touchId = OperatingSystem.IsMacOS() && CanRequestTouchId(request)
                && DeviceUnlock.Enabled(_location.VaultFile);
            if (!touchId && string.IsNullOrEmpty(request.ShortKey))
                return AutofillProtocol.Serialize(AutofillResponse.Locked());
            try
            {
                await UnlockSharedAsync(touchId ? null : request.ShortKey, null, cancellationToken);
            }
            catch (Exception) when (touchId && _session is null && !cancellationToken.IsCancellationRequested)
            {
                // The existing extension presents its short-key form on "locked".
                return AutofillProtocol.Serialize(AutofillResponse.Locked());
            }
            catch (UnlockFailedException)
            {
                return AutofillProtocol.Serialize(AutofillResponse.Error("短密钥不正确。"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                return AutofillProtocol.Serialize(AutofillResponse.Error(ex is InvalidOperationException ? ex.Message : "无法读取保险库。"));
            }
        }

        if (request.Operation == "browser-search")
            return AutofillProtocol.Serialize(_session is { IsUnlocked: true } searchSession
                ? AutofillResponse.CandidatesList(AutofillMatcher.SearchCatalog(searchSession.Entries, request.WindowTitle))
                : AutofillResponse.Locked());

        if (request.Operation == "browser-spaces")
            return AutofillProtocol.Serialize(_session is { IsUnlocked: true } current
                ? new AutofillResponse { Type = "spaces", Spaces = current.Spaces }
                : AutofillResponse.Locked());

        if (request.Operation is "browser-save" or "browser-update" or "browser-icon")
        {
            if (_session is not { IsUnlocked: true } active)
                return AutofillProtocol.Serialize(AutofillResponse.Locked());
            if (_main?.View is { IsDirty: true } or { IsNewItem: true })
                return AutofillProtocol.Serialize(AutofillResponse.Error("请先保存或取消桌面端正在编辑的条目。"));
            AutofillResponse saved;
            if (request.Operation == "browser-icon")
            {
                if (request.IconPng is not { Length: > 0 and <= 65536 } encoded)
                    return AutofillProtocol.Serialize(AutofillResponse.Error("网站图标为空或过大。"));
                try
                {
                    var normalized = LogoCatalog.Normalize(Convert.FromBase64String(encoded), browser: true);
                    saved = BrowserLoginEditor.SaveIcon(active, request, normalized);
                }
                catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException or InvalidOperationException)
                {
                    return AutofillProtocol.Serialize(AutofillResponse.Error("无法读取网站图标。"));
                }
            }
            else saved = BrowserLoginEditor.Save(active, request);
            if (saved.Type == "saved")
            {
                if (request.Operation == "browser-icon" && _main?.View is { } view)
                {
                    view.Refresh();
                    if (view.HasDetail && view.DetailId == request.EntryId) view.Load(view.DetailId);
                }
                else _main?.View?.Reload();
                _cloudSync.NotifyLocalChanged();
            }

            return AutofillProtocol.Serialize(saved);
        }

        if (request.Operation is "fill-candidate" or "fill-otp" or "copy-username" or "copy-password" or "copy-otp")
        {
            var currentSession = _session;
            var fillResponse = AutofillCoordinator.FillCandidate(currentSession, request);
            if (fillResponse.RetrySeconds is int seconds)
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
                fillResponse = currentSession == _session ? AutofillCoordinator.FillCandidate(currentSession, request)
                    : AutofillResponse.Locked();
            }
            if (fillResponse.Type is "fill" or "otp")
            {
                if (currentSession is not { IsUnlocked: true } || currentSession != _session
                    || request.EntryId is not Guid entryId || request.AccountId is not Guid accountId)
                    return AutofillProtocol.Serialize(AutofillResponse.Locked());
                // Only the native desktop process receives the credential for a copy operation.
                if (request.Operation.StartsWith("copy-", StringComparison.Ordinal))
                {
                    var value = request.Operation switch
                    {
                        "copy-username" => fillResponse.Username,
                        "copy-password" => fillResponse.Password,
                        "copy-otp" => fillResponse.Code,
                        _ => null
                    };
                    if (string.IsNullOrEmpty(value) || !await ClipboardService.CopyAsync(_main, value, request.Operation != "copy-username"))
                        return AutofillProtocol.Serialize(AutofillResponse.Error("无法复制，请检查客户端剪贴板。"));
                    fillResponse = new AutofillResponse { Type = "copied" };
                }
                if (_session == currentSession && currentSession.IsUnlocked)
                    RecentUsage.For(currentSession).Record(entryId, accountId);
            }
            return AutofillProtocol.Serialize(fillResponse);
        }

        var response = await PromptAndFillAsync(request, field: null, cancellationToken);
        return AutofillProtocol.Serialize(response);
    }

    private async Task OnDesktopFieldAsync(DetectedPasswordField field)
    {
        if (_session is not { IsUnlocked: true })
        {
            return;
        }

        if (field.IsElevated || !AutofillPolicy.AllowAutoType(field.IsElevated))
        {
            if (_main is not null)
            {
                await Dialogs.AlertAsync(_main, "无法自动输入", "该窗口以更高权限运行。Keep Password 不会提权，也不会向这个窗口输入密码。");
            }

            return;
        }

        var origin = OperatingSystem.IsMacOS()
            ? AutofillOrigin.MacOsApplication
            : AutofillOrigin.WindowsApplication;
        var request = new AutofillRequest
        {
            Origin = origin,
            WindowTitle = field.WindowTitle,
            TargetProcess = field.ProcessName,
            PasswordOnly = !field.HasUsernameField
        };
        await PromptAndFillAsync(request, field, CancellationToken.None);
    }

    private async Task<AutofillResponse> PromptAndFillAsync(
        AutofillRequest request,
        DetectedPasswordField? field,
        CancellationToken cancellationToken)
    {
        var key = request.Url ?? request.WindowTitle ?? request.TargetProcess ?? "";
        if (!_gate.TryEnter(key, out var lease) || lease is null)
        {
            return AutofillResponse.Error("已有填充确认正在进行。");
        }

        using (lease)
        {
            var prompter = new WindowPrompter(_main);
            var response = await AutofillCoordinator.HandleDiscoverAsync(_session, request, prompter, cancellationToken);
            if (field is not null && response.Type == "fill" && response.Username is not null && response.Password is not null)
            {
                if (!AutofillPolicy.AllowAutoType(field.IsElevated))
                {
                    return AutofillResponse.Error("目标窗口权限更高，已取消输入。");
                }

                if (!_filler.TryFill(field, response.Username, response.Password))
                {
                    const string message = "无法填入原密码框。目标窗口可能已关闭、焦点已改变，或输入控件不支持自动填充。请重新聚焦密码框后重试，也可以从保险库复制密码。";
                    if (_main is not null)
                    {
                        await Dialogs.AlertAsync(_main, "自动填充失败", message);
                    }

                    return AutofillResponse.Error(message);
                }
            }

            if (response.Type == "fill" && prompter.Selected is { } chosen && _session is { IsUnlocked: true } active)
                RecentUsage.For(active).Record(chosen.EntryId, chosen.AccountId);
            return response;
        }
    }

    private sealed class WindowPrompter : IAutofillPrompter
    {
        private readonly Window? _owner;
        public AutofillDecision? Selected { get; private set; }

        public WindowPrompter(Window? owner) => _owner = owner;

        public async Task<AutofillDecision?> PromptAsync(
            AutofillRequest request,
            IReadOnlyList<AutofillCandidate> matches,
            CancellationToken cancellationToken)
        {
            var window = new AutofillPromptWindow(request, matches);
            if (_owner is { IsVisible: true })
            {
                await window.ShowDialog(_owner);
            }
            else
            {
                var closed = new TaskCompletionSource();
                window.Closed += (_, _) => closed.TrySetResult();
                window.Show();
                window.Activate();
                await closed.Task;
            }

            Selected = window.Decision;
            return Selected;
        }
    }
}
