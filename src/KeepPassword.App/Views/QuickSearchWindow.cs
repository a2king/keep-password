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
    private const string KeyboardHint = "↑ ↓ 选择账号 · Tab 切换按钮 · Esc 关闭";
    private const double ResultRowHeight = 52;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private IReadOnlyList<QuickSearchIndex>? _index;
    private Func<string, Func<VaultSession, object?>, Task<object?>>? _authorize;
    private Action<IReadOnlyList<QuickSearchIndex>>? _rememberIndex;
    private CopyAction? _pendingAction;
    private bool _busy;
    private int _toastVersion;
    private int _searchVersion;
    private bool _searchPending;
    private string? _displayedQuery;

    public QuickSearchWindow() => InitializeComponent();

    public QuickSearchWindow(VaultSession session) : this(QuickSearchIndex.Capture(session.Entries, includeNotes: true),
        (key, read) => Task.FromResult(session.VerifyShortKey(key) ? read(session) : throw new UnlockFailedException("短密钥不正确。")))
    { }

    internal QuickSearchWindow(IReadOnlyList<QuickSearchIndex>? index, Func<string, Func<VaultSession, object?>, Task<object?>> authorize,
        Action<IReadOnlyList<QuickSearchIndex>>? rememberIndex = null) : this()
    {
        if (index is not null) _index = SortIndex(index);
        _authorize = authorize;
        _rememberIndex = rememberIndex;
        Motion.AttachWindow(this);
        SearchBox.TextChanged += (_, _) => ScheduleSearch();
        _searchTimer.Tick += async (_, _) => await RefreshResultsAsync();
        ResultsList.SelectionChanged += (_, _) =>
        {
            if (AuthorizationPanel.IsVisible && _pendingAction is not null) CancelAuthorization();
        };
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
                ResultsList.MaxHeight = Math.Min(336, Math.Max(90, bounds.Height / screen.Scaling * 0.68 - 125));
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
            _rememberIndex = null;
        };
        ScheduleSearch();
    }

    private static QuickSearchIndex[] SortIndex(IReadOnlyList<QuickSearchIndex> index) =>
        index.OrderByDescending(row => row.Entry.Favorite)
            .ThenBy(row => row.Entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private void ScheduleSearch()
    {
        _searchVersion++;
        _searchTimer.Stop();
        SearchResults.IsVisible = !string.IsNullOrWhiteSpace(SearchBox.Text);
        UnlockSearchButton.IsVisible = SearchResults.IsVisible && _index is null;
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
        var results = await Task.Run(() =>
        {
            var matches = EntrySearch.CreateMatcher(query);
            return index.Where(row => matches(row.Entry)).SelectMany(row => row.Entry.Accounts.Count == 0
                ? [BuildResult(row, null)]
                : row.Entry.Accounts.Select(account => BuildResult(row, account))).Take(100).ToArray();
        });
        if (version != _searchVersion || !IsVisible || query != SearchBox.Text) return;
        _searchPending = false;
        _displayedQuery = query;
        // A finite viewport lets Avalonia virtualize the items even though the window sizes to content.
        ResultsList.Height = Math.Min(ResultsList.MaxHeight, results.Length * ResultRowHeight);
        ResultsList.ItemsSource = results;
        ResultsList.IsVisible = ResultsList.ItemCount > 0;
        ResultsList.SelectedIndex = ResultsList.IsVisible ? 0 : -1;
        ShowStatus(ResultsList.IsVisible ? KeyboardHint : "没有匹配的条目");
    }

    private static QuickSearchResult BuildResult(QuickSearchIndex index, VaultAccount? account)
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
            AddSecret("复制 " + key, (current, _) => current.Field(key));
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

        return new QuickSearchResult(index, account, options);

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
        var menu = new MenuFlyout();
        foreach (var action in row.MoreActions)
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
        if (!_busy && _index is null) ShowAuthorization(null);
    }

    private void ResetAuthorization()
    {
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
        AuthorizationContext.Text = ResultsList.SelectedItem is QuickSearchResult row
            ? string.Join(" · ", new[] { row.Name, row.Account?.Username }.Where(value => !string.IsNullOrWhiteSpace(value)))
            : "验证后即可搜索保险库中的条目。";
        ConfirmCopyButton.Content = action is null ? "开始搜索" : "确认复制";
        AuthorizationTitle.Text = action?.Label ?? "验证短密钥";
        SearchContent.IsEnabled = false;
        AuthorizationPanel.IsVisible = true;
        ShortKeyBox.Focus();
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
        else if (!_searchPending && SearchBox.IsFocused && (e.Key is Key.Up or Key.Down) && ResultsList.ItemCount > 0)
        {
            e.Handled = true;
            ResultsList.SelectedIndex = Math.Clamp(ResultsList.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, ResultsList.ItemCount - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedIndex);
        }
        else if (e.Key == Key.Enter && ShortKeyBox.IsFocused && (_pendingAction is not null || _index is null))
        {
            e.Handled = true;
            _ = ConfirmCopyAsync();
        }
        else if (e.Key == Key.Enter && SearchBox.IsFocused && UnlockSearchButton.IsVisible)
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
        if (action.ReadSecret is null) return CopyAsync(action.PublicValue, sensitive: false);

        ShowAuthorization(action);
        return Task.CompletedTask;
    }

    private async Task ConfirmCopyAsync()
    {
        if (_busy || _authorize is not { } authorize) return;
        var action = _pendingAction;
        var loadIndex = _index is null;
        if (string.IsNullOrEmpty(ShortKeyBox.Text))
        {
            ShowStatus("请输入短密钥。", error: true);
            ShortKeyBox.Focus();
            return;
        }
        if (!loadIndex && action?.ReadSecret is null) return;

        var shortKey = ShortKeyBox.Text;
        ShortKeyBox.Text = "";
        _busy = true;
        AuthorizationError.IsVisible = false;
        ShortKeyBox.IsReadOnly = true;
        ConfirmCopyButton.IsEnabled = false;
        try
        {
            var result = await authorize(shortKey, session => loadIndex
                ? QuickSearchIndex.Capture(session.Entries)
                : action!.ReadSecret!(session));
            if (!IsVisible || !AuthorizationPanel.IsVisible || _pendingAction != action) return;
            if (result is IReadOnlyList<QuickSearchIndex> index)
            {
                _index = SortIndex(index);
                _rememberIndex?.Invoke(index);
                ResetAuthorization();
                ScheduleSearch();
                SearchBox.Focus();
            }
            else
            {
                await CopyAsync(result as string, sensitive: true);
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
            ShortKeyBox.IsReadOnly = false;
            ConfirmCopyButton.IsEnabled = true;
        }
    }

    private async Task CopyAsync(string? value, bool sensitive)
    {
        if (string.IsNullOrEmpty(value))
        {
            ShowStatus("当前内容无法复制，请重试。", error: true);
            return;
        }
        _busy = true;
        try
        {
            if (await ClipboardService.CopyAsync(this, value, sensitive))
            {
                if (!IsVisible) return;
                ResetAuthorization();
                SearchBox.Focus();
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
