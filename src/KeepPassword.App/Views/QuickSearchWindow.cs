using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeepPassword.App.Services;
using KeepPassword.App.Views.Details;
using KeepPassword.Core.Totp;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Views;

public sealed partial class QuickSearchWindow : Window
{
    private static string KeyboardHint => OperatingSystem.IsMacOS()
        ? "↑ ↓ 选择    ⌘U 用户名    ⌘P 密码    ⌘T 验证码    ⌘K 操作"
        : "↑ ↓ 选择    Ctrl+U 用户名    Ctrl+P 密码    Ctrl+T 验证码    Ctrl+K 操作";
    private const double ResultRowHeight = 58;

    internal static double ResultHeightLimit(double workingHeight) =>
        ResultRowHeight * Math.Clamp(Math.Floor((workingHeight * 0.68 - 125) / ResultRowHeight), 1, 6);

    private RecentUsage? _recent;
    private bool _showRecent;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private IReadOnlyList<QuickSearchIndex>? _index;
    private Func<string, Func<VaultSession, object?>, Task<object?>>? _authorize;
    internal Func<Func<VaultSession, object?>, CancellationToken, Task<object?>>? TouchIdAuthorize { get; set; }
    private CancellationTokenSource? _touchIdRequest;
    private CopyAction? _pendingAction;
    private bool _unlocked;
    private bool _busy;
    internal bool IsAuthorizing => _busy && AuthorizationPanel.IsVisible;
    private int _toastVersion;
    private int _searchVersion;
    private bool _searchPending;
    private string? _displayedQuery;

