using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Autofill;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Paths;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public class SettingsNavigationTests
{
    [AvaloniaFact]
    public void ShortcutsKeepLegacyBindingAndRestoreOriginalAfterConflict()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kp-shortcuts-{Guid.NewGuid():N}.json");
        var original = new AutofillHotkey(HotkeyModifiers.Ctrl, "F");
        var occupied = original with { Key = "B" };
        AutofillHotkey? registered = null;
        try
        {
            CacheDirectory.SetAutofillHotkey(path, original.ToString());
            ShortcutPreferences.Initialize(path);
            Assert.Equal(original, ShortcutPreferences.Get(ShortcutAction.Autofill));
            var findDefault = ShortcutPreferences.Definitions.Single(item => item.Action == ShortcutAction.Find).Default;
            Assert.Equal(original == findDefault ? null : findDefault, ShortcutPreferences.Get(ShortcutAction.Find));
            ShortcutPreferences.Attach(ShortcutAction.Autofill, new TestRegistration(), key =>
            {
                registered = key == occupied ? null : key;
                return registered is not null;
            }, () => registered = null);

            ShortcutPreferences.BeginCapture();
            Assert.Null(registered);
            Assert.NotNull(ShortcutPreferences.Set(ShortcutAction.Autofill, occupied));
            Assert.Equal(original, registered);
            Assert.Equal(original, ShortcutPreferences.Get(ShortcutAction.Autofill));
            Assert.Contains("已绑定", ShortcutPreferences.Set(ShortcutAction.Autofill,
                ShortcutPreferences.Get(ShortcutAction.QuickSearch)));
            Assert.Equal(original, registered);

            Assert.Null(ShortcutPreferences.Set(ShortcutAction.Autofill, null));
            Assert.Null(registered);
            ShortcutPreferences.Initialize(path);
            Assert.Null(ShortcutPreferences.Get(ShortcutAction.Autofill));
            Assert.Null(ShortcutPreferences.ResetDefaults());
            Assert.Equal(ShortcutPreferences.Definitions.Single(item => item.Action == ShortcutAction.Autofill).Default, registered);
        }
        finally
        {
            ShortcutPreferences.DetachAll();
            ShortcutPreferences.Initialize();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task SearchFindsCategoriesAndTheShortKeyFormClearsOnClose()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kp-settings-{Guid.NewGuid():N}.kpvault");
        using var session = new VaultStore(KdfProfile.Fast).CreateSession(path, "test", "test-master", "test-short-key");
        var settings = new SettingsView();
        var window = new Window { Content = settings };
        try
        {
            window.Show();
            settings.Show(session, new VaultLocation(), null);
            var categories = settings.FindControl<ListBox>("SettingsNavigation")!;
            var search = settings.FindControl<TextBox>("SettingsSearchBox")!;
            Assert.Equal(8, categories.ItemCount);
            Assert.True(settings.FindControl<StackPanel>("GeneralSettings")!.IsVisible);
            window.UpdateLayout();
            var themes = settings.FindControl<ListBox>("ThemeChoice")!;
            Assert.Equal(3, themes.ItemCount);
            Assert.NotNull(themes.SelectedItem);
            Assert.True(themes.Bounds.Height >= 60);
            AssertChoiceSize("MotionChoice");
            search.Text = "备份";
            Assert.Equal(1, categories.ItemCount);
            Assert.True(settings.FindControl<StackPanel>("DataSettings")!.IsVisible);
            search.Text = "短密钥";
            Assert.True(settings.FindControl<StackPanel>("SecuritySettings")!.IsVisible);
            window.UpdateLayout();
            if (OperatingSystem.IsWindows()) AssertChoiceSize("AutoLockWait");
            AssertChoiceSize("ClipboardWait");

            void AssertChoiceSize(string name)
            {
                var choice = settings.FindControl<ComboBox>(name)!;
                Assert.Equal(144, choice.Bounds.Width);
                Assert.Equal(34, choice.Bounds.Height);
                Assert.NotNull(choice.SelectedItem);
            }
            var shortKey = settings.FindControl<TextBox>("MasterBox")!;
            Assert.False(shortKey.IsEffectivelyVisible);
            var modify = settings.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, "修改…"));
            modify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.True(shortKey.IsEffectivelyVisible);
            shortKey.Text = "temporary";
            var cancel = dialog.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, "取消"));
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(window.OwnedWindows);
            await Task.Yield();
            Assert.True(string.IsNullOrEmpty(shortKey.Text));
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
            window.Close();
            File.Delete(path);
        }
    }

    private sealed class TestRegistration : IDisposable
    {
        public void Dispose() { }
    }
}
