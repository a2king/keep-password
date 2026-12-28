using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KeepPassword.App.Services;
using KeepPassword.Core.Browser;

namespace KeepPassword.App.Views;

public partial class SettingsView
{
    private sealed record Category(string Title, string Icon, Control Page, string Keywords);
    private sealed record ShortcutRow(Button Record, Button Clear, Button Reset, TextBlock Status);

    private Category[] _categories = [];
    private Category? _category;
    private bool _updatingCategories;
    private readonly Dictionary<ShortcutAction, ShortcutRow> _shortcutRows = [];
    private ShortcutAction? _recording;
    private Window? _operationWindow;
    private TextBlock? _operationError;
    private bool _savingCredential;
    private bool _loadingDesktopOptions;
    private bool _showSyncSetup;
    private readonly DispatcherTimer _scrollBarTimer = new() { Interval = TimeSpan.FromMilliseconds(550) };

    private static readonly int[] IdleOptions = [1, 3, 5, 10, 15, 30, 0];
    private static readonly int[] ClipboardOptions = [10, 15, 30, 60, 120];

    private void InitializeNavigation()
    {
        _categories =
        [
            new("常规", "Theme", GeneralSettings, "外观 主题 浅色 深色 动画 开机 启动 最小化 托盘 菜单栏 general theme"),
            new("快捷键", "Generator", ShortcutSettings, "热键 搜索 自动填充 主窗口 生成器 验证码 新建 保存 Ctrl Alt Cmd Command Space shortcut hotkey"),
            new("安全与隐私", "Lock", SecuritySettings, "短密钥 主密码 加密密钥 自动锁定 锁屏 休眠 剪贴板 锁定时搜索 快捷搜索 复制成功后 security" + (OperatingSystem.IsMacOS() ? " Touch ID TouchID 指纹 触控 解锁 钥匙串" : "")),
            new("浏览器扩展", "Search", BrowserSettings, "插件 自动填充 Chrome Edge 商店 安装 browser" + (OperatingSystem.IsMacOS() ? " 连接 修复 通信" : "")),
            new("空间与标签", "Tag", LabelSettings, "分类 改名 合并 标签 空间 label tags"),
            new("云同步", "Refresh", CloudSettings, "邮箱 绑定 配对 设备 恢复 同步密钥 sync"),
            new("数据与备份", "Folder", DataSettings, "目录 存储 迁移 对象存储 还原 导入 导出 CSV S3 OSS COS backup"),
            new("关于", "Settings", AboutSettings, "软件更新 下载 版本 检查更新 GitHub 官网 update")
        ];
        AddHandler(KeyDownEvent, OnRecordKey, RoutingStrategies.Tunnel);
        SettingsSearchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) RebuildCategoryList();
        };
        _scrollBarTimer.Tick += (_, _) =>
        {
            _scrollBarTimer.Stop();
            Scroller.Classes.Remove("scrolling");
        };
        AutoLockWait.ItemsSource = IdleOptions.Select(minutes => minutes == 0 ? "从不" : $"{minutes} 分钟").ToArray();
        AfterQuickCopy.ItemsSource = new[] { "保留搜索结果", "清空搜索框", "关闭弹窗" };
        ClipboardWait.ItemsSource = ClipboardOptions.Select(seconds => $"{seconds} 秒").ToArray();
        AutomationProperties.SetName(AutoLockWait, "应用内无操作后自动锁定");
        AutomationProperties.SetName(ClipboardWait, "自动清空敏感剪贴板内容");
        IdleLockRow.IsVisible = WorkstationLockRow.IsVisible = SuspendLockRow.IsVisible =
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        TrayCloseSwitch.IsEnabled = !OperatingSystem.IsLinux();
        if (OperatingSystem.IsMacOS())
        {
            SettingsRail.Margin = default;
            SettingsRail.CornerRadius = default;
            SettingsRail.BorderThickness = new Thickness(0, 0, 1, 0);
            SettingsRail.BoxShadow = default;
            SettingsHeading.IsVisible = false;
            SettingsTitle.FontSize = 19;
            SettingsSearchBox.MinHeight = 32;
            SettingsSearchBox.Padding = new Thickness(9, 4);
            SettingsSearchBox.CornerRadius = new CornerRadius(7);
            SettingsNavigation.Classes.Add("mac-sidebar");
            TrayCloseLabel.Text = "关闭窗口时移出 Dock，保留菜单栏图标";
            AutomationProperties.SetName(TrayCloseSwitch, "关闭窗口时移出 Dock，保留菜单栏图标");
            ChromeShortcutHint.Text = "默认 ⌘⇧L";
            EdgeShortcutHint.Text = "默认 ⌘⇧L";
        }
        RebuildCategoryList();
    }

    private void RebuildCategoryList()
    {
        var terms = (SettingsSearchBox.Text ?? "").Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var matches = _categories.Where(item => terms.All(term =>
            ($"{item.Title} {item.Keywords}").Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        _updatingCategories = true;
        SettingsNavigation.Items.Clear();
        foreach (var item in matches)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (Application.Current?.TryFindResource("Icon." + item.Icon, out var resource) == true
                && resource is Geometry icon)
                content.Children.Add(new PathIcon { Data = icon, Width = 16, Height = 16 });
            content.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center });
            var row = new ListBoxItem { Content = content, Tag = item, Classes = { "settingsNav" } };
            AutomationProperties.SetName(row, item.Title);
            SettingsNavigation.Items.Add(row);
        }
        var index = Array.IndexOf(matches, _category);
        SettingsNavigation.SelectedIndex = index >= 0 ? index : matches.Length == 0 ? -1 : 0;
        _updatingCategories = false;
        SelectCategory((SettingsNavigation.SelectedItem as ListBoxItem)?.Tag as Category);
    }

    private void OnCategoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updatingCategories && _categories.Length > 0)
            SelectCategory((SettingsNavigation.SelectedItem as ListBoxItem)?.Tag as Category);
    }

    private void SelectCategory(Category? category)
    {
        if (_category != category)
        {
            LeavePage();
            Scroller.Offset = default;
        }

        if (OperatingSystem.IsMacOS() && category?.Page == BrowserSettings)
            RefreshBrowserRegistration(false);
        _category = category;
        foreach (var item in _categories) item.Page.IsVisible = item == category;
        SettingsTitle.Text = category?.Title ?? "搜索设置";
        NoSettingsResults.IsVisible = category is null;
    }

    internal void LeavePage()
    {
        StopRecording();
        _showSyncSetup = false;
        ClearSyncSecrets();
        RefreshSyncUi();
    }

    private void OnSettingsScroll(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.Y == 0) return;
        Scroller.Classes.Set("scrolling", true);
        _scrollBarTimer.Stop();
        _scrollBarTimer.Start();
    }

    private void BuildShortcutRows()
    {
        GlobalShortcutRows.Children.Clear();
        AppShortcutRows.Children.Clear();
        _shortcutRows.Clear();
        if (OperatingSystem.IsLinux()) GlobalShortcutHeading.Text = "主窗口快捷键";
        foreach (var definition in ShortcutPreferences.Definitions)
        {
            if (!ShortcutPreferences.Supports(definition)) continue;
            var container = definition.Global ? GlobalShortcutRows : AppShortcutRows;
            if (container.Children.Count > 0)
                container.Children.Add(new Border { Classes = { "settingDivider" } });

            var record = new Button { Classes = { "soft" }, MinWidth = 130, HorizontalContentAlignment = HorizontalAlignment.Center };
            var clear = new Button { Classes = { "ghost" }, Content = "清空" };
            var reset = new Button { Classes = { "ghost" }, Content = "恢复" };
            var status = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
            AutomationProperties.SetName(record, $"设置{definition.Title}快捷键");
            AutomationProperties.SetName(clear, $"清空{definition.Title}快捷键");
            AutomationProperties.SetName(reset, $"恢复{definition.Title}默认快捷键");
            ToolTip.SetTip(reset, "恢复默认");

            record.Click += (_, _) => BeginRecording(definition.Action);
            record.LostFocus += (_, _) =>
            {
                if (_recording == definition.Action) StopRecording();
            };
            clear.Click += (_, _) => ApplyShortcut(definition.Action, () => ShortcutPreferences.Set(definition.Action, null));
            reset.Click += (_, _) => ApplyShortcut(definition.Action, () => ShortcutPreferences.Set(definition.Action, definition.Default));

            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            label.Children.Add(new TextBlock { Text = definition.Title, TextWrapping = TextWrapping.Wrap });
            if (definition.Description is { } description)
                label.Children.Add(new TextBlock { Text = description, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });

            var row = new Grid { Classes = { "settingRow" }, ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
                ColumnSpacing = 6 };
            Grid.SetColumn(record, 1);
            Grid.SetColumn(clear, 2);
            Grid.SetColumn(reset, 3);
            row.Children.Add(label);
            row.Children.Add(record);
            row.Children.Add(clear);
            row.Children.Add(reset);
            container.Children.Add(row);
            container.Children.Add(status);
            _shortcutRows.Add(definition.Action, new ShortcutRow(record, clear, reset, status));
        }
        RefreshShortcutRows();
    }

    private void BeginRecording(ShortcutAction action)
    {
        StopRecording();
        _recording = action;
        ShortcutPreferences.BeginCapture();
        _shortcutRows[action].Record.Focus();
        RefreshShortcutRows();
    }

    private void StopRecording()
    {
        if (_recording is null) return;
        _recording = null;
        ShortcutPreferences.EndCapture();
        RefreshShortcutRows();
    }

    private void OnRecordKey(object? sender, KeyEventArgs e)
    {
        if (_recording is not { } action) return;
        e.Handled = e.Key != Key.Tab;
        if (e.Key is Key.Escape or Key.Tab)
        {
            StopRecording();
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Delete or Key.Back)
            ApplyShortcut(action, () => ShortcutPreferences.Set(action, null));
        else if (ShortcutPreferences.FromKey(e) is { } hotkey)
            ApplyShortcut(action, () => ShortcutPreferences.Set(action, hotkey));
    }

    private void ApplyShortcut(ShortcutAction action, Func<string?> apply)
    {
        StopRecording();
        var error = apply();
        RefreshShortcutRows();
        if (error is null) return;
        var status = _shortcutRows[action].Status;
        status.Text = error;
        status.IsVisible = true;
    }

    private void RefreshShortcutRows()
    {
        foreach (var (action, row) in _shortcutRows)
        {
            var key = ShortcutPreferenceText(action);
            row.Record.Content = _recording == action ? "请按组合键…" : key;
            row.Clear.IsEnabled = ShortcutPreferences.Get(action) is not null;
            row.Status.Text = ShortcutPreferences.Get(action) is not null && !ShortcutPreferences.IsActive(action)
                ? $"无法注册 {key}，可能已被系统或其他程序占用。" : "";
            row.Status.IsVisible = row.Status.Text.Length > 0;
        }
    }

    private static string ShortcutPreferenceText(ShortcutAction action) =>
        ShortcutPreferences.Describe(ShortcutPreferences.Get(action));

    private async void OnResetAllShortcuts(object? sender, RoutedEventArgs e)
    {
        StopRecording();
        if (!await Dialogs.ConfirmAsync(Host, "恢复默认快捷键", "将重置这台电脑上的所有桌面快捷键。", "恢复默认"))
            return;
        var error = ShortcutPreferences.ResetDefaults();
        RefreshShortcutRows();
        if (error is not null) await Dialogs.AlertAsync(Host, "无法恢复快捷键", error);
    }

    private void LoadDesktopOptions()
    {
        _loadingDesktopOptions = true;
        var options = DesktopPreferences.Current;
        AutoLockWait.SelectedIndex = Math.Max(0, Array.IndexOf(IdleOptions, options.IdleMinutes));
        AfterQuickCopy.SelectedIndex = Math.Clamp(options.AfterQuickCopy, 0, 2);
        ClipboardWait.SelectedIndex = Math.Max(0, Array.IndexOf(ClipboardOptions, options.ClipboardSeconds));
        TrayCloseSwitch.IsChecked = options.HideToTray;
        WorkstationLock.IsChecked = options.LockOnWorkstationLock;
        SuspendLock.IsChecked = options.LockOnSuspend;
        LockedSearchSwitch.IsChecked = ShortcutPreferences.LockedQuickSearch;
        PrivateSearchSwitch.IsChecked = options.PrivateLockedSearch;
        PrivateSearchSwitch.IsEnabled = ShortcutPreferences.LockedQuickSearch;
        _loadingDesktopOptions = false;
    }

    private async void OnDesktopOptionChanged(object? sender, RoutedEventArgs e)
    {
        if (_loadingDesktopOptions || _session is null || AutoLockWait.SelectedIndex < 0 || ClipboardWait.SelectedIndex < 0)
            return;

        try
        {
            if (sender == LockedSearchSwitch)
            {
                ShortcutPreferences.SetLockedQuickSearch(LockedSearchSwitch.IsChecked == true);
                PrivateSearchSwitch.IsEnabled = ShortcutPreferences.LockedQuickSearch;
                return;
            }
            DesktopPreferences.Save(DesktopPreferences.Current with
            {
                HideToTray = TrayCloseSwitch.IsChecked == true,
                LockOnWorkstationLock = WorkstationLock.IsChecked == true,
                LockOnSuspend = SuspendLock.IsChecked == true,
                IdleMinutes = IdleOptions[AutoLockWait.SelectedIndex],
                AfterQuickCopy = Math.Max(0, AfterQuickCopy.SelectedIndex),
                ClipboardSeconds = ClipboardOptions[ClipboardWait.SelectedIndex],
                PrivateLockedSearch = PrivateSearchSwitch.IsChecked == true
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoadDesktopOptions();
            await Dialogs.AlertAsync(Host, "无法保存设置", ex.Message);
        }
    }

    private async void OnOpenShortKey(object? sender, RoutedEventArgs e) =>
        await ShowCredentialFormAsync(ShortKeySection, "修改短密钥", MasterBox);

    private async void OnOpenMasterPassword(object? sender, RoutedEventArgs e) =>
        await ShowCredentialFormAsync(MasterPasswordSection, "更换主密码", CurrentMasterBox);

    private async Task ShowCredentialFormAsync(Border template, string title, TextBox firstInput)
    {
        if (_operationWindow is not null || _savingCredential || _session is null || template.Child is not { } form) return;
        var owner = Host;
        var window = new Window
        {
            Title = title, Width = 460, MaxHeight = 650, SizeToContent = SizeToContent.Height, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var heading = new TextBlock { Text = title, Classes = { "h2" }, Margin = new Thickness(0, 0, 0, 8) };
        var error = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        template.Child = null;
        var content = new StackPanel { Margin = new Thickness(22), Children = { heading, form, error } };
        window.Content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        window.Opened += (_, _) => firstInput.Focus();
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                window.Close();
            }
        };
        _operationWindow = window;
        _operationError = error;
        ErrorBox.IsVisible = false;
        KeyStatus.Text = "";
        SecurityStatus.Text = "";
        try
        {
            await window.ShowDialog(owner);
        }
        finally
        {
            ClearSecrets();
            content.Children.Remove(form);
            template.Child = form;
            _operationWindow = null;
            _operationError = null;
        }
    }

    private void OnOpenSyncSetup(object? sender, RoutedEventArgs e)
    {
        _showSyncSetup = true;
        RefreshSyncUi();
        Dispatcher.UIThread.Post(() => SyncEmailBox.Focus(), DispatcherPriority.Loaded);
    }

    private void OnCloseSyncSetup(object? sender, RoutedEventArgs e)
    {
        _showSyncSetup = false;
        ClearSyncSecrets();
        SyncErrorBox.IsVisible = false;
        RefreshSyncUi();
    }

    private void OnOpenChromeExtensionStore(object? sender, RoutedEventArgs e) => OpenExtensionStore(edge: false);
    private void OnOpenEdgeExtensionStore(object? sender, RoutedEventArgs e) => OpenExtensionStore(edge: true);

    private async void OpenExtensionStore(bool edge)
    {
        if (BrowserExtensionLinks.TryOpen(edge)) return;
        var browser = edge ? "Microsoft Edge" : "Google Chrome";
        var url = BrowserExtensionLinks.StoreAddress(edge);
        if (await Dialogs.ConfirmAsync(Host, $"无法打开 {browser}",
            $"请确认已安装 {browser}，也可以复制链接到该浏览器中打开。\n\n{url}", "复制链接"))
            await ClipboardService.CopyAsync(Host, url, sensitive: false);
    }

    private void OnOpenWebsite(object? sender, RoutedEventArgs e) => OpenUrl("https://www.keep-password.work");

    internal void RecordBrowserContact(string? browser)
    {
        if (browser == "chrome") ChromeContact.Text = $"最近通信 {DateTime.Now:HH:mm}";
        if (browser == "edge") EdgeContact.Text = $"最近通信 {DateTime.Now:HH:mm}";
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _ = Dialogs.AlertAsync(Host, "无法打开链接", url);
        }
    }

    private async void OnBrowserShortcutHelp(object? sender, RoutedEventArgs e)
    {
        var edge = sender is Button { Tag: "Edge" };
        var browser = edge ? "Microsoft Edge" : "Google Chrome";
        var address = BrowserExtensionLinks.ShortcutAddress(edge);
        if (BrowserExtensionLinks.TryOpen(edge, shortcuts: true)) return;
        if (await Dialogs.ConfirmAsync(Host, browser + " 快捷键",
                $"在 {browser} 地址栏打开以下页面，找到 Keep Password，即可设置或清空自动填充快捷键。\n\n{address}", "复制地址"))
            await ClipboardService.CopyAsync(Host, address, sensitive: false);
    }
}
