using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeepPassword.App.Controls;
using KeepPassword.App.Services;
using KeepPassword.App.ViewModels;
using KeepPassword.App.Views.Details;
using KeepPassword.Core.Security;
using KeepPassword.Core.Sync;
using KeepPassword.Core.Totp;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Views;

public partial class MainWindow : Window
{
    private const double AccountCardMinWidth = 270;
    private const double DrawerShadowClearance = 24;
    private IDisposable? _legacyTotpSubscription;
    private Guid? _presentedDetailId;
    private VaultStore? _store;
    private VaultSession? _session;
    private VaultLocation? _location;
    private Action<bool>? _pauseWatcher;
    private CloudSyncCoordinator? _cloudSync;
    private readonly ObjectBackupCoordinator _objectBackup = new();
    private bool _platformAutofill;
    private bool _scanning;
    private Control? _activePage;
    private MainViewModel? _observedView;
    private CancellationTokenSource? _filterAnimation;
    private CancellationTokenSource? _detailAnimation;
    private readonly TranslateTransform _detailTranslation = new();
    private bool _closingDetail;
    private bool _updatingAccountColumns;
    private bool _kindFiltersExpanded;
    private bool _tagFiltersExpanded;
    private int _detailRevision;

    public bool AllowClose { get; set; }

    public event EventHandler? LockRequested;

    public event Action<VaultSession>? Unlocked;

    internal bool CanUnlockExternally => UnlockRoot.IsVisible && UnlockRoot.CanUnlockExternally;

    public MainWindow()
    {
        InitializeComponent();
        VaultRoot.AddHandler(PointerPressedEvent, OnOutsideDetailPressed, RoutingStrategies.Tunnel);
        if (OperatingSystem.IsMacOS()) ApplyMacChrome();
        Activated += (_, _) => View?.RefreshRecentOrder();
        SettingsRoot.BackupCoordinator = _objectBackup;
        _objectBackup.Changed += SettingsRoot.RefreshObjectBackup;
        _detailTranslation.X = DetailClosedOffset;
        DetailHost.RenderTransform = _detailTranslation;
        DetailContent.DataContext = null;
        ModernDetail.Header.LogoRequested += ChooseLogo;
        LegacyHeader.LogoRequested += ChooseLogo;
        ModernDetail.Header.ShareRequested += ShareDetail;
        ModernDetail.AccountsControl.ShareRequested += ShareDetail;
        LegacyHeader.ShareRequested += ShareDetail;
        ModernDetail.SaveRequested += () => OnSave(this, new RoutedEventArgs());
        ModernDetail.CloseRequested += () => OnCloseDetail(this, new RoutedEventArgs());
        ModernDetail.DeleteRequested += () => OnDelete(this, new RoutedEventArgs());
        ModernDetail.FavoriteRequested += () => OnToggleFavorite(this, new RoutedEventArgs());
        ModernDetail.ScanRequested += field => OnScanTotpField(new Button { Tag = field }, new RoutedEventArgs());
        ModernDetail.RemoveAccountRequested += account => OnRemoveAccount(new Button { Tag = account }, new RoutedEventArgs());
        ModernDetail.RemoveCustomFieldRequested += field => OnRemoveCustomField(new Button { Tag = field }, new RoutedEventArgs());
        LegacyFooter.SaveRequested += () => OnSave(this, new RoutedEventArgs());
        LegacyFooter.DeleteRequested += () => OnDelete(this, new RoutedEventArgs());
        LegacyFooter.CancelRequested += OnLegacyCancel;
        LegacyHeader.CloseRequested += () => _ = CloseDetailAsync();
        LegacyHeader.FavoriteRequested += () => OnToggleFavorite(this, new RoutedEventArgs());
        UnlockRoot.Unlocked += session => Unlocked?.Invoke(session);
        SettingsRoot.VaultChanged += (_, _) => View?.Reload();
        SettingsRoot.LockRequested += (_, _) => LockRequested?.Invoke(this, EventArgs.Empty);
        SpacePicker.Toggled += name => View?.ChooseSpace(name);
        SpacePicker.Created += async name => await AddLabelAsync(name, isSpace: true);
        TagPicker.Toggled += name => View?.ToggleTag(name);
        TagPicker.Created += async name => await AddLabelAsync(name, isSpace: false);
        AuditRoot.VerifyBackup = CheckBackup;
        if (OperatingSystem.IsMacOS()) SettingsRoot.ManageTouchId = ManageDevice;
        else AuditRoot.DeviceSettings = ManageDevice;
        AuditRoot.CheckBreach = () => OnBreach(this, new RoutedEventArgs());
        AuditRoot.Rerun = () =>
        {
            if (View is not null)
            {
                AuditRoot.Show(View.Audit(), _session != null && DeviceUnlock.Enabled(_session.VaultPath));
            }
        };
        BreachRoot.Checker = token => View?.CheckBreachesAsync(token)
            ?? Task.FromResult<IReadOnlyList<BreachFinding>>([]);
        VaultRoot.SizeChanged += (_, _) => UpdateViewportLimits();
        ItemsListPane.SizeChanged += (_, _) => UpdateSearchToolbar();
        AccountScroller.SizeChanged += (_, _) => UpdateAccountColumns();
        UpdateThemeButtonState(ThemeManager.CurrentTheme);
        UpdateMotionPreference();
        MotionPreferences.Changed += UpdateMotionPreference;
        ThemeManager.ThemeChanged += UpdateThemeButtonState;
        AppUpdateService.Changed += OnAppUpdateChanged;
        UpdateSettingsBadge();
        Closed += (_, _) =>
        {
            _objectBackup.Changed -= SettingsRoot.RefreshObjectBackup;
            _objectBackup.Dispose();
            ThemeManager.ThemeChanged -= UpdateThemeButtonState;
            MotionPreferences.Changed -= UpdateMotionPreference;
            AppUpdateService.Changed -= OnAppUpdateChanged;
            ObserveView(null);
            ModernDetail.SetEditor(null);
            _legacyTotpSubscription?.Dispose();
            _legacyTotpSubscription = null;
            CancelMotion();
        };
        Opened += (_, _) =>
        {
            UpdateThemeButtonState(ThemeManager.CurrentTheme);
            UpdateSettingsBadge();
            if (!VaultRoot.IsVisible)
            {
                UnlockRoot.FocusMaster();
            }
        };
    }

