using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
    [Theory]
    [InlineData(400, 2)]
    [InlineData(600, 4)]
    [InlineData(800, 6)]
    [InlineData(1080, 6)]
    public void PopupUsesWholeRows(double workingHeight, int rows) =>
        Assert.Equal(58 * rows, QuickSearchWindow.ResultHeightLimit(workingHeight));

    [Fact]
    public void PersonalFieldsNeverEnterTheSearchIndex()
    {
        foreach (var kind in VaultItemKinds.All.Where(VaultItemKinds.IsPersonal))
        {
            var item = new VaultEntry { Kind = kind, Name = "Work" };
            foreach (var field in ItemTemplates.Fields(item)) item.SetField(field.Key, "private-value");
            var index = QuickSearchIndex.Capture([item], includeNotes: true).Single();
            Assert.Empty(index.Entry.Fields);
            Assert.NotEmpty(index.AvailableSecrets);
            Assert.False(EntrySearch.Matches(item, "private-value"));
        }
    }

    [Fact]
    public void SearchSeparatesSiblingAccountsAndRanksExactMatches()
    {
        var a = new VaultAccount { Username = "admin-team", Note = "private note" };
        var b = new VaultAccount { Username = "admin", Password = "dummy" };
        var entry = new VaultEntry { Name = "shared site", Accounts = [a, b] };
        var rows = QuickSearchIndex.Capture([entry], includeNotes: true);
        Assert.Equal(b.Id, QuickSearchWindow.Search(rows, "admin", false, [])[0].Account!.Id);
        Assert.Equal(a.Id, Assert.Single(QuickSearchWindow.Search(rows, "private note", false, [])).Account!.Id);
        Assert.Single(QuickSearchWindow.Search(rows, "adminteam", false, []));
        Assert.Equal(2, QuickSearchWindow.Search(rows, "shared site", false, []).Length);
        Assert.Empty(QuickSearchWindow.Search(rows, "dummy", false, []));
        Assert.Equal(b.Id, Assert.Single(QuickSearchWindow.Search(rows, "", true, [(entry.Id, b.Id)])).Account!.Id);
    }

    [AvaloniaFact]
    public void DesktopSortKeepsTheSelectedEntryAndHonorsRecentAccountUse()
    {
        var path = Path.Combine(Path.GetTempPath(), $"kp-sort-{Guid.NewGuid():N}.kpvault");
        using var session = new VaultStore(KdfProfile.Fast).CreateSession(path, "test", "test-master", "test-short-key");
        var first = new VaultEntry { Name = "Alpha", Url = "https://z.example", Accounts = [new VaultAccount { Username = "a", Password = "dummy" }] };
        var second = new VaultEntry { Name = "Beta", Url = "https://a.example", Accounts = [new VaultAccount { Username = "b", Password = "dummy" }] };
        session.Upsert(first);
        session.Upsert(second);
        var view = new KeepPassword.App.ViewModels.MainViewModel(session, false);
        view.Load(first.Id);
        view.SortBy(1);
        Assert.Equal(first.Id, view.Entries[0].Id);
        view.SortBy(6);
        Assert.Equal(second.Id, view.Entries[0].Id);
        view.Recent.Record(first.Id, first.Accounts[0].Id);
        view.SortBy(3);
        Assert.Equal(first.Id, view.Entries[0].Id);
        Assert.Equal(first.Id, view.DetailId);
        view.Recent.Clear();
    }

    [Fact]
    public void RecentHistoryIsBoundedDeduplicatedAndClearable()
    {
        var file = Path.GetTempFileName();
        try
        {
            var usage = new RecentUsage(file);
            var id = Guid.NewGuid();
            var account = Guid.NewGuid();
            for (int i = 0; i < 35; i++) usage.Record(Guid.NewGuid(), null);
            usage.Record(id, account);
            usage.Record(id, account);
            var restored = new RecentUsage(file);
            Assert.Equal(30, restored.Snapshot().Length);
            Assert.Equal(0, restored.Rank(id, account));
            Assert.Single(restored.Snapshot().Where(x => x.Entry == id));
            restored.Clear();
            Assert.Empty(new RecentUsage(file).Snapshot());
        }
        finally { File.Delete(file); }
    }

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
            if (shared is { IsUnlocked: true }) return Task.FromResult(read(shared));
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
            if (!coldStart)
            {
                key.Text = "wrong-key";
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("请输入正确的短密钥。", window.FindControl<TextBlock>("AuthorizationError")!.Text);
                Assert.NotEqual("dummy-password", await clipboard.TryGetTextAsync());

                key.Text = "test-short-key";
                confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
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
    public async Task UnlockedSearchCopiesTheSelectedRowWithoutAnotherPrompt()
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
            Assert.False(results.IsVisible);
            Assert.Equal(SystemDecorations.None, window.SystemDecorations);
            Assert.InRange(window.ClientSize.Height, 62, 66);
            var search = window.FindControl<TextBox>("SearchBox")!;
            search.Text = "网站";
            // The search task publishes the rows before the virtualized list has
            // applied the second row's item template on the UI thread.
            await WaitForAsync(() =>
            {
                window.UpdateLayout();
                return results.ItemCount == 2 && results.ContainerFromIndex(1) is ListBoxItem row &&
                    row.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "密码"));
            });
            Assert.False(authorization.IsVisible);

            var password = CopyButton(results, "密码", rowIndex: 1);
            password.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => window.FindControl<Border>("CopyToast")!.IsVisible);
            Assert.False(authorization.IsVisible);
            Assert.Equal(1, results.SelectedIndex);
            Assert.Equal("other-password", await window.Clipboard!.TryGetTextAsync());
            await window.Clipboard!.ClearAsync();

            void Shortcut(Key key) => search.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = ShortcutPreferences.CommandModifier
            });
            Shortcut(Key.U);
            await WaitForAsync(() => window.FindControl<TextBlock>("CopiedLabel")!.Text == "用户名已复制");
            Assert.Equal("other-user", await window.Clipboard!.TryGetTextAsync());
            Shortcut(Key.R);
            await WaitForAsync(() => results.ItemCount == 1);
            Assert.Equal("other-user", Assert.IsType<QuickSearchResult>(results.SelectedItem).Account!.Username);
            window.FindControl<Button>("ClearRecent")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => results.ItemCount == 0);
            await window.Clipboard.ClearAsync();
            search.Text = "example-01";
            search.Text = "批量条目";
            await WaitForAsync(() => results.ItemCount == 30);
            window.UpdateLayout();
            var rows = results.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.InRange(rows.Count, 1, 29);
            var bar = results.GetVisualDescendants().OfType<ScrollBar>().Single(b =>
                b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsVisible);
            Assert.InRange(results.Bounds.Height, 58, 348);
            Assert.Equal(0, results.Bounds.Height % 58);
            var trackLeft = bar.TranslatePoint(default, results)!.Value.X;
            Assert.All(rows.Where(row => row.Bounds.Width > 0), row =>
            {
                var right = row.TranslatePoint(new Point(row.Bounds.Width, 0), results)!.Value.X;
                Assert.True(trackLeft - right >= 4, $"Card ends at {right}, scrollbar starts at {trackLeft}");
            });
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
