using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using KeepPassword.App.Platform.Mac;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Autofill;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public class MacDesktopTests
{
    [Theory]
    [InlineData("discover-candidates", false)]
    [InlineData("browser-search", false)]
    [InlineData("browser-save", false)]
    [InlineData("browser-update", false)]
    [InlineData("browser-spaces", true)]
    [InlineData("fill-candidate", true)]
    [InlineData("fill-otp", true)]
    public void TouchIdOnlyForPopupOrSelectedAccount(string operation, bool allowed)
    {
        AutofillRequest Request(string? key) => new()
        {
            Operation = operation, ShortKey = key, EntryId = Guid.NewGuid(), AccountId = Guid.NewGuid()
        };
        Assert.Equal(allowed, AppHost.CanRequestTouchId(Request(null)));
        Assert.Equal(allowed, AppHost.CanRequestTouchId(Request("")));
        Assert.False(AppHost.CanRequestTouchId(Request("typed")));
        Assert.False(AppHost.CanRequestTouchId(new AutofillRequest { Operation = "fill-candidate" }));
    }

    [AvaloniaFact]
    public void QuickSearchUsesDeviceSessionWithoutAskingForShortKey()
    {
        var dir = Directory.CreateTempSubdirectory("kp-quick-device-");
        var window = new QuickSearchWindow(null, (_, _) => throw new InvalidOperationException());
        try
        {
            using var session = new VaultStore(KdfProfile.Fast).CreateSession(
                Path.Combine(dir.FullName, "sample.kpvault"), "sample", "test master password", "test short key");
            window.TouchIdAuthorize = (read, token) =>
            {
                token.ThrowIfCancellationRequested();
                window.AttachSession(session);
                return Task.FromResult(read(session));
            };
            window.Show();
            window.FindControl<Button>("UnlockSearchButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.FindControl<Button>("RecentButton")!.IsVisible);
            Assert.False(window.FindControl<Button>("UnlockSearchButton")!.IsVisible);
            Assert.False(window.FindControl<Border>("AuthorizationPanel")!.IsVisible);
        }
        finally
        {
            window.Close();
            dir.Delete(true);
        }
    }

    [AvaloniaFact]
    public void QuickSearchTouchIdCancellationAllowsShortKeyAndRetry()
    {
        var attempts = 0;
        var typed = 0;
        var window = new QuickSearchWindow(null, (key, _) =>
        {
            Assert.Equal("test", key);
            typed++;
            throw new UnlockFailedException("test");
        });
        window.TouchIdAuthorize = (_, _) =>
        {
            attempts++;
            throw new TouchIdException("已取消", cancelled: true);
        };
        try
        {
            window.Show();
            Assert.Equal(0, attempts);
            void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("UnlockSearchButton");
            Assert.Equal(1, attempts);
            Assert.True(window.FindControl<Button>("TouchIdRetry")!.IsVisible);
            Click("TouchIdRetry");
            Assert.Equal(2, attempts);
            var key = window.FindControl<TextBox>("ShortKeyBox")!;
            Assert.False(key.IsReadOnly);
            key.Text = "test";
            Click("ConfirmCopyButton");
            Assert.Equal(1, typed);
            Assert.Equal(2, attempts);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ClosingQuickSearchCancelsPendingTouchId()
    {
        CancellationToken pending = default;
        var window = new QuickSearchWindow(null, (_, _) => throw new InvalidOperationException());
        window.TouchIdAuthorize = async (_, token) =>
        {
            pending = token;
            await Task.Delay(Timeout.Infinite, token);
            return null;
        };
        window.Show();
        window.FindControl<Button>("UnlockSearchButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Close();
        Assert.True(pending.IsCancellationRequested);
    }

    [Theory]
    [InlineData(-1, false, false)]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    [InlineData(3, true, true)]
    [InlineData(255, false, false)]
    public void TouchIdAutomaticPromptsAreIndependent(int flags, bool launch, bool afterLock)
    {
        using var marker = new MemoryStream(flags < 0 ? [1] : [1, (byte)flags]);
        Assert.Equal(launch, DeviceUnlock.ReadAutoPrompt(marker, false));
        marker.Position = 0;
        Assert.Equal(afterLock, DeviceUnlock.ReadAutoPrompt(marker, true));
    }

    [Fact]
    public void TouchIdCancellationAndMissingEntitlementsHaveDifferentGuidance()
    {
        Assert.True(Assert.Throws<TouchIdException>(() => TouchIdException.Check(-128)).Cancelled);
        var signing = Assert.Throws<TouchIdException>(() => TouchIdException.Check(-34018));
        Assert.False(signing.SystemSettings);
        Assert.Contains("签名", signing.Message);
        Assert.Contains("短密钥", Assert.Throws<TouchIdException>(() => TouchIdException.Check(-25300)).Message);
    }

    [Fact]
    public void MenuBarTemplateHasTransparentBackgroundAndKeyhole()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var stream = MacMenuIcon.Create();
        using var icon = SkiaSharp.SKBitmap.Decode(stream);
        Assert.Equal(36, icon.Width);
        Assert.Equal(0, icon.GetPixel(0, 0).Alpha);
        Assert.Equal(0, icon.GetPixel(18, 15).Alpha);
        Assert.Equal(255, icon.GetPixel(9, 15).Alpha);
        Assert.All(icon.Pixels, pixel => Assert.Equal(0, pixel.Red | pixel.Green | pixel.Blue));
    }

    [AvaloniaFact]
    public void MainWindowUsesPlatformChromeAndLayout()
    {
        var main = new MainWindow();
        try
        {
            var root = main.FindControl<Grid>("VaultRoot")!;
            root.IsVisible = true;
            main.Show();
            main.UpdateLayout();
            var row = Assert.IsType<StackPanel>(main.FindControl<Button>("NavItems")!.Content);
            var mac = OperatingSystem.IsMacOS();
            Assert.True(main.ExtendClientAreaToDecorationsHint);
            var drag = main.FindControl<Border>("DragRegion")!;
            if (mac)
            {
                Assert.Equal(174, drag.Bounds.Width);
                Assert.True(main.FindControl<DockPanel>("VaultSidebar")!.Bounds.Y >= drag.Height);
                Assert.True(main.ExtendClientAreaChromeHints.HasFlag(Avalonia.Platform.ExtendClientAreaChromeHints.OSXThickTitleBar));
            }
            Assert.Equal(mac ? Orientation.Horizontal : Orientation.Vertical, row.Orientation);
            Assert.Equal(mac ? 174 : 100, root.ColumnDefinitions[0].Width.Value);
            if (!mac) return;

            main.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Equal(Color.Parse("#FAFAFB"), Assert.IsAssignableFrom<ISolidColorBrush>(root.Background).Color);
            main.RequestedThemeVariant = ThemeVariant.Dark;
            Assert.Equal(Color.Parse("#1C1C1E"), Assert.IsAssignableFrom<ISolidColorBrush>(root.Background).Color);
            var commands = NativeMenu.GetMenu(main)!.Items.OfType<NativeMenuItem>()
                .SelectMany(group => group.Menu!.Items.OfType<NativeMenuItem>());
            Assert.Contains(commands, item => item.Header == "快捷搜索");
            Assert.True(ShortcutPreferences.UsesWindowFallback(ShortcutAction.QuickSearch));
            Assert.Contains(commands, item => item.Gesture is { Key: Key.W, KeyModifiers: KeyModifiers.Meta });
        }
        finally { main.Close(); }
    }

    [AvaloniaFact]
    public void RecordingCannotOverrideMacWindowCommands()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var before = ShortcutPreferences.Get(ShortcutAction.Find);
        ShortcutPreferences.BeginCapture();
        Assert.NotNull(ShortcutPreferences.Set(ShortcutAction.Find, new AutofillHotkey(HotkeyModifiers.Win, "W")));
        Assert.False(ShortcutPreferences.Capturing);
        Assert.Equal(before, ShortcutPreferences.Get(ShortcutAction.Find));
    }

    [AvaloniaFact]
    public void SettingsStayInMainWindowAndClearWhenLocked()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var dir = Directory.CreateTempSubdirectory("kp-mac-settings-");
        var location = new VaultLocation(Path.Combine(dir.FullName, "settings.json"), dir.FullName);
        var store = new VaultStore(KdfProfile.Fast);
        using var session = store.CreateSession(location.VaultFile, "sample", "test master password", "test short key");
        var main = new MainWindow(store, location, false);
        try
        {
            main.Show();
            main.ShowSettingsPage();
            Assert.Empty(main.OwnedWindows);
            main.ShowVault(session);
            var button = main.FindControl<Button>("NavSettings")!;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var page = main.FindControl<Border>("SettingsPage")!;
            var view = Assert.IsType<SettingsView>(page.Child);
            Assert.True(page.IsVisible);
            Assert.Contains("active", button.Classes);
            view.FindControl<TextBox>("SettingsSearchBox")!.Text = "指纹";
            Assert.True(view.FindControl<StackPanel>("SecuritySettings")!.IsVisible);
            Assert.True(view.FindControl<Border>("TouchIdCard")!.IsVisible);
            Assert.Equal("启用 Touch ID…", view.FindControl<Button>("TouchIdManage")!.Content);
            Assert.False(view.FindControl<Grid>("TouchIdOptions")!.IsVisible);
            Assert.Empty(main.OwnedWindows);
            main.FindControl<Button>("NavItems")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(page.IsHitTestVisible);
            main.ShowSettingsPage();
            Assert.True(page.IsHitTestVisible);
            Assert.Same(view, page.Child);
            Assert.Empty(main.OwnedWindows);
            var activations = 0;
            main.Activated += (_, _) => activations++;
            main.ShowUnlockScreen(silent: true);
            Assert.Equal(0, activations);
            Assert.Null(main.View);
            Assert.True(main.FindControl<UnlockView>("UnlockRoot")!.IsVisible);
            Assert.False(page.IsVisible);
            Assert.Empty(view.FindControl<TextBlock>("AccountText")!.Text!);
        }
        finally
        {
            main.Close();
            dir.Delete(true);
        }
    }
}
