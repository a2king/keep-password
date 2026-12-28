using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public sealed class ObjectBackupLayoutTests
{
    [AvaloniaFact]
    public async Task BackupFormScrollsBesideItsFieldsWhileSaveStaysVisible()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kp-backup-layout-{Guid.NewGuid():N}.kpvault");
        using var session = new VaultStore(KdfProfile.Fast).CreateLocalSession(path, "short-key");
        using var coordinator = new ObjectBackupCoordinator();
        var owner = new Window();
        owner.Show();
        var dialog = ObjectBackupWindow.ConfigureAsync(owner, session, coordinator);
        var window = Assert.Single(owner.OwnedWindows);
        try
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.Equal(window.MinHeight, window.ClientSize.Height);
            var scroller = Assert.Single(window.GetVisualDescendants().OfType<ScrollViewer>()
                .Where(control => control.Content is StackPanel));
            var scrollbar = Assert.Single(scroller.GetVisualDescendants().OfType<ScrollBar>()
                .Where(control => control.Orientation == Orientation.Vertical && control.IsEffectivelyVisible));
            var form = Assert.IsType<StackPanel>(scroller.Content);
            var formRight = form.TranslatePoint(new Point(form.Bounds.Width, 0), window)!.Value.X;
            var scrollbarLeft = scrollbar.TranslatePoint(default, window)!.Value.X;
            Assert.True(scrollbarLeft - formRight >= 4);
            Assert.False(scroller.AllowAutoHide);

            var includeKey = scroller.GetVisualDescendants().OfType<CheckBox>()
                .Single(checkBox => Equals(checkBox.Content, "同时备份密钥文件"));
            var provider = scroller.GetVisualDescendants().OfType<ComboBox>().Single();
            provider.SelectedIndex = 1; // OSS
            Assert.Equal(OperatingSystem.IsMacOS(), includeKey.IsChecked);
            includeKey.IsChecked = true;
            window.UpdateLayout();
            var save = window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "保存配置"));
            Assert.False(scroller.IsVisualAncestorOf(save));
            var savePosition = save.TranslatePoint(default, window)!.Value;
            window.MouseWheel(scroller.TranslatePoint(new Point(12, 24), window)!.Value, new Vector(0, -20));
            window.UpdateLayout();
            Assert.True(scroller.Offset.Y > 0);
            Assert.Equal(savePosition, save.TranslatePoint(default, window)!.Value);

            scroller.ScrollToEnd();
            window.UpdateLayout();
            var automatic = scroller.GetVisualDescendants().OfType<CheckBox>()
                .Single(checkBox => Equals(checkBox.Content, "保存后自动备份"));
            var automaticBottom = automatic.TranslatePoint(new Point(0, automatic.Bounds.Height), scroller)!.Value.Y;
            Assert.InRange(automaticBottom, 0, scroller.Viewport.Height);
        }
        finally
        {
            window.Close();
            owner.Close();
            await dialog;
            session.Dispose();
            File.Delete(path);
            File.Delete(path + ".quick");
        }
    }
}
