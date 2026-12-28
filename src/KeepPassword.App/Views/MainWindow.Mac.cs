using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using KeepPassword.App.Services;
using KeepPassword.Core.Autofill;

namespace KeepPassword.App.Views;

public partial class MainWindow
{
    // Consume once, before the system sheet changes activation. Cancellation
    // must never immediately present another biometric prompt.
    private bool _promptOnOpen;
    private bool _promptAfterLock;

    private void InstallTouchIdPrompts()
    {
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && !IsVisible)
            {
                UnlockRoot.CancelTouchId();
                _promptOnOpen = true;
            }
            if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized)
                UnlockRoot.CancelTouchId();
        };
        // Only an actual return to the window may consume an after-lock prompt.
        // Mouse movement and activation events queued before the lock must not trigger it.
        Activated += (_, _) => QueueTouchIdPrompt();
        Opened += (_, _) => QueueTouchIdPrompt();
    }

    private int _promptRevision;

    private void QueueTouchIdPrompt()
    {
        var revision = _promptRevision;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (revision == _promptRevision) PromptIfNeeded();
        });
    }

    internal void ArmTouchId(bool afterLock)
    {
        _promptRevision++;
        _promptOnOpen = !afterLock;
        _promptAfterLock = afterLock;
    }

    private void PromptIfNeeded()
    {
        if (!IsVisible || !IsActive || WindowState == WindowState.Minimized || !IsEnabled ||
            (!_promptOnOpen && !_promptAfterLock)) return;
        var afterLock = _promptAfterLock;
        _promptOnOpen = _promptAfterLock = false;
        if (UnlockRoot.IsVisible) UnlockRoot.PromptTouchId(afterLock);
    }

    private readonly Dictionary<ShortcutAction, NativeMenuItem> _macCommands = new();

    private static void ApplyMacStyles(Window window)
    {
        var uri = new Uri("avares://KeepPassword/Styles/MacDesktop.axaml");
        window.Styles.Add(new StyleInclude(uri) { Source = uri });
        window.FontFamily = FontFamily.Default;
    }

    private void ApplyMacChrome()
    {
        // Place the native traffic lights in the sidebar beside the search toolbar.
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.PreferSystemChrome |
            Avalonia.Platform.ExtendClientAreaChromeHints.OSXThickTitleBar;
        ExtendClientAreaTitleBarHeightHint = 52;
        DragRegion.HorizontalAlignment = HorizontalAlignment.Left;
        DragRegion.Width = 174;
        DragRegion.Height = 52;
        ItemsHeading.PointerPressed += OnTitleBarPressed;
        ApplyMacStyles(this);
        VaultRoot.ColumnDefinitions[0].Width = new GridLength(174);
        NavigationRail.Margin = default;
        NavigationRail.CornerRadius = default;
        NavigationRail.BorderThickness = new Thickness(0, 0, 1, 0);
        NavigationRail.BoxShadow = default;
        SidebarLogo.IsVisible = false;
        VaultSidebar.Margin = new Thickness(0, 54, 0, 12);
        foreach (var button in new[] { NavItems, NavTotp, NavGenerator, NavAudit, NavBreach,
                     NavSettings, ThemeToggleButton, VaultLockButton })
        {
            if (button.Content is not StackPanel row) continue;
            row.Orientation = Orientation.Horizontal;
            row.HorizontalAlignment = HorizontalAlignment.Left;
            row.Spacing = 9;
            foreach (var label in row.Children.OfType<TextBlock>())
            {
                label.VerticalAlignment = VerticalAlignment.Center;
                if (label.MaxWidth < double.PositiveInfinity) continue; // Secondary account label.
                label.FontSize = 13;
                label.FontWeight = FontWeight.Normal;
            }
            foreach (var icon in row.Children.OfType<PathIcon>()) icon.Width = icon.Height = 17;
        }

        foreach (var page in new[] { GeneratorPage, TotpPage, AuditPage, BreachPage, SettingsPage })
            page.Padding = new Thickness(0, 12, 0, 0);
        ItemsListPane.Margin = new Thickness(20, 10, 20, 12);
        // Avalonia subtracts vertical padding from the virtualized scroll extent.
        // Each row already includes a 12 px bottom gutter.
        AccountScroller.Padding = new Thickness(12, 0);
        ItemsHeading.FontSize = 19;
        ItemsHeading.FontWeight = FontWeight.SemiBold;
        ItemsHeading.Margin = new Thickness(0, 0, 18, 0);
        SearchBox.LetterSpacing = 0;
        SearchBox.Padding = new Thickness(34, 4, 34, 4);
        NewItemButton.MinWidth = 78;
        NewItemButton.Padding = new Thickness(12, 3);
        SpaceSelector.Padding = new Thickness(10, 4);
        foreach (var control in new TemplatedControl[] { SearchBox, NewItemButton, SpaceSelector })
        {
            control.MinHeight = control.Height = 34;
            control.CornerRadius = new CornerRadius(8);
        }
        KindViewport.AllowAutoHide = TagViewport.AllowAutoHide = AccountScroller.AllowAutoHide = true;
        InstallMacWindowMenu();
        InstallTouchIdPrompts();
        // Some keyboard layouts deliver the comma to the window instead of the native menu.
        KeyDown += (_, e) =>
        {
            if (!e.Handled && e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Meta)
            {
                ShowSettingsPage();
                e.Handled = true;
            }
        };
    }

    private void InstallMacWindowMenu()
    {
        if (NativeMenu.GetMenu(this) is not { } menu) return;
        foreach (var group in menu.Items.OfType<NativeMenuItem>())
        {
            if (group.Menu is not { } submenu) continue;
            if (group.Header == "窗口")
            {
                var quickSearch = new NativeMenuItem("快捷搜索");
                quickSearch.Click += (_, _) =>
                {
                    if (!ShortcutPreferences.Capturing) QuickSearchRequested?.Invoke();
                };
                submenu.Items.Add(quickSearch);
            }
            foreach (var item in submenu.Items.OfType<NativeMenuItem>())
            {
                switch (item.Gesture?.Key)
                {
                    case Key.N: _macCommands[ShortcutAction.NewItem] = item; break;
                    case Key.S: _macCommands[ShortcutAction.Save] = item; break;
                    case Key.F: _macCommands[ShortcutAction.Find] = item; break;
                }
            }
            if (_macCommands.TryGetValue(ShortcutAction.NewItem, out var create) && submenu.Items.Contains(create))
                AddCloseMenuItem(submenu, this);
        }
        RefreshMacMenuGestures();
    }

    private static void AddCloseMenuItem(NativeMenu menu, Window window)
    {
        var close = new NativeMenuItem("关闭窗口") { Gesture = new KeyGesture(Key.W, KeyModifiers.Meta) };
        close.Click += (_, _) => { if (!ShortcutPreferences.Capturing && window.IsActive) window.Close(); };
        if (menu.Items.Count > 0) menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(close);
    }

    private void RefreshMacMenuGestures()
    {
        foreach (var (action, item) in _macCommands)
        {
            var hotkey = ShortcutPreferences.Get(action);
            if (hotkey is null)
            {
                item.Gesture = null;
                continue;
            }
            var modifiers = KeyModifiers.None;
            if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Win)) modifiers |= KeyModifiers.Meta;
            if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Ctrl)) modifiers |= KeyModifiers.Control;
            if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Alt)) modifiers |= KeyModifiers.Alt;
            if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Shift)) modifiers |= KeyModifiers.Shift;
            var name = char.IsDigit(hotkey.Key[0]) ? "D" + hotkey.Key : hotkey.Key;
            item.Gesture = Enum.TryParse<Key>(name, out var key) ? new KeyGesture(key, modifiers) : null;
        }
    }
}
