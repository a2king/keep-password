using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public class AsciiInputTests
{
    [AvaloniaTheory]
    [InlineData("NewKeyBox")]
    [InlineData("ConfirmBox")]
    [InlineData("MasterBox")]
    [InlineData("CurrentMasterBox")]
    [InlineData("NewMasterBox")]
    [InlineData("ConfirmMasterBox")]
    public async Task SettingsPasswordFields_RejectNonAsciiTypingAndPaste(string name)
    {
        var settings = new SettingsView();
        var window = new Window { Content = settings, Width = 1000, Height = 900 };
        var path = Path.Combine(Path.GetTempPath(), $"kp-settings-ascii-{Guid.NewGuid():N}.kpvault");
        using var session = new VaultStore(KdfProfile.Fast).CreateSession(path, "test", "test-master", "test-short-key");
        window.Show();
        try
        {
            settings.Show(session, new VaultLocation(), null);
            settings.FindControl<TextBox>("SettingsSearchBox")!.Text = "短密钥";
            var button = name.Contains("Master") && name != "MasterBox" ? "ChangeMasterPasswordButton" : "ChangeShortKeyButton";
            settings.FindControl<Button>(button)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = Assert.Single(window.OwnedWindows);
            var box = settings.FindControl<TextBox>(name)!;
            box.BringIntoView();
            dialog.UpdateLayout();
            box.Focus();
            dialog.KeyTextInput("Abc123!@# +/=");
            Assert.Equal("Abc123!@# +/=", box.Text);
            dialog.KeyTextInput("中文");
            Assert.Equal("Abc123!@# +/=", box.Text);
            var reveal = Assert.IsType<Button>(box.InnerRightContent);
            reveal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(box.RevealPassword);
            dialog.KeyTextInput("混合ABC");
            Assert.Equal("Abc123!@# +/=", box.Text);

            // Use only the isolated headless clipboard, never the user's desktop clipboard.
            await dialog.Clipboard!.SetTextAsync("new中文password");
            box.SelectAll();
            box.Paste();
            await Task.Yield();
            Assert.Equal("Abc123!@# +/=", box.Text);
            Assert.Equal(0, box.SelectionStart);
            Assert.Equal(box.Text!.Length, box.SelectionEnd);

            await dialog.Clipboard.SetTextAsync("Next-pass_42!");
            box.Paste();
            await Task.Yield();
            Assert.Equal("Next-pass_42!", box.Text);
            Assert.False(InputMethod.GetIsInputMethodEnabled(box));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void OrdinarySettingsFields_StillAcceptChinese()
    {
        var settings = new SettingsView();
        var window = new Window { Content = settings };
        window.Show();
        try
        {
            settings.FindControl<TextBox>("SettingsSearchBox")!.Text = "标签";
            var box = settings.FindControl<TextBox>("NewTagBox")!;
            box.Focus();
            window.KeyTextInput("工作账号");
            Assert.Equal("工作账号", box.Text);
            Assert.True(InputMethod.GetIsInputMethodEnabled(box));
        }
        finally { window.Close(); }
    }
}