    public MainWindow(
        VaultStore store,
        VaultLocation location,
        bool platformAutofillSupported,
        Action<bool>? pauseWatcher = null,
        CloudSyncCoordinator? cloudSync = null)
        : this()
    {
        _store = store;
        _location = location;
        _platformAutofill = platformAutofillSupported;
        _pauseWatcher = pauseWatcher;
        _cloudSync = cloudSync;
        if (cloudSync is not null)
        {
            cloudSync.PairingRequested += OnPairingRequested;
        }

        ShowUnlockScreen();
    }

    /// <summary>另一台新设备请求加入：确认码就绪后弹窗，用户核对后批准或拒绝。锁定时一律拒绝。</summary>
    private async void OnPairingRequested(PairingApproval approval)
    {
        if (_cloudSync is null || _session is not { IsUnlocked: true } || !VaultRoot.IsVisible)
        {
            if (_cloudSync is not null) await _cloudSync.RejectPairingAsync(approval);
            else approval.Dispose();
            return;
        }

        BringToFront();
        var approved = await PairingDialogs.ConfirmApprovalAsync(this, approval);
        try
        {
            if (approved && _session is { IsUnlocked: true })
            {
                await _cloudSync.ApprovePairingAsync(approval);
            }
            else
            {
                await _cloudSync.RejectPairingAsync(approval);
            }
        }
        catch (Exception ex) when (ex is SyncApiException or InvalidOperationException or HttpRequestException)
        {
            approval.Dispose();
            await Dialogs.AlertAsync(this, "批准失败", ex is SyncApiException ? ex.Message : "批准失败，请让新设备重新发起请求。");
        }
    }

    public MainViewModel? View => VaultRoot.DataContext as MainViewModel;

    private void UpdateMotionPreference()
    {
        if (Motion.IsEnabled) Classes.Remove("no-motion");
        else Classes.Add("no-motion");
    }

    public void ShowUnlockScreen(bool silent = false)
    {
        _shareWindow?.Close();
        _objectBackup.Detach();
        if (_store is null || _location is null)
        {
            return;
        }

        ResetFilterExpansion();
        _legacyTotpSubscription?.Dispose();
        _legacyTotpSubscription = null;
        ModernDetail.SetEditor(null);
        // Never retain a password view for a closing animation when locking.
        VaultRoot.IsVisible = false;
        CancelMotion();
        UnlockRoot.Bind(_store, _location.VaultFile);
        UnlockRoot.IsVisible = true;
        View?.CloseDetail();
        GeneratorRoot.ClearSecret();
        ShowPage(ItemsPage, animate: false);
        AuditRoot.Clear();
        BreachRoot.Reset();
        SettingsRoot.Clear();
        VaultRoot.IsVisible = false;
        ObserveView(null);
        VaultRoot.DataContext = null;
        _session = null;
        if (silent)
        {
            ArmTouchId(afterLock: true);
            return;
        }
        if (IsVisible)
        {
            Activate();
            UnlockRoot.FocusMaster();
        }
        _ = Motion.EnterAsync(UnlockRoot, 4);
    }