    public QuickSearchWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS())
        {
            ToolTip.SetTip(RecentButton, "最近使用 (⌘R)");
        }
        else
        {
            ToolTip.SetTip(RecentButton, "最近使用 (Ctrl+R)");
        }
    }

    public QuickSearchWindow(VaultSession session) : this(QuickSearchIndex.Capture(session.Entries, includeNotes: true),
        (_, read) => Task.FromResult(session.IsUnlocked ? read(session) : throw new InvalidOperationException("保险库已锁定。")))
    { AttachSession(session); }

    internal void AttachSession(VaultSession session)
    {
        _unlocked = true;
        _recent = RecentUsage.For(session);
        RecentButton.IsVisible = true;
        UnlockSearchButton.IsVisible = false;
    }

    internal QuickSearchWindow(IReadOnlyList<QuickSearchIndex>? index, Func<string, Func<VaultSession, object?>, Task<object?>> authorize) : this()
    {
        if (index is not null) _index = SortIndex(index);
        _authorize = authorize;
        UnlockSearchButton.IsVisible = true;
        Motion.AttachWindow(this);
        SearchBox.TextChanged += (_, _) =>
        {
            _showRecent = false;
            ScheduleSearch();
        };
        _searchTimer.Tick += async (_, _) => await RefreshResultsAsync();
        ResultsList.SelectionChanged += (_, _) =>
        {
            if (AuthorizationPanel.IsVisible && _pendingAction is not null) CancelAuthorization();
        };
        TouchIdRetry.Click += async (_, _) => await ConfirmCopyAsync(useTouchId: true);
        ConfirmCopyButton.Click += async (_, _) => await ConfirmCopyAsync();
        CancelAuthorizationButton.Click += (_, _) => CancelAuthorization();
        AddHandler(KeyDownEvent, OnSearchKey, RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen)
            {
                var bounds = screen.WorkingArea;
                var width = (int)Math.Round(Width * screen.Scaling);
                Position = new PixelPoint(bounds.X + (bounds.Width - width) / 2, bounds.Y + bounds.Height / 5);
                ResultsList.MaxHeight = ResultHeightLimit(bounds.Height / screen.Scaling);
            }
            SearchBox.Focus();
        };
        Closed += (_, _) =>
        {
            _searchTimer.Stop();
            _searchVersion++;
            HideCopyToast();
            ResetAuthorization();
            ResultsList.ItemsSource = null;
            _index = null;
            _authorize = null;
        };
        ScheduleSearch();
    }

    private static QuickSearchIndex[] SortIndex(IReadOnlyList<QuickSearchIndex> index) =>
        index.OrderByDescending(row => row.Entry.Favorite)
            .ThenBy(row => row.Entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private void OnRecent(object? sender, RoutedEventArgs e)
    {
        if (_busy || !_unlocked || AuthorizationPanel.IsVisible) return;
        HideCopyToast();
        _showRecent = !_showRecent;
        ScheduleSearch();
        SearchBox.Focus();
    }

    private void OnClearRecent(object? sender, RoutedEventArgs e)
    {
        _recent?.Clear();
        ScheduleSearch();
    }

    private void ScheduleSearch()
    {
        _searchVersion++;
        _searchTimer.Stop();
        RecentButton.Content = _showRecent ? "返回搜索" : "最近使用";
        ClearRecent.IsVisible = _showRecent;
        SearchResults.IsVisible = _showRecent || !string.IsNullOrWhiteSpace(SearchBox.Text);
        _searchPending = SearchResults.IsVisible && _index is not null;
        if (!_searchPending)
        {
            ResultsList.IsVisible = false;
            ResultsList.ItemsSource = null;
            ShowStatus(UnlockSearchButton.IsVisible ? "保险库已锁定" : "");
            return;
        }

        _searchTimer.Start();
    }

    private async Task RefreshResultsAsync()
    {
        _searchTimer.Stop();
        if (!_searchPending || _index is not { } index) return;
        var version = _searchVersion;
        var query = SearchBox.Text;
        var history = _recent?.Snapshot() ?? [];
        var recentOnly = _showRecent;
        var results = await Task.Run(() => Search(index, query ?? "", recentOnly, history));
        if (version != _searchVersion || !IsVisible || query != SearchBox.Text) return;
        _searchPending = false;
        _displayedQuery = query;
        // A finite viewport lets Avalonia virtualize the items even though the window sizes to content.
        ResultsList.Height = Math.Min(ResultsList.MaxHeight, results.Length * ResultRowHeight);
        ResultsList.ItemsSource = results;
        ResultsList.IsVisible = ResultsList.ItemCount > 0;
        ResultsList.SelectedIndex = ResultsList.IsVisible ? 0 : -1;
        ShowStatus(recentOnly ? (results.Length == 0 ? "还没有使用记录" : $"最近使用 · {results.Length} 个账号")
            : ResultsList.IsVisible ? KeyboardHint : "没有匹配的账号，试试名称、网址或标签");
    }

    internal static QuickSearchResult[] Search(IReadOnlyList<QuickSearchIndex> index, string query,
        bool recentOnly, (Guid Entry, Guid Account)[] history)
    {
        var needle = query.Trim();
        var matches = EntrySearch.CreateAccountMatcher(needle);
        int Score(string text) => text.Equals(needle, StringComparison.OrdinalIgnoreCase) ? 0
            : text.StartsWith(needle, StringComparison.OrdinalIgnoreCase) ? 1
            : text.Contains(needle, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
        var rows = new List<(QuickSearchIndex Row, VaultAccount? Account, int Score, int Rank)>();
        foreach (var row in index)
        {
            var entry = row.Entry;
            foreach (var account in entry.Accounts.Cast<VaultAccount?>().DefaultIfEmpty())
            {
                if (!recentOnly && !matches(entry, account)) continue;
                var rank = Array.IndexOf(history, (entry.Id, account?.Id ?? Guid.Empty));
                if (recentOnly && rank < 0) continue;
                var score = recentOnly ? 0 : Math.Min(Score(entry.Name), Score(account?.Username ?? ""));
                rows.Add((row, account, score, rank < 0 ? int.MaxValue : rank));
            }
        }
        return rows.OrderBy(r => r.Score).ThenBy(r => r.Rank).Take(100)
            .Select(r => BuildResult(r.Row, r.Account, recentOnly ? "" : needle)).ToArray();
    }

    private static QuickSearchResult BuildResult(QuickSearchIndex index, VaultAccount? account, string query)
    {
        var options = new List<CopyAction>();
        var entry = index.Entry;
        var username = account?.Username ?? "";
        var host = entry.Field(FieldKeys.Host);
        var port = entry.Field(FieldKeys.Port);
        Add("复制用户名", username);
        index.Accounts.TryGetValue(account?.Id ?? Guid.Empty, out var availability);
        if (availability is not null)
        {
            if (availability.HasPassword) AddSecret("复制密码", (_, current) => current?.Password);
            if (availability.HasCode) AddSecret("复制验证码", (source, current) => TotpGenerator.TryGenerate(current?.TotpSecret ?? "",
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out var code, out _) ? code : null);
        }
        Add("复制主机", host);
        Add("复制网址", entry.Url);
        if (entry.Kind == VaultItemKind.Server)
            Add("复制连接命令", DetailQuickActionFormatter.ServerCommand(entry.Field(FieldKeys.Protocol), host, port, username));
        if (entry.Kind == VaultItemKind.Database)
        {
            var driver = entry.Field(FieldKeys.Driver);
            var database = entry.Field(FieldKeys.Database);
            Add("复制连接串", DetailQuickActionFormatter.DatabaseConnection(driver, host, port, database, username, "", false));
            Add("复制 JDBC URL", DetailQuickActionFormatter.JdbcUrl(driver, host, port, database));
        }
        foreach (var node in entry.Nodes)
            Add("复制节点 " + node.Name, node.Port.Length == 0 ? node.Host : $"{node.Host}:{node.Port}");
        foreach (var key in index.AvailableSecrets)
            AddSecret("复制 " + (ItemTemplates.Fields(entry).FirstOrDefault(f => f.Key == key)?.Label ?? key), (current, _) => current.Field(key));
        if (availability is not null)
            foreach (var changedAt in availability.History)
                AddSecret($"复制历史密码 · {changedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
                    (_, current) => current?.PasswordHistory.FirstOrDefault(previous => previous.ReplacedAt == changedAt)?.Password);

        void AddSecret(string label, Func<VaultEntry, VaultAccount?, string?> read)
        {
            options.Add(new CopyAction(label, null, session =>
            {
                var current = session.Entries.FirstOrDefault(item => item.Id == entry.Id);
                var currentAccount = current?.Accounts.FirstOrDefault(item => item.Id == account?.Id);
                return current is null || (account is not null && currentAccount is null) ? null : read(current, currentAccount);
            }));
        }

        return new QuickSearchResult(index, account, options) { Query = query };

        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value)) options.Add(new CopyAction(label, value));
        }
    }

    private async void OnCopyAction(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CopyAction action } button
            && button.FindAncestorOfType<ListBoxItem>()?.DataContext is QuickSearchResult row)
            await ChooseRowActionAsync(row, action);
    }

    private void OnMoreActions(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: QuickSearchResult row } button || _busy || _searchPending) return;
        ShowActions(button, row, row.MoreActions);
    }

    private void ShowActions(Control button, QuickSearchResult row, IEnumerable<CopyAction> actions)
    {
        var menu = new MenuFlyout();
        foreach (var action in actions)
        {
            var item = new MenuItem { Header = action.Label };
            item.Click += (_, _) =>
            {
                menu.Hide();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ChooseRowActionAsync(row, action));
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(button);
    }

    private Task ChooseRowActionAsync(QuickSearchResult row, CopyAction action)
    {
        if (_busy || _searchPending || AuthorizationPanel.IsVisible || !ResultsList.Items.Contains(row)) return Task.CompletedTask;
        ResultsList.SelectedItem = row;
        return ChooseActionAsync(action);
    }

    private void OnUnlockSearch(object? sender, RoutedEventArgs e)
    {
        if (!_busy && UnlockSearchButton.IsVisible) ShowAuthorization(null);
    }

    private void ResetAuthorization()
    {
        _touchIdRequest?.Cancel();
        _pendingAction = null;
        ShortKeyBox.Text = "";
        AuthorizationPanel.IsVisible = false;
        AuthorizationError.IsVisible = false;
        AuthorizationContext.Text = "";
        SearchContent.IsEnabled = true;
    }

    private void ShowAuthorization(CopyAction? action)
    {
        _pendingAction = action;
        AuthorizationContext.Text = action is not null && ResultsList.SelectedItem is QuickSearchResult row
            ? string.Join(" · ", new[] { row.Name, row.Account?.Username }.Where(value => !string.IsNullOrWhiteSpace(value)))
            : "解锁后，客户端和浏览器扩展也会同步解锁。";
        ConfirmCopyButton.Content = action is null ? "解锁" : UnlockSearchButton.IsVisible ? "解锁并复制" : "确认复制";
        AuthorizationTitle.Text = action?.Label ?? "解锁保险库";
        SearchContent.IsEnabled = false;
        AuthorizationPanel.IsVisible = true;
        TouchIdRetry.IsVisible = !_unlocked && TouchIdAuthorize is not null;
        ShortKeyBox.Focus();
        if (TouchIdRetry.IsVisible) _ = ConfirmCopyAsync(useTouchId: true);
    }

    private void CancelAuthorization()
    {
        ResetAuthorization();
        SearchBox.Focus();
    }

    private void ShowStatus(string message, bool error = false)
    {
        if (error && AuthorizationPanel.IsVisible)
        {
            AuthorizationError.Text = message;
            AuthorizationError.IsVisible = true;
            return;
        }
        StatusText.Text = message;
        StatusText.Classes.Set("danger", error);
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (ShortcutPreferences.UsesWindowFallback(ShortcutAction.QuickSearch)
            && !ShortcutPreferences.Capturing
            && ShortcutPreferences.Get(ShortcutAction.QuickSearch) is { } shortcut
            && ShortcutPreferences.FromKey(e) == shortcut)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (AuthorizationPanel.IsVisible) CancelAuthorization();
            else Close();
        }
        else if (!_busy && !AuthorizationPanel.IsVisible && e.KeyModifiers == ShortcutPreferences.CommandModifier
                 && e.Key is Key.U or Key.P or Key.T or Key.K or Key.R)
        {
            e.Handled = true;
            if (e.Key == Key.R) { OnRecent(null, e); return; }
            if (_searchPending || ResultsList.SelectedItem is not QuickSearchResult selected) return;
            if (e.Key == Key.K)
            {
                ShowActions(ResultsList.ContainerFromIndex(ResultsList.SelectedIndex) ?? SearchBox, selected, selected.Actions);
                return;
            }
            var label = e.Key switch { Key.U => "复制用户名", Key.P => "复制密码", _ => "复制验证码" };
            if (selected.Actions.FirstOrDefault(a => a.Label == label) is { } copy) _ = ChooseActionAsync(copy);
            else ShowStatus("当前账号不支持" + label);
        }
        else if (!_searchPending && SearchBox.IsFocused && (e.Key is Key.Up or Key.Down) && ResultsList.ItemCount > 0)
        {
            e.Handled = true;
            ResultsList.SelectedIndex = Math.Clamp(ResultsList.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, ResultsList.ItemCount - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedIndex);
        }
        else if (e.Key == Key.Enter && ShortKeyBox.IsFocused && AuthorizationPanel.IsVisible)
        {
            e.Handled = true;
            _ = ConfirmCopyAsync();
        }
        else if (e.Key == Key.Enter && SearchBox.IsFocused && _index is null)
        {
            e.Handled = true;
            OnUnlockSearch(null, e);
        }
        else if (e.Key == Key.Enter && (SearchBox.IsFocused || e.Source is ListBox or ListBoxItem)
                 && ResultsList.SelectedItem is QuickSearchResult row && row.InlineActions.FirstOrDefault() is { } action)
        {
            e.Handled = true;
            _ = ChooseActionAsync(action);
        }
    }

    private Task ChooseActionAsync(CopyAction action)
    {
        if (_busy || _searchPending || _displayedQuery != SearchBox.Text || _authorize is null) return Task.CompletedTask;
        HideCopyToast();
        ResetAuthorization();
        if (action.ReadSecret is null) return CopyAsync(action.PublicValue, action);

        if (_unlocked)
        {
            _pendingAction = action;
            return ConfirmCopyAsync();
        }
        ShowAuthorization(action);
        return Task.CompletedTask;
    }

    private async Task ConfirmCopyAsync(bool useTouchId = false)
    {
        if (_busy || _authorize is not { } authorize) return;
        var action = _pendingAction;
        var loadIndex = action is null;
        var unlocking = !_unlocked;
        if (unlocking && !useTouchId && string.IsNullOrEmpty(ShortKeyBox.Text))
        {
            ShowStatus("请输入短密钥。", error: true);
            ShortKeyBox.Focus();
            return;
        }
        if (!loadIndex && action?.ReadSecret is null) return;

        var biometric = useTouchId ? TouchIdAuthorize : null;
        if (useTouchId && (!unlocking || biometric is null || !AuthorizationPanel.IsVisible)) return;
        using var request = biometric is null ? null : new CancellationTokenSource();
        _touchIdRequest = request;
        TouchIdRetry.IsEnabled = false;
        var shortKey = ShortKeyBox.Text ?? "";
        ShortKeyBox.Text = "";
        _busy = true;
        AuthorizationError.IsVisible = false;
        ShortKeyBox.IsReadOnly = true;
        ConfirmCopyButton.IsEnabled = false;
        try
        {
            object? Read(VaultSession session) => loadIndex
                ? QuickSearchIndex.Capture(session.Entries, includeNotes: true)
                : action!.ReadSecret!(session);
            var result = biometric is null ? await authorize(shortKey, Read) : await biometric(Read, request!.Token);
            _unlocked = true;
            UnlockSearchButton.IsVisible = false;
            if (!IsVisible || (unlocking && !AuthorizationPanel.IsVisible) || _pendingAction != action) return;
            if (result is IReadOnlyList<QuickSearchIndex> index)
            {
                _index = SortIndex(index);
                ResetAuthorization();
                ScheduleSearch();
                SearchBox.Focus();
            }
            else
            {
                await CopyAsync(result as string, action!);
            }
        }
        catch (Exception ex) when (useTouchId)
        {
            if (IsVisible && AuthorizationPanel.IsVisible && request?.IsCancellationRequested == false)
            {
                ShowStatus(ex is TouchIdException error ? error.Message : "Touch ID 未完成，请使用短密钥。", error: true);
                ShortKeyBox.Focus();
            }
        }
        catch (UnlockFailedException)
        {
            if (IsVisible && _pendingAction == action)
            {
                ShowStatus("请输入正确的短密钥。", error: true);
                ShortKeyBox.Focus();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (IsVisible && _pendingAction == action)
                ShowStatus(ex is InvalidOperationException ? ex.Message : "暂时无法读取保险库。", error: true);
        }
        finally
        {
            _busy = false;
            _touchIdRequest = null;
            TouchIdRetry.IsEnabled = true;
            ShortKeyBox.IsReadOnly = false;
            ConfirmCopyButton.IsEnabled = true;
        }
    }

    private async Task CopyAsync(string? value, CopyAction action)
    {
        if (string.IsNullOrEmpty(value))
        {
            ShowStatus("当前内容无法复制，请重试。", error: true);
            return;
        }
        _busy = true;
        try
        {
            var row = ResultsList.SelectedItem as QuickSearchResult;
            if (await ClipboardService.CopyAsync(this, value, action.ReadSecret is not null))
            {
                if (!IsVisible) return;
                if (row is not null && _unlocked) _recent?.Record(row.Entry.Id, row.Account?.Id);
                ResetAuthorization();
                switch (DesktopPreferences.Current.AfterQuickCopy)
                {
                    case 2: Close(); return;
                    case 1:
                        _showRecent = false;
                        SearchBox.Text = "";
                        ScheduleSearch();
                        break;
                }
                SearchBox.Focus();
                CopiedLabel.Text = action.ShortLabel.Length <= 6 ? action.ShortLabel + "已复制" : "复制成功";
                _ = ShowCopyToastAsync();
            }
            else ShowStatus("复制失败，请重试。", error: true);
        }
        finally
        {
            _busy = false;
        }
    }

    private void HideCopyToast()
    {
        _toastVersion++;
        CopyToast.IsVisible = false;
    }

    private async Task ShowCopyToastAsync()
    {
        var version = ++_toastVersion;
        CopyToast.IsVisible = true;
        await Motion.EnterAsync(CopyToast, -6);
        if (version != _toastVersion) return;
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (version != _toastVersion) return;
        await Motion.ExitAsync(CopyToast);
        if (version == _toastVersion) CopyToast.IsVisible = false;
    }

}

