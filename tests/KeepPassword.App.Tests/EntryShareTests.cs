using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public class EntryShareTests
{
    private static VaultEntry Example() => new()
    {
        Name = "Demo service", Kind = VaultItemKind.Server,
        Fields = { ["host"] = "demo.local", ["port"] = "22", ["privateKey"] = "excluded", ["kp.logo"] = "excluded" },
        Note = "entry note",
        CustomFields = [new() { Name = "Team", Value = "Data" }, new() { Name = "Internal", Value = "excluded", Sensitive = true }],
        Accounts =
        [
            new() { Username = "alice", Password = "first*", Note = "admin note", TotpSecret = "excluded",
                PasswordHistory = [new("excluded", DateTimeOffset.UtcNow)] },
            new() { Username = "bob", Password = "second!", Note = "reader note" }
        ]
    };

    [Fact]
    public void SelectAccountsAndPresets()
    {
        var entry = Example();
        var share = new EntryShare(entry, entry.Accounts[1].Id);
        var basic = share.Render(false);
        Assert.Contains("bob", basic);
        Assert.DoesNotContain("alice", basic);
        Assert.DoesNotContain("second!", basic);
        Assert.DoesNotContain("note", basic);
        share.Apply(SharePreset.Credentials);
        Assert.Contains("second!", share.Render(false));
        Assert.DoesNotContain("note", share.Render(false));
        share.Accounts[0].Selected = true;
        share.Apply(SharePreset.Full);
        var full = share.Render(false);
        Assert.Equal(2, full.Split("demo.local").Length);
        Assert.Contains("entry note", full);
        Assert.Contains("Team：Data", full);
        Assert.DoesNotContain("excluded", full);
        Assert.True(full.IndexOf("admin note") < full.IndexOf("bob"));
        Assert.Contains("first*", full);
        Assert.Contains("reader note", full);
        share.Apply(SharePreset.Basic);
        Assert.Equal(2, share.Accounts.Count(x => x.Selected));
        Assert.DoesNotContain("second!", share.Render(false));
    }

    [Fact]
    public void MarkdownPreservesLiteralTextAndOmitsKeyAuthPassword()
    {
        var entry = Example();
        entry.Accounts[0].Auth = FieldKeys.AuthSshKey;
        entry.Note = new string((char)96, 4);
        var share = new EntryShare(entry, null);
        share.Apply(SharePreset.Full);
        var output = share.Render(true);
        Assert.DoesNotContain("first*", output);
        Assert.StartsWith(new string((char)96, 5), output);
        Assert.Contains(share.Render(false), output);
    }

    [AvaloniaFact]
    public async Task PreviewEditsOnlyAffectClipboard()
    {
        var entry = Example();
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = new ShareWindow(entry, null, text => ClipboardService.CopyShareAsync(owner, text));
            dialog.Show(owner);
            var preview = dialog.FindControl<TextBox>("Preview")!;
            var preset = dialog.FindControl<ComboBox>("Preset")!;
            preset.SelectedIndex = 1;
            Assert.Contains("first*", preview.Text);
            dialog.FindControl<Button>("Edit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(preset.IsEnabled);
            preview.Text = "temporary test";
            dialog.FindControl<Button>("CopyShare")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 50 && dialog.IsVisible; i++) await Task.Delay(10);
            Assert.False(dialog.IsVisible);
            Assert.Equal("temporary test", await owner.Clipboard!.TryGetTextAsync());
            Assert.Equal("Demo service", entry.Name);
            Assert.Equal("first*", entry.Accounts[0].Password);
        }
        finally { owner.Close(); }
    }
}