    public void BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        if (!VaultRoot.IsVisible)
        {
            UnlockRoot.FocusMaster();
        }
    }

    public void ShowVault(VaultSession session)
    {
        var openCloudSync = UnlockRoot.TakeCloudSetupRequest();
        _session = session;
        _objectBackup.Attach(session);
        ResetFilterExpansion();
        VaultRoot.DataContext = new MainViewModel(session, _platformAutofill);
        ObserveView(View);
        ShowPage(ItemsPage, animate: false);
        VaultRoot.IsVisible = true;
        UpdateAccountColumns();
        UnlockRoot.ClearSecrets();
        UnlockRoot.IsVisible = false;
        _ = EnterVaultAsync();
        if (openCloudSync)
        {
            // 创建时选了「从另一台设备同步」：直接打开设置里的云同步。
            OnUsers(this, new RoutedEventArgs());
            SettingsRoot.FocusCloudSync();
        }
    }

    private bool _detailPrepared;

    private async Task EnterVaultAsync()
    {
        await Motion.EnterAsync(VaultRoot, 6);
        if (_detailPrepared) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_detailPrepared || !ItemsPage.IsEffectivelyVisible || !IsVisible ||
                _session?.IsUnlocked != true || View is not { HasDetail: false } view || DetailHost.IsVisible) return;

            // Materialize the common templates offscreen, without selecting a vault entry.
            _detailPrepared = true;
            try
            {
                ModernDetail.IsVisible = true;
                ModernDetail.SetEditor(view.CreateEmptyDetailPreview());
                var size = new Size(DetailHost.Width - 2, Math.Max(1, (ItemsPage.Bounds.Height - 32) * .9 - 2));
                ModernDetail.Measure(size);
                ModernDetail.Arrange(new Rect(size));
            }
            finally
            {
                ModernDetail.SetEditor(null);
                ModernDetail.IsVisible = false;
            }
        }, DispatcherPriority.ApplicationIdle);
    }

    public event Action? QuickSearchRequested;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
            _activePage == ItemsPage && View?.HasDetail == true && !ShortcutPreferences.Capturing)
        {
            e.Handled = true;
            _ = CloseDetailAsync();
            return;
        }
        if (!e.Handled && _activePage == ItemsPage && View?.HasDetail == true
            && e.KeyModifiers == KeyModifiers.Alt
            && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            _ = AdjacentAsync(e.Key == Key.Up ? -1 : 1);
            return;
        }
        if (e.Handled || ShortcutPreferences.Capturing || ShortcutPreferences.FromKey(e) is not { } gesture)
            return;

        if (ShortcutPreferences.UsesWindowFallback(ShortcutAction.QuickSearch)
            && gesture == ShortcutPreferences.Get(ShortcutAction.QuickSearch))
        {
            QuickSearchRequested?.Invoke();
            e.Handled = true;
            return;
        }

        if (View is not { } view || _activePage == SettingsPage) return;
        if (gesture == ShortcutPreferences.Get(ShortcutAction.Find))
        {
            ShowPage(ItemsPage);
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (gesture == ShortcutPreferences.Get(ShortcutAction.NewItem))
        {
            ShowPage(ItemsPage);
            NewItemButton.Flyout?.ShowAt(NewItemButton);
        }
        else if (gesture == ShortcutPreferences.Get(ShortcutAction.Save)
                 && _activePage == ItemsPage && view.HasDetail && (view.IsDirty || view.IsNewItem))
        {
            OnSave(this, new RoutedEventArgs());
        }
        else return;
        e.Handled = true;
    }

    internal void RefreshShortcutHints()
    {
        View?.RefreshAutofillHint();
        if (OperatingSystem.IsMacOS()) RefreshMacMenuGestures();
    }

    internal void RecordBrowserContact(string? browser) => SettingsRoot.RecordBrowserContact(browser);

    internal void OpenShortcutPage(ShortcutAction action)
    {
        if (action == ShortcutAction.Generator) OnNavGenerator(this, new RoutedEventArgs());
        else if (action == ShortcutAction.Totp) OnTotp(this, new RoutedEventArgs());
    }

    public void PrepareClose() => AllowClose = true;

    private async void OnEntry(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id } || View is not { } view)
        {
            return;
        }

        await OpenCardAsync(view, id);
    }

    private async Task<bool> OpenCardAsync(MainViewModel view, Guid id)
    {
        var revision = BeginDetailChange();
        if (!await ConfirmDiscardAsync() || View != view || revision != _detailRevision
            || _session is not { IsUnlocked: true } active || !active.Entries.Any(item => item.Id == id)) return false;
        view.Load(id);
        RevealDetail();
        return true;
    }

    private void OnSortEntries(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || View is not { } view) return;
        var menu = new MenuFlyout();
        foreach (var (label, index) in MainViewModel.SortLabels.Select((label, index) => (label, index)))
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) =>
            {
                if (View != view) return;
                view.SortBy(index);
                try { DesktopPreferences.Save(DesktopPreferences.Current with { EntrySort = index }); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { await Dialogs.AlertAsync(this, "无法保存排序偏好", ex.Message); }
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(button);
    }

    private void OnEntryContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Button { Tag: Guid id } button || View is not { } view ||
            _session?.Entries.FirstOrDefault(x => x.Id == id) is not { } entry) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        void Add(string label, Func<Task> run)
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => { if (View == view && _session?.IsUnlocked == true) await run(); };
            menu.Items.Add(item);
        }
        Add("查看与编辑", () => OpenCardAsync(view, id));
        Add("分享内容…", () => ShareAsync(entry, null));
        void Action(string text, OrganizationAction operation) => Add(text, () => ManageAsync(operation, id));
        if (entry.Accounts.Count > 1) Action("设置默认账号", OrganizationAction.DefaultAccount);
        if (entry.Accounts.Any(a => a.PasswordHistory.Count > 0)) Action("密码历史", OrganizationAction.RestorePassword);
        if (entry.Kind == VaultItemKind.Login) Action("关联其他网址", OrganizationAction.Websites);
        Action("创建副本", OrganizationAction.Duplicate);
        Action("归档", OrganizationAction.Archive);
        Action("移入回收站", OrganizationAction.Trash);
        Add(entry.Favorite ? "取消收藏" : "收藏", async () =>
        {
            if (await OpenCardAsync(view, id)) OnToggleFavorite(this, new RoutedEventArgs());
        });
        foreach (var (account, index) in entry.Accounts.Select((account, index) => (account, index)))
        {
            var accountId = account.Id;
            var submenu = entry.Accounts.Count > 1 ? new MenuItem { Header = $"{index + 1}  {account.Username}" } : null;
            void Field(string name)
            {
                var item = new MenuItem { Header = "复制" + name };
                item.Click += async (_, _) => { if (View == view) await CopyCardAsync(id, accountId, name); };
                if (submenu is null) menu.Items.Add(item);
                else submenu.Items.Add(item);
            }
            if (account.Username.Length > 0) Field("用户名");
            if (account.Password.Length > 0) Field("密码");
            if (!string.IsNullOrEmpty(account.TotpSecret)) Field("验证码");
            if (submenu is not null && submenu.Items.Count > 0) menu.Items.Add(submenu);
        }
        if (entry.Url.Length > 0) Add("复制网址", () => CopyCardAsync(id, null, "网址"));
        if (entry.Field(FieldKeys.Host).Length > 0) Add("复制主机", () => CopyCardAsync(id, null, "主机"));
        menu.ShowAt(button);
    }

    private async Task CopyCardAsync(Guid id, Guid? accountId, string field)
    {
        if (_session is not { IsUnlocked: true } session ||
            session.Entries.FirstOrDefault(x => x.Id == id) is not { } entry) return;
        var account = entry.Accounts.FirstOrDefault(x => x.Id == accountId);
        var value = field switch
        {
            "网址" => entry.Url,
            "主机" => entry.Field(FieldKeys.Host),
            "用户名" => account?.Username,
            "密码" => account?.Password,
            "验证码" when TotpGenerator.TryGenerate(account?.TotpSecret ?? "", DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                out var code, out _) => code,
            _ => null
        };
        if (await CopyAsync(value ?? "", field, field is "密码" or "验证码") && View is { } view && _session == session)
        {
            view.Recent.Record(id, accountId ?? entry.Accounts.FirstOrDefault()?.Id);
            view.RefreshRecentOrder();
        }
    }

    private ShareWindow? _shareWindow;

    private async void ShareDetail()
    {
        if (View is not { HasDetail: true } view || _closingDetail) return;
        await ShareAsync(view.BuildEntry(), ModernDetail.IsVisible ? ModernDetail.CurrentAccountId : null);
    }

    private async Task ShareAsync(VaultEntry entry, Guid? current)
    {
        if (_shareWindow != null || View is not { } view || _session?.IsUnlocked != true) return;
        var dialog = new ShareWindow(entry, current, async text =>
        {
            if (View != view || _session?.IsUnlocked != true) return false;
            if (!await ClipboardService.CopyShareAsync(this, text)) return false;
            if (View == view) view.Status = "已复制分享内容。";
            return true;
        });
        _shareWindow = dialog;
        try { await dialog.ShowDialog(this); }
        finally { _shareWindow = null; }
    }

    private LogoPickerWindow? _logoPicker;

    private async void ChooseLogo()
    {
        if (_logoPicker != null || View is not { HasDetail: true } view || _closingDetail) return;
        var id = view.DetailId;
        var picker = new LogoPickerWindow(view.LogoValue, view.AutomaticLogo, view.KindBadge);
        _logoPicker = picker;
        try
        {
            var result = await picker.ShowDialog<string?>(this);
            if (result != null && _session?.IsUnlocked == true && View == view && view.DetailId == id)
                view.SetLogo(result);
        }
        finally { _logoPicker = null; }
    }

    private async void OnCloseDetail(object? sender, RoutedEventArgs e) => await CloseDetailAsync();

    private async void OnOutsideDetailPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_activePage != ItemsPage || !DetailHost.IsVisible ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            e.Source is not Visual source || source.GetVisualRoot() != this) return;

        // Intercept before background controls act, but never delay the vault lock.
        if (source.GetVisualAncestors().Prepend(source)
            .Any(control => control == DetailHost || control == VaultLockButton)) return;

        e.Handled = true;
        await CloseDetailAsync();
    }

    private async Task CloseDetailAsync()
    {
        if (_closingDetail || View is not { HasDetail: true } view)
        {
            return;
        }

        var revision = BeginDetailChange();
        if (!await ConfirmDiscardAsync() || View != view || revision != _detailRevision)
        {
            return;
        }

        if (await AnimateDetailAsync(open: false) && View == view && revision == _detailRevision)
        {
            view.CloseDetail();
        }
    }

    private void UpdateViewportLimits()
    {
        var height = VaultRoot.Bounds.Height;
        VaultRoot.Classes.Set("short-window", height < 680);
        // Leave space for both expanded filters, the toolbar and at least one card.
        const double rowPitch = 44;
        var rows = Math.Clamp(Math.Floor((height - 424) / (2 * rowPitch)), 2, 5);
        KindViewport.MaxHeight = TagViewport.MaxHeight = rows * rowPitch + 4;
    }

    private void UpdateSearchToolbar()
    {
        var compact = ItemsListPane.Bounds.Width < 620;
        SpaceSelector.Width = compact ? 112 : 190;
        SearchBox.Watermark = compact ? "搜索名称、账号或拼音" : "搜索名称、账号或拼音，空格组合关键词";
    }

    private void UpdateAccountColumns()
    {
        var width = AccountScroller.Bounds.Width - AccountScroller.Padding.Left - AccountScroller.Padding.Right;
        if (width > 0)
        {
            // Resizing can change the column count, but must not fade the list on every breakpoint.
            _updatingAccountColumns = true;
            try
            {
                View?.SetColumns(DesktopPreferences.Current.CompactList ? 1 : (int)(width / AccountCardMinWidth));
            }
            finally
            {
                _updatingAccountColumns = false;
            }
        }
    }

    private void OnTagFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
        {
            View?.SelectTag(key);
        }
    }

    private void OnKindFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
        {
            View?.SelectKind(key);
        }
    }

    private void OnToggleKindFilters(object? sender, RoutedEventArgs e)
    {
        _kindFiltersExpanded = !_kindFiltersExpanded;
        UpdateFilterExpansion(
            KindFiltersList,
            KindFiltersCollapsedIcon,
            KindFiltersExpandedIcon,
            sender as Button,
            _kindFiltersExpanded,
            "类型筛选");
    }

    private void OnToggleTagFilters(object? sender, RoutedEventArgs e)
    {
        _tagFiltersExpanded = !_tagFiltersExpanded;
        UpdateFilterExpansion(
            TagFiltersList,
            TagFiltersCollapsedIcon,
            TagFiltersExpandedIcon,
            sender as Button,
            _tagFiltersExpanded,
            "标签筛选");
    }

    private void UpdateFilterExpansion(
        ItemsControl list,
        PathIcon collapsedIcon,
        PathIcon expandedIcon,
        Button? toggleButton,
        bool expanded,
        string label)
    {
        if (expanded)
        {
            // Height is set in XAML for the compact default state. Clearing the
            // local value lets the WrapPanel measure all filter rows naturally.
            list.ClearValue(Layoutable.HeightProperty);
        }
        else
        {
            (list == KindFiltersList ? KindViewport : TagViewport).Offset = default;
            list.Height = 48;
        }

        collapsedIcon.IsVisible = !expanded;
        expandedIcon.IsVisible = expanded;
        if (toggleButton is not null)
        {
            ToolTip.SetTip(toggleButton, expanded ? $"收起{label}" : $"展开{label}");
        }

        // The filter rows sit above the account list. Force a layout pass so the
        // list moves immediately when the panel changes between one and many rows.
        ItemsPage.UpdateLayout();
    }

    private void ResetFilterExpansion()
    {
        _kindFiltersExpanded = false;
        _tagFiltersExpanded = false;
        KindViewport.Offset = TagViewport.Offset = default;
        KindFiltersList.Height = 48;
        TagFiltersList.Height = 48;
        KindFiltersCollapsedIcon.IsVisible = true;
        KindFiltersExpandedIcon.IsVisible = false;
        TagFiltersCollapsedIcon.IsVisible = true;
        TagFiltersExpandedIcon.IsVisible = false;
        ToolTip.SetTip(KindFiltersToggleButton, "展开类型筛选");
        ToolTip.SetTip(TagFiltersToggleButton, "展开标签筛选");
        ItemsPage.UpdateLayout();
    }

    private async void OnToggleFavorite(object? sender, RoutedEventArgs e)
    {
        if (View?.ToggleFavorite() is { } error)
        {
            await Dialogs.AlertAsync(this, "无法收藏", error);
        }
    }

    private void OnAccountAuthChanged(object? sender, SelectionChangedEventArgs e)
    {
        // 只有用户切换造成与当前值不一致时才调用 SetKeyAuth；绑定回写同一索引时不重复触发。
        if (sender is SegmentedControl { Tag: AccountEditorView account, SelectedIndex: >= 0 and var index }
            && (index == 1) != account.UseKeyAuth)
        {
            account.SetKeyAuth(index == 1);
        }
    }

    private void OnGenerateField(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FieldEditorView field })
        {
            field.Value = MainViewModel.GeneratePassword();
            field.Revealed = true;
            if (View is not null)
            {
                View.Status = "已填入 16 位随机密码（字母和数字）。";
            }
        }
    }

    private void OnClearSearch(object? sender, RoutedEventArgs e)
    {
        if (View is not null)
        {
            View.Search = "";
        }

        SearchBox.Focus();
    }

    private async void OnAdjacent(object? sender, RoutedEventArgs e) =>
        await AdjacentAsync(sender is Button { Tag: "prev" } ? -1 : 1);

    private async Task AdjacentAsync(int step)
    {
        if (View is not { } view || view.Entries.Count == 0) return;
        var position = view.Entries.ToList().FindIndex(x => x.Id == view.DetailId);
        int next = position < 0 ? 0 : (position + step + view.Entries.Count) % view.Entries.Count;
        await OpenCardAsync(view, view.Entries[next].Id);
    }

    private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && View is { } owner && owner.Entries.FirstOrDefault() is { } first)
        {
            e.Handled = true;
            await OpenCardAsync(owner, first.Id);
            return;
        }
        if (e.Key == Key.Escape && View is { HasSearch: true })
        {
            View.Search = "";
            e.Handled = true;
        }
    }

    private async void OnScanTotpField(object? sender, RoutedEventArgs e)
    {
        if (_scanning || sender is not Button { Tag: FieldEditorView field } || View is not { } view)
        {
            return;
        }

        QrScanResult result;
        _scanning = true;
        try
        {
            view.Status = "正在扫描屏幕上的二维码…";
            result = await QrScreenScanner.ScanAsync(this);
        }
        catch (Exception ex)
        {
            view.Status = "扫描失败。";
            await Dialogs.AlertAsync(this, "扫描失败", ex.Message);
            return;
        }
        finally
        {
            _scanning = false;
        }

        if (result.Codes.Count == 0)
        {
            view.Status = "未识别到验证码二维码。";
            var message = result.HasMigration
                ? "这是 Google Authenticator 的批量导出二维码，暂不支持。请在原网站重新显示单个账号的二维码，或手动输入 Base32 密钥。"
                : result.IgnoredCount > 0
                    ? "屏幕上的二维码不是验证码二维码（需要 otpauth://totp 链接）。"
                    : "没有在屏幕上找到二维码。请让二维码完整显示在任意显示器上，不要被其它窗口遮挡，然后再扫描一次。";
            await Dialogs.AlertAsync(this, "未识别到验证码", message);
            return;
        }

        var overwrite = field.Value.Trim().Length > 0 ? "\n\n当前已填写的密钥会被替换。" : "";
        ScannedTotp chosen;
        if (result.Codes.Count == 1)
        {
            chosen = result.Codes[0];
            var message = $"{chosen.Settings.DisplayName}\n{DescribeTotp(chosen.Settings)}{overwrite}";
            if (!await Dialogs.ConfirmAsync(this, "识别到验证码", message, "填入"))
            {
                view.Status = "已取消填入。";
                return;
            }
        }
        else
        {
            var options = result.Codes.Select(code => $"{code.Settings.DisplayName}（{DescribeTotp(code.Settings)}）").ToList();
            var index = await Dialogs.ChooseAsync(this, "识别到多个验证码", "选择要填入的验证码：" + overwrite, options, "填入");
            if (index < 0)
            {
                view.Status = "已取消填入。";
                return;
            }

            chosen = result.Codes[index];
        }

        field.Value = chosen.StoredSecret;
        var settings = chosen.Settings;
        var account = view.Accounts.FirstOrDefault(item => item.TotpField == field);
        if (account is not null && settings.Account.Length > 0 && string.IsNullOrWhiteSpace(account.UsernameField.Value))
        {
            account.UsernameField.Value = settings.Account;
        }

        if (string.IsNullOrWhiteSpace(view.Name))
        {
            view.Name = settings.Issuer.Length > 0 ? settings.Issuer : settings.Account;
        }

        view.Status = $"已填入「{settings.DisplayName}」的验证码密钥，保存后生效。";
    }

    private static string DescribeTotp(TotpSettings settings) =>
        $"{settings.Digits} 位 · {settings.PeriodSeconds} 秒 · {settings.Algorithm.ToString().ToUpperInvariant()}";

    private void OnRevealField(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SecretFieldView field })
        {
            field.Revealed = !field.Revealed;
        }
    }

    private async void OnCopyField(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is SecretFieldView field)
        {
            if (await CopyAsync(field.Value, field.Label, field.Sensitive))
            {
                _ = CopyFeedback.ShowAsync(button);
            }
        }
    }

    private async void OnCopyFingerprint(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button
            && View is { SshFingerprint: var fingerprint }
            && fingerprint.StartsWith("SHA256:", StringComparison.Ordinal))
        {
            if (await CopyAsync(fingerprint, "指纹", sensitive: false))
            {
                _ = CopyFeedback.ShowAsync(button);
            }
        }
    }

    private void OnAddNode(object? sender, RoutedEventArgs e) => View?.AddNode();

    private void OnAddAccount(object? sender, RoutedEventArgs e) => View?.AddAccount();

    private async void OnRemoveAccount(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AccountEditorView account } || View is null)
        {
            return;
        }

        if (await Dialogs.ConfirmDangerAsync(this, "删除账号", $"删除账号「{account.DisplayName}」？保存后生效。"))
        {
            View.RemoveAccount(account);
            ModernDetail.Refresh();
        }
    }

    private async void OnCopyNode(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is NodeEditorView node)
        {
            if (await CopyAsync(node.Address, "节点地址", sensitive: false))
            {
                _ = CopyFeedback.ShowAsync(button);
            }
        }
    }

    private void OnRemoveNode(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: NodeEditorView node })
        {
            View?.RemoveNode(node);
        }
    }

    private async void OnRemoveCustomField(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CustomFieldEditorView field } || View is null)
        {
            return;
        }

        if (await Dialogs.ConfirmDangerAsync(this, "删除字段", $"删除字段「{field.Name}」？保存后生效。"))
        {
            View.RemoveCustomField(field);
        }
    }

    private async Task<bool> CopyAsync(string value, string label, bool sensitive)
    {
        if (View is null)
        {
            return false;
        }

        if (string.IsNullOrEmpty(value) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            View.Status = $"{label}为空，没有复制。";
            return false;
        }

        if (!sensitive)
        {
            if (!await ClipboardService.CopyAsync(this, value, sensitive: false))
            {
                return false;
            }
            View.Status = $"已复制{label}。";
            return true;
        }

        if (!await ClipboardService.CopyAsync(clipboard, value, sensitive: true))
        {
            return false;
        }
        if (View is not null)
        {
            View.Status = $"已复制{label}。若 {DesktopPreferences.Current.ClipboardSeconds} 秒后剪贴板仍是该内容，会自动清除。";
        }
        return true;
    }

    private async Task AddLabelAsync(string name, bool isSpace)
    {
        if (View is null)
        {
            return;
        }

        var error = isSpace ? View.AddSpaceChoice(name) : View.AddTagChoice(name);
        if (error is not null)
        {
            await Dialogs.AlertAsync(this, "无法新增", error);
        }
    }

    private async void OnNewItem(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string code } || View is not { } view)
        {
            return;
        }

        var revision = BeginDetailChange();
        if (!await ConfirmDiscardAsync() || View != view || revision != _detailRevision)
        {
            return;
        }

        view.NewItem(VaultItemKinds.Parse(code));
        RevealDetail();
    }

    private async void OnNewTotp(object? sender, RoutedEventArgs e)
    {
        if (View is not { } view)
        {
            return;
        }

        var revision = BeginDetailChange();
        if (!await ConfirmDiscardAsync() || View != view || revision != _detailRevision)
        {
            return;
        }

        view.NewTotp();
        RevealDetail();
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (View is null)
        {
            return;
        }

        var error = View.Save();
        if (error is not null)
        {
            await Dialogs.AlertAsync(this, "无法保存", error);
            return;
        }

        _cloudSync?.NotifyLocalChanged();
        SynchronizeDetailView();
    }

    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (View is not { HasDetail: true } view)
        {
            return;
        }

        var revision = BeginDetailChange();
        var references = view.ReferencingNames();
        if (references.Count > 0)
        {
            await Dialogs.AlertAsync(this, "密钥仍在使用", "请先解除关联：" + string.Join("、", references));
            return;
        }
        if (!await Dialogs.ConfirmDangerAsync(this, "移入回收站", "可以从管理菜单恢复这条记录。", "移入回收站")
            || View != view || revision != _detailRevision)
        {
            return;
        }

        if (await AnimateDetailAsync(open: false) && View == view && revision == _detailRevision)
        {
            try
            {
                if (view.Delete())
                {
                    _cloudSync?.NotifyLocalChanged();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                await Dialogs.AlertAsync(this, "无法移入回收站", ex.Message);
            }
            finally
            {
                if (View == view && view.HasDetail && revision == _detailRevision)
                {
                    RevealDetail();
                }
            }
        }
    }

    private void OnNavItems(object? sender, RoutedEventArgs e) => ShowPage(ItemsPage);

    private void OnNavGenerator(object? sender, RoutedEventArgs e)
    {
        ShowPage(GeneratorPage);
        GeneratorRoot.EnsureGenerated();
    }

    private void OnTotp(object? sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        if (_activePage != TotpPage)
        {
            TotpRoot.Start(_session);
        }

        ShowPage(TotpPage);
    }

    private void OnAudit(object? sender, RoutedEventArgs e)
    {
        if (View is null)
        {
            return;
        }

        AuditRoot.Show(View.Audit(), _session != null && DeviceUnlock.Enabled(_session.VaultPath));
        ShowPage(AuditPage);
    }

    private void OnBreach(object? sender, RoutedEventArgs e)
    {
        if (View is null)
        {
            return;
        }

        ShowPage(BreachPage);
    }

    private void OnUsers(object? sender, RoutedEventArgs e) => ShowSettingsPage();

    internal void ShowSettingsPage()
    {
        if (_session is null || _location is null) return;
        if (OperatingSystem.IsMacOS() && (!_session.IsUnlocked || !IsEnabled || ShortcutPreferences.Capturing)) return;

        if (_activePage != SettingsPage)
        {
            SettingsRoot.Show(_session, _location, _pauseWatcher, _cloudSync, View);
        }

        ShowPage(SettingsPage);
    }

    private void OnAppUpdateChanged() => Dispatcher.UIThread.Post(UpdateSettingsBadge);

    private void UpdateSettingsBadge()
    {
        var available = AppUpdateService.UpdateAvailable
            || AppUpdateService.Phase is AppUpdatePhase.Available or AppUpdatePhase.Ready or AppUpdatePhase.Downloading;
        SettingsUpdateBadge.IsVisible = available;
        NavSettings.SetValue(
            ToolTip.TipProperty,
            available
                ? "有新版本可用，打开设置查看更新"
                : "账户与偏好设置");
    }

    private void ShowPage(Control page, bool animate = true)
    {
        (Control Page, Button Nav)[] pages =
        [
            (ItemsPage, NavItems),
            (GeneratorPage, NavGenerator),
            (TotpPage, NavTotp),
            (AuditPage, NavAudit),
            (BreachPage, NavBreach),
            (SettingsPage, NavSettings)
        ];
        var previous = _activePage;
        var changing = previous != page;
        var play = animate && changing && VaultRoot.IsVisible;
        _activePage = page;
        // The independent drawer transition may finish off-page; page fades do not reset its position.
        foreach (var (candidate, nav) in pages)
        {
            var active = candidate == page;
            if (changing || !animate)
            {
                Motion.ResetTree(candidate);
                candidate.IsVisible = active || (play && candidate == previous);
                candidate.IsHitTestVisible = active;
                candidate.ZIndex = active ? 1 : 0;
            }
            if (active)
            {
                nav.Classes.Add("active");
            }
            else
            {
                nav.Classes.Remove("active");
            }
        }

        if (previous == SettingsPage && page != SettingsPage) SettingsRoot.LeavePage();

        if (page != TotpPage)
        {
            if (play && previous == TotpPage)
            {
                TotpRoot.Pause();
            }
            else
            {
                TotpRoot.Stop();
            }
        }

        // 页面隐藏后不保留已揭示的密码；验证码时钟只服务可见内容。
        if (page != ItemsPage) ModernDetail.ResetTransientState();
        UpdateLegacyTotpSubscription();

        if (play)
        {
            if (previous is not null)
            {
                _ = LeavePageAsync(previous);
            }
            _ = Motion.EnterAsync(page, 10);
        }
    }

    private async Task LeavePageAsync(Control page)
    {
        await Motion.ExitAsync(page);
        if (page == TotpPage && _activePage != TotpPage)
        {
            TotpRoot.Stop();
        }
    }

    private void ObserveView(MainViewModel? view)
    {
        if (_observedView is not null)
        {
            _observedView.PropertyChanged -= OnViewChanged;
        }
        _observedView = view;
        if (view is not null)
        {
            view.PropertyChanged += OnViewChanged;
        }
        if (view is null)
        {
            ModernDetail.SetEditor(null);
        }
    }

    private void OnViewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HasDetail) && View?.HasDetail != true)
        {
            _detailRevision++;
            ResetDetail();
        }
        else if (e.PropertyName == nameof(MainViewModel.EntryRows) && !_updatingAccountColumns)
        {
            if (!DetailHost.IsVisible) _ = RefreshListAsync();
        }
        else if (e.PropertyName == nameof(MainViewModel.Status))
        {
            if (!ModernDetail.IsVisible) _ = Motion.FadeAsync(DetailStatus);
        }

        if (e.PropertyName is nameof(MainViewModel.IsDirty) or nameof(MainViewModel.IsNewItem) or nameof(MainViewModel.HasDetail))
        {
            UpdateLegacyFooter();
        }

        if (e.PropertyName is nameof(MainViewModel.Favorite) or nameof(MainViewModel.SpaceChoices) or nameof(MainViewModel.KindName)
            or nameof(MainViewModel.SelectedProtocol) or nameof(MainViewModel.SelectedDriver) or nameof(MainViewModel.DetailLogo) or nameof(MainViewModel.DetailId))
        {
            UpdateLegacyHeader();
        }
    }

    /// <summary>旧编辑器的头部与新版详情同一套内容：类型图标、类型标签、空间副标题、收藏。</summary>
    private void UpdateLegacyHeader()
    {
        if (View is { HasDetail: true } view && !UsesModernDetail(view))
        {
            DetailHeaderContent.Apply(LegacyHeader, view);
        }
        else
        {
            LegacyHeader.EndEdit();
        }
    }

    /// <summary>旧编辑器的底栏与新版详情同一套规则：没有修改时撤销、保存置灰；新建时显示「取消 / 创建条目」，删除置灰。</summary>
    private void UpdateLegacyFooter()
    {
        var view = View;
        var open = view is { HasDetail: true } && !UsesModernDetail(view);
        var isNew = open && view!.IsNewItem;
        var changed = open && (isNew || view!.IsDirty);
        LegacyFooter.IsNew = isNew;
        LegacyFooter.IsShown = changed;
        // 旧编辑器没有行内校验提示，保存按钮随修改可用，点了再弹出具体原因。
        LegacyFooter.CanSave = changed;
        LegacyFooter.CanDelete = open && !isNew;
    }

    private async void OnLegacyCancel()
    {
        if (View is not { HasDetail: true } view)
        {
            return;
        }

        if (view.IsNewItem)
        {
            await CloseDetailAsync();
            return;
        }

        view.Load(view.DetailId);
        SynchronizeDetailView();
        view.Status = "已撤销修改";
    }

    private int BeginDetailChange()
    {
        var revision = ++_detailRevision;
        // A cancelled discard prompt should leave the current entry fully open, even after a reversal.
        if (_closingDetail && View?.HasDetail == true)
        {
            _ = AnimateDetailAsync(open: true);
        }
        return revision;
    }

    private static bool UsesModernDetail(MainViewModel? view) => view is
        { HasDetail: true, Kind: VaultItemKind.Login or VaultItemKind.Server or VaultItemKind.Database };

    private void SynchronizeDetailView()
    {
        var view = View;
        var modern = UsesModernDetail(view);
        var reset = _presentedDetailId != view?.DetailId;
        ModernDetail.IsVisible = modern;
        DetailContent.IsVisible = !modern;
        // 隐藏的旧模板解除绑定，避免同一个字段同时维护两份输入框。
        DetailContent.DataContext = modern ? null : view;
        _detailPrepared = true;
        if (modern && ModernDetail.IsBoundTo(view!)) ModernDetail.Refresh(resetState: reset);
        else ModernDetail.SetEditor(modern ? view : null);
        _presentedDetailId = view?.DetailId;
        UpdateLegacyTotpSubscription();
        UpdateLegacyHeader();
        UpdateLegacyFooter();
    }

    private void UpdateLegacyTotpSubscription()
    {
        var needed = View is { HasDetail: true } && !ModernDetail.IsVisible
            && _activePage == ItemsPage && VaultRoot.IsVisible;
        if (!needed)
        {
            _legacyTotpSubscription?.Dispose();
            _legacyTotpSubscription = null;
        }
        else
        {
            _legacyTotpSubscription ??= TotpTicker.Subscribe(_ => View?.RefreshTotp());
        }
    }

    private void RevealDetail()
    {
        if (View?.HasDetail != true)
        {
            return;
        }

        var switching = DetailHost.IsVisible && _presentedDetailId != View.DetailId;
        SynchronizeDetailView();
        if (!DetailHost.IsVisible || _closingDetail) _ = AnimateDetailAsync(open: true);
        if (switching)
        {
            // Keep the entire reading surface opaque, even when cycling rapidly.
            var header = ModernDetail.IsVisible ? ModernDetail.Header : LegacyHeader;
            if (header.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "PART_TitleButton") is { } title)
                _ = Motion.FadeAsync(title);
        }
    }

    private void OnTagDotChanged(object? sender, EventArgs e)
    {
        if (sender is Ellipse { DataContext: FilterItemView filter } dot)
            dot.Bind(Shape.FillProperty, dot.GetResourceObservable($"Tag.{TagChip.ColorIndex(filter.Name)}.Fg"));
    }

    private readonly BlurEffect _drawerBlur = new();

    private void UpdateDrawerBackdrop()
    {
        var progress = Math.Clamp(1 - _detailTranslation.X / DetailClosedOffset, 0, 1);
        DetailScrim.Opacity = progress;
        // Avoid invalidating the entire card surface for imperceptible subpixel changes.
        var radius = Math.Round(progress * 10) / 4;
        if (_drawerBlur.Radius != radius) _drawerBlur.Radius = radius;
    }

    private void ClearDrawerBackdrop()
    {
        EntryList.Effect = null;
        DetailScrim.IsVisible = false;
        DetailScrim.Opacity = 0;
    }

    private double DetailClosedOffset => DetailHost.Width + DetailHost.Margin.Right + DrawerShadowClearance;

    private async Task<bool> AnimateDetailAsync(bool open)
    {
        CancelDetailAnimation();
        _filterAnimation?.Cancel();
        Motion.Reset(AccountScroller);

        _closingDetail = !open;
        var target = open ? 0 : DetailClosedOffset;
        var play = Motion.IsEnabled && ItemsPage.IsEffectivelyVisible;
        // A visible closing drawer must still shield the cards behind it from pointer input.
        DetailHost.IsHitTestVisible = true;
        DetailPanel.IsHitTestVisible = open;
        if (open)
        {
            DetailHost.IsVisible = true;
            UpdateDrawerBackdrop();
            EntryList.Effect = _drawerBlur;
            DetailScrim.IsVisible = true;
        }

        using var cancellation = new CancellationTokenSource();
        _detailAnimation = cancellation;
        try
        {
            var start = _detailTranslation.X;
            var distance = Math.Abs(target - start);
            var transitionMilliseconds = open ? 280 : 230;
            var duration = play && distance > 0.5
                ? TimeSpan.FromMilliseconds(Math.Clamp(transitionMilliseconds * distance / DetailClosedOffset, 75, transitionMilliseconds))
                : TimeSpan.Zero;
            await Tween.RunAsync(duration, t =>
            {
                _detailTranslation.X = start + (target - start) * t;
                UpdateDrawerBackdrop();
            }, Tween.CubicOut, cancellation.Token, frameSource: this);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(_detailAnimation, cancellation))
            {
                return false;
            }

            _detailTranslation.X = target;
            DetailHost.IsVisible = open;
            DetailHost.IsHitTestVisible = open;
            if (!open) ClearDrawerBackdrop();
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_detailAnimation, cancellation))
            {
                _detailAnimation = null;
            }
        }
    }

    private void CancelDetailAnimation()
    {
        var cancellation = _detailAnimation;
        _detailAnimation = null;
        cancellation?.Cancel();
    }

    private void ResetDetail()
    {
        _shareWindow?.Close();
        _logoPicker?.Close();
        CancelDetailAnimation();
        ModernDetail.SetEditor(null);
        ModernDetail.IsVisible = false;
        DetailContent.DataContext = null;
        LegacyHeader.Logo = null;
        LegacyHeader.Badge = "";
        _presentedDetailId = null;
        _legacyTotpSubscription?.Dispose();
        _legacyTotpSubscription = null;
        DetailHost.IsVisible = false;
        _detailTranslation.X = DetailClosedOffset;
        DetailHost.IsHitTestVisible = false;
        DetailPanel.IsHitTestVisible = true;
        ClearDrawerBackdrop();
        Motion.ResetTree(DetailPanel);
    }

    private async Task RefreshListAsync()
    {
        _filterAnimation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _filterAnimation = cancellation;
        try
        {
            // Coalesce search typing and resize updates; never blank the result list.
            await Task.Delay(70, cancellation.Token);
            if (VaultRoot.IsVisible && _activePage == ItemsPage && _detailAnimation is null)
            {
                await Motion.RefreshAsync(AccountScroller);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_filterAnimation, cancellation))
            {
                _filterAnimation = null;
            }
        }
    }

    private void CancelMotion()
    {
        _detailRevision++;
        ResetDetail();
        _filterAnimation?.Cancel();
        Motion.ResetTree(VaultRoot);
        Motion.Reset(UnlockRoot);
    }

    private void OnLock(object? sender, RoutedEventArgs e) => LockRequested?.Invoke(this, EventArgs.Empty);

    private void OnNewItemMenu(object? sender, EventArgs e)
    {
        if (!VaultRoot.IsVisible) return;
        ShowPage(ItemsPage);
        NewItemButton.Flyout?.ShowAt(NewItemButton);
    }

    private void OnSaveMenu(object? sender, EventArgs e) => OnSave(this, new RoutedEventArgs());

    private void OnLockMenu(object? sender, EventArgs e) => LockRequested?.Invoke(this, EventArgs.Empty);

    private void OnFindMenu(object? sender, EventArgs e)
    {
        if (!VaultRoot.IsVisible) return;
        ShowPage(ItemsPage);
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnShowMenu(object? sender, EventArgs e) => BringToFront();

    private void OnTitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else
        {
            BeginMoveDrag(e);
        }
    }

    private void OnCycleTheme(object? sender, RoutedEventArgs e)
    {
        var next = ThemeManager.CycleTheme();
        UpdateThemeButtonState(next);
    }

    private void UpdateThemeButtonState(string theme)
    {
        if (ThemeLabel is not null)
        {
            ThemeLabel.Text = ThemeManager.GetThemeDisplayName(theme);
        }
    }

    private async Task<bool> ConfirmDiscardAsync()
    {
        if (View is not { IsDirty: true })
        {
            return true;
        }

        return await Dialogs.ConfirmDangerAsync(this, "放弃修改", "当前条目还有未保存的修改。要放弃这些修改吗？", "放弃修改");
    }
}