internal sealed record CopyAction(string Label, string? PublicValue, Func<VaultSession, string?>? ReadSecret = null)
{
    public string ShortLabel => Label.StartsWith("复制", StringComparison.Ordinal) ? Label[2..] : Label;
}

internal sealed class QuickSearchResult(QuickSearchIndex index, VaultAccount? account, List<CopyAction> actions)
{
    public Avalonia.Media.IImage? Logo => EntryIcons.Logo(Entry);
    public bool HasLogo => Logo is not null;
    public string Query { get; init; } = "";
    public string Badge => EntryIcons.Badge(Entry);
    public IReadOnlyList<CopyAction> Actions => actions;
    public IReadOnlyList<CopyAction> InlineActions { get; } = actions.TakeWhile(action => action.ShortLabel.Length <= 5).Take(3).ToArray();
    public IEnumerable<CopyAction> MoreActions => actions.Skip(InlineActions.Count);
    public bool HasMoreActions => InlineActions.Count < actions.Count;
    public VaultEntry Entry => index.Entry;
    public VaultAccount? Account { get; } = account;
    public string Kind => VaultItemKinds.DisplayName(Entry.Kind);
    public string Name => string.IsNullOrWhiteSpace(Entry.Name) ? Kind : Entry.Name;
    public string Details => string.Join(" · ", new[]
    {
        Account?.Username, Entry.Url, Entry.Field(FieldKeys.Host), Entry.Space, string.Join("、", Entry.Tags)
    }.Where(value => !string.IsNullOrWhiteSpace(value)));
}
