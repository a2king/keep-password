using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Tests;

public class QuickSearchWindowTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LockedSearch_SupportsExplicitUnlockAndUnlockOnCopy(bool coldStart)
    {
        var path = Path.Combine(Path.GetTempPath(), $"kp-locked-search-{Guid.NewGuid():N}.kpvault");
        var store = new VaultStore(KdfProfile.Fast);
        using var desktop = store.CreateSession(path, "test", "test-master", "test-short-key");
        desktop.Upsert(new VaultEntry
        {
            Name = "网站", Note = "私人备注", Url = "https://example.test", Tags = ["客户"],
            Accounts = [new VaultAccount { Username = "tester", Password = "dummy-password", TotpSecret = "JBSWY3DPEHPK3PXP" }]
        });
        desktop.Save();
        var index = QuickSearchIndex.Capture(desktop.Entries);
        Assert.Empty(index[0].Entry.Note);
        Assert.Empty(index[0].Entry.Accounts[0].Password);
        Assert.Null(index[0].Entry.Accounts[0].TotpSecret);
        desktop.Lock();

        var checks = 0;
        VaultSession? shared = null;
        var window = new QuickSearchWindow(coldStart ? null : index, (key, read) =>
        {
            checks++;
            shared ??= store.UnlockWithShortKey(path, key);
            if (!shared.VerifyShortKey(key)) throw new UnlockFailedException("短密钥不正确。");
            return Task.FromResult(read(shared));
        });
        try
        {
            window.Show();
            var search = window.FindControl<TextBox>("SearchBox")!;
            var results = window.FindControl<ListBox>("ResultsList")!;
            var key = window.FindControl<TextBox>("ShortKeyBox")!;
            var confirm = window.FindControl<Button>("ConfirmCopyButton")!;
            var clipboard = window.Clipboard!;
            Assert.False(results.IsVisible);
            Assert.Equal(0, results.ItemCount);
            search.Text = "客户";
            if (coldStart)
            {
                var unlock = window.FindControl<Button>("UnlockSearchButton")!;
                await WaitForAsync(() => unlock.IsVisible);
                unlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                key.Text = "test-short-key";
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(shared?.IsUnlocked);
                Assert.False(unlock.IsVisible);
            }
            await WaitForAsync(() => results.ItemCount == 1);
            Assert.Equal(coldStart ? 1 : 0, checks);

            window.UpdateLayout();
            CopyButton(results, "密码").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            key.Text = "wrong-key";
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("请输入正确的短密钥。", window.FindControl<TextBlock>("AuthorizationError")!.Text);
            Assert.NotEqual("dummy-password", await clipboard.TryGetTextAsync());

            key.Text = "test-short-key";
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var toast = window.FindControl<Border>("CopyToast")!;
            await WaitForAsync(() => toast.IsVisible);
            Assert.True(window.IsVisible);
            Assert.False(window.FindControl<Border>("AuthorizationPanel")!.IsVisible);
            Assert.True(search.IsFocused);
            Assert.Equal("客户", search.Text);
            Assert.Equal(0, results.SelectedIndex);
            Assert.Equal("dummy-password", await clipboard.TryGetTextAsync());
            Assert.True(shared?.IsUnlocked);
            Assert.False(window.FindControl<Button>("UnlockSearchButton")!.IsVisible);
            if (coldStart)
            {
                await Task.Delay(2600);
                Assert.True(toast.IsVisible);
                await Task.Delay(1200);
                Assert.False(toast.IsVisible);
                Assert.True(window.IsVisible);
            }
            await clipboard.ClearAsync();
        }
        finally
        {
            window.Close();
            shared?.Dispose();
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 50 && !condition(); attempt++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    [AvaloniaFact]
    public async Task CopyButtonsBelongToTheirOwnRowAndSensitiveActionsRequireAuthorization()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kp-quick-search-{Guid.NewGuid():N}.kpvault");
        using var session = new VaultStore(KdfProfile.Fast).CreateSession(path, "test", "test-master", "test-short-key");
        session.Upsert(new VaultEntry
        {
            Name = "A 网站",
            Url = "https://example.test",
            Accounts = [new VaultAccount { Username = "tester", Password = "dummy-password" }]
        });
        session.Upsert(new VaultEntry
        {
            Name = "B 网站",
            Url = "https://other.test",
            Accounts = [new VaultAccount { Username = "other-user", Password = "other-password" }]
        });
        for (var i = 0; i < 30; i++)
        {
            session.Upsert(new VaultEntry
            {
                Name = $"批量条目 {i:D2}",
                Accounts = [new VaultAccount { Username = $"example-{i}", Password = "dummy-password" }]
            });
        }
        var window = new QuickSearchWindow(session);
        try
        {
            window.Show();
            window.UpdateLayout();
            var results = window.FindControl<ListBox>("ResultsList")!;
            var authorization = window.FindControl<Border>("AuthorizationPanel")!;
            var key = window.FindControl<TextBox>("ShortKeyBox")!;
            var confirm = window.FindControl<Button>("ConfirmCopyButton")!;
            Assert.False(results.IsVisible);
            Assert.Equal(SystemDecorations.None, window.SystemDecorations);
            Assert.InRange(window.ClientSize.Height, 62, 66);
            var search = window.FindControl<TextBox>("SearchBox")!;
            search.Text = "网站";
            await WaitForAsync(() => results.ItemCount == 2);
            window.UpdateLayout();
            Assert.False(authorization.IsVisible);

            var password = CopyButton(results, "密码", rowIndex: 1);
            var listHeight = results.Bounds.Height;
            password.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("other-user", window.FindControl<TextBlock>("AuthorizationContext")!.Text);
            window.UpdateLayout();
            Assert.Equal(listHeight, results.Bounds.Height);
            Assert.True(authorization.IsVisible);
            key.Text = "wrong-key";
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.IsVisible);
            Assert.Equal("请输入正确的短密钥。", window.FindControl<TextBlock>("AuthorizationError")!.Text);
            Assert.False(results.IsEffectivelyEnabled);
            key.Text = "discard";
            window.FindControl<Button>("CancelAuthorizationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(results.IsEffectivelyEnabled);
            Assert.True(window.FindControl<TextBox>("SearchBox")!.IsFocused);
            Assert.Equal(1, results.SelectedIndex);
            Assert.False(authorization.IsVisible);
            Assert.Equal("", key.Text);

            password.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            results.SelectedIndex = 0;
            Assert.False(authorization.IsVisible);
            Assert.Equal("", key.Text);

            search.Text = "example-01";
            search.Text = "批量条目";
            await WaitForAsync(() => results.ItemCount == 30);
            window.UpdateLayout();
            Assert.InRange(results.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 29);
            search.Text = "";
            await WaitForAsync(() => !results.IsVisible);
            Assert.Equal(0, results.ItemCount);
        }
        finally
        {
            window.Close();
        }
    }
    private static Button CopyButton(ListBox results, string label, int rowIndex = 0) =>
        results.GetVisualDescendants().OfType<Button>().Single(button =>
            Equals(button.Content, label) &&
            ReferenceEquals(button.FindAncestorOfType<ListBoxItem>()?.DataContext, results.Items[rowIndex]));

}
