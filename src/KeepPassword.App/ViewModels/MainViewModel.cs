using System.Collections.ObjectModel;
using Avalonia.Media;
using KeepPassword.App.Services;
using KeepPassword.App.Views;
using KeepPassword.Core.Security;
using KeepPassword.Core.Totp;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.ViewModels;

public sealed class FilterItemView : ViewModelBase
{
    private bool _isSelected;
    private int _count;

    public required string Key { get; init; }

    public required string Name { get; init; }

    public bool IsFavorite => Key == MainViewModel.FavoriteKey;

    public int Count
    {
        get => _count;
        set => Set(ref _count, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}

public sealed class LabelChipView : ViewModelBase
{
    private bool _isSelected;

    public required string Name { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}

public sealed class EntryItemView : ViewModelBase
{
    private string _query = "";
    public string Query { get => _query; set => Set(ref _query, value); }
    public bool Compact { get; init; } = DesktopPreferences.Current.CompactList;
    public bool CanCopyPassword { get; init; }
    private bool _isSelected;
    private bool _showSpace;

    public required Guid Id { get; init; }

    public required string Address { get; init; }

    public required string Username { get; init; }

    public string KindBadge { get; init; } = "";

    public bool Favorite { get; init; }

    public string Space { get; init; } = "";

    /// <summary>只在“全部空间”下显示：选中具体空间时每张卡都相同，没有信息量。</summary>
    public bool ShowSpace
    {
        get => _showSpace;
        set => Set(ref _showSpace, value);
    }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IImage? Logo { get; init; }

    public bool HasLogo => Logo is not null;

    public string Initial
    {
        get
        {
            var text = Address.Trim();
            return text.Length == 0 ? "?" : text[..1].ToUpperInvariant();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}

public sealed class EntryRowView
{
    public required IReadOnlyList<EntryItemView> Items { get; init; }

    public required int Columns { get; init; }
}

public sealed class MainViewModel : ViewModelBase
{
    public const string AllKey = "\u0001all";
    public const string NoneKey = "\u0001none";
    public const string FavoriteKey = "\u0001fav";

    private readonly VaultSession _session;
    private readonly List<string> _pendingSpaces = [];
    private readonly List<string> _pendingTags = [];
    private List<VaultEntry> _all = [];
    private IReadOnlyList<string> _spaces = [];
    private IReadOnlyList<string> _tags = [];
    private List<(VaultEntry Entry, EntryItemView View)> _views = [];
    private List<Guid> _lastImport = [];
    private string _spaceFilter = AllKey;
    private string _tagFilter = AllKey;
    private string _kindFilter = AllKey;
    private string _editSpace = "";
    private List<string> _editTags = [];
    private string _search = "";
    private VaultEntry _draft = new();
    private string _name = "";
    private string _note = "";
    private string _status = "";
    private string _snapshot = "";
    private bool _hasDetail;
    private bool _isNew;
    private bool _isApplyingDetail;
    private int _columns = 3;
    private SshKeyInspection _sshInspection = new(null, null);

    public MainViewModel(VaultSession session, bool platformAutofillSupported)
        : this(session, platformAutofillSupported, initializeGrid: true) { }

    private MainViewModel(VaultSession session, bool platformAutofillSupported, bool initializeGrid)
    {
        _session = session;
        CustomFields.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCustomFields));
            NotifyDetailEdited();
        };
        Nodes.CollectionChanged += (_, _) => NotifyDetailEdited();
        Accounts.CollectionChanged += (_, _) => OnAccountsChanged();
        PlatformAutofillSupported = platformAutofillSupported;
        if (initializeGrid) Refresh();
    }

    internal MainViewModel CreateEmptyDetailPreview()
    {
        var preview = new MainViewModel(_session, PlatformAutofillSupported, initializeGrid: false);
        preview.Apply(new VaultEntry { Kind = VaultItemKind.Login });
        return preview;
    }

    public string Account => _session.Account;
    internal RecentUsage Recent => RecentUsage.For(_session);
    public static string[] SortLabels { get; } = ["地址 ↑", "名称 ↑", "最近修改", "最近使用", "收藏优先", "地址 ↓", "名称 ↓", "最早修改"];
    private int _sort = Math.Clamp(DesktopPreferences.Current.EntrySort, 0, SortLabels.Length - 1);
    public string SortLabel => SortLabels[_sort] + "  ▾";

    internal void SortBy(int mode)
    {
        _sort = Math.Clamp(mode, 0, SortLabels.Length - 1);
        OnPropertyChanged(nameof(SortLabel));
        ApplyFilters();
    }

    internal void RefreshRecentOrder()
    {
        if (_sort == 3) ApplyFilters();
    }

    public bool PlatformAutofillSupported { get; }

    public string AutofillHint
    {
        get
        {
            const string browser = "网页自动填充请使用浏览器扩展。";
            if (!PlatformAutofillSupported) return browser;

            var gesture = Services.ShortcutPreferences.Describe(Services.ShortcutPreferences.Get(Services.ShortcutAction.Autofill));
            if (gesture == "未设置") gesture = null;
            if (OperatingSystem.IsMacOS())
            {
                var shortcut = gesture is null ? "" : $"也可按 {gesture}。";
                return $"允许辅助功能权限后，点击密码框即可选择账号。{shortcut}核对目标后确认填入。{browser}";
            }

            return gesture is null
                ? $"程序自动填充快捷键未设置。{browser}"
                : $"点击其他程序的密码框后按 {gesture}，选择账号并确认填入。{browser}";
        }
    }

    internal void RefreshAutofillHint() => OnPropertyChanged(nameof(AutofillHint));

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                OnPropertyChanged(nameof(HasSearch));
                ApplyFilters();
            }
        }
    }

    public bool HasSearch => !string.IsNullOrEmpty(_search);

    public IReadOnlyList<FilterItemView> SpaceFilters { get; private set; } = [];

    public IReadOnlyList<FilterItemView> TagFilters { get; private set; } = [];

    public IReadOnlyList<FilterItemView> KindFilters { get; private set; } = [];

    private FilterItemView? _selectedSpaceFilter;

    public FilterItemView? SelectedSpaceFilter
    {
        get => _selectedSpaceFilter;
        set
        {
            // ComboBox 在 ItemsSource 替换时会短暂写入 null，忽略以免下拉显示空白。
            if (value is null)
            {
                return;
            }

            if (!ReferenceEquals(_selectedSpaceFilter, value))
            {
                _selectedSpaceFilter = value;
                OnPropertyChanged(nameof(SelectedSpaceFilter));
                SelectSpace(value.Key);
            }
        }
    }

    public IReadOnlyList<EntryItemView> Entries { get; private set; } = [];

    public IReadOnlyList<EntryRowView> EntryRows { get; private set; } = [];

    public IReadOnlyList<LabelChipView> SpaceChoices { get; private set; } = [];

    public IReadOnlyList<LabelChipView> TagChoices { get; private set; } = [];

    public string EntryCountText => $"{Entries.Count} 个条目";

    public bool HasDetail
    {
        get => _hasDetail;
        private set => Set(ref _hasDetail, value);
    }

    /// <summary>当前草稿的稳定标识，供详情展示层识别加载与保存后的对象替换。</summary>
    public Guid DetailId => HasDetail ? _draft.Id : Guid.Empty;

    internal bool IsApplyingDetail => _isApplyingDetail;

    public bool ShowEmpty => Entries.Count == 0;

    public string EmptyText => _all.Count == 0
        ? "还没有条目。点「+ 新建」选择类型。CSV 可在设置中导入。"
        : "当前筛选条件下没有匹配的条目。";

    public bool CanUndoImport => _lastImport.Count > 0;

    public string UndoImportText => $"撤销导入（{_lastImport.Count} 条）";

    public bool IsNewItem
    {
        get => _isNew;
        private set => Set(ref _isNew, value);
    }

    public VaultItemKind Kind => _draft.Kind;

    public string KindName => VaultItemKinds.DisplayName(_draft.Kind);

    internal string LogoValue => _draft.Field(LogoCatalog.Key);
    internal IImage? AutomaticLogo => EntryIcons.AutomaticLogo(_draft);

    internal void SetLogo(string value)
    {
        if (!HasDetail || LogoValue == value) return;
        _draft.SetField(LogoCatalog.Key, value);
        OnPropertyChanged(nameof(DetailLogo));
        NotifyDetailEdited();
    }

    internal IImage? DetailLogo => EntryIcons.Logo(_draft);
    public string KindBadge => EntryIcons.Badge(_draft);

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value ?? ""))
            {
                NotifyDetailEdited();
            }
        }
    }

    public string Note
    {
        get => _note;
        set
        {
            if (Set(ref _note, value ?? ""))
            {
                NotifyDetailEdited();
            }
        }
    }

    public bool Favorite => _draft.Favorite;

    public string FavoriteText => _draft.Favorite ? "取消收藏" : "收藏";

    public IReadOnlyList<FieldEditorView> PresetFields { get; private set; } = [];

    public ObservableCollection<CustomFieldEditorView> CustomFields { get; } = [];

    public ObservableCollection<NodeEditorView> Nodes { get; } = [];

    public ObservableCollection<AccountEditorView> Accounts { get; } = [];

    public bool ShowAccounts => VaultItemKinds.HasAccounts(_draft.Kind);

    public string AccountsTitle => $"账号（{Accounts.Count}）";

    public bool CanAddAccount => Accounts.Count < VaultItemRules.MaxAccounts;

    public bool HasCustomFields => CustomFields.Count > 0;

    public IReadOnlyList<ServerProtocol> Protocols => ItemTemplates.Protocols;

    public bool ShowProtocol => _draft.Kind == VaultItemKind.Server;

    public ServerProtocol? SelectedProtocol
    {
        get => ShowProtocol ? ItemTemplates.Protocol(_draft.Field(FieldKeys.Protocol)) : null;
        set
        {
            if (value is null || !ShowProtocol)
            {
                return;
            }

            var previous = ItemTemplates.Protocol(_draft.Field(FieldKeys.Protocol));
            if (previous.Code == value.Code)
            {
                return;
            }

            var port = _draft.Field(FieldKeys.Port).Trim();
            if (port.Length == 0 || port == previous.DefaultPort)
            {
                _draft.SetField(FieldKeys.Port, value.DefaultPort);
            }

            _draft.SetField(FieldKeys.Protocol, value.Code);
            RebuildPresetFields();
        }
    }

    public IReadOnlyList<DatabaseDriver> Drivers => ItemTemplates.Drivers;

    public bool ShowDriver => _draft.Kind == VaultItemKind.Database;

    public DatabaseDriver? SelectedDriver
    {
        get => ShowDriver ? ItemTemplates.Driver(_draft.Field(FieldKeys.Driver)) : null;
        set
        {
            if (value is null || !ShowDriver)
            {
                return;
            }

            var previous = ItemTemplates.Driver(_draft.Field(FieldKeys.Driver));
            if (previous.Code == value.Code)
            {
                return;
            }

            var port = _draft.Field(FieldKeys.Port).Trim();
            if (port.Length == 0 || port == previous.DefaultPort)
            {
                _draft.SetField(FieldKeys.Port, value.DefaultPort);
            }

            _draft.SetField(FieldKeys.Driver, value.Code);
            RebuildPresetFields();
        }
    }

    public IReadOnlyList<KeyOptionView> SshKeyOptions { get; private set; } = [];

    public bool ShowSshInfo => _draft.Kind == VaultItemKind.SshKey;

    public string SshKeyType => _sshInspection.Details?.KeyType ?? "未识别";

    public string SshFingerprint => _sshInspection.Details?.Fingerprint ?? "—";

    public string SshWarning => _sshInspection.Warning ?? "";

    public bool HasSshWarning => _sshInspection.Warning is not null;

    public string SshReferences
    {
        get
        {
            if (!ShowSshInfo || IsNewItem)
            {
                return "";
            }

            var names = _session.ReferencingNames(_draft.Id);
            return names.Count == 0 ? "尚未被任何条目引用。" : $"被 {names.Count} 个条目引用：{string.Join("、", names)}";
        }
    }

    public bool ShowNodes => _draft.Kind == VaultItemKind.Cluster;

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public bool IsDirty => HasDetail && Snapshot() != _snapshot;

    /// <summary>只校验当前编辑快照，不写入保险库或改变会话。</summary>
    public string? GetDetailValidationMessage()
    {
        if (!HasDetail)
        {
            return "请先选择或新建一条记录。";
        }

        return string.IsNullOrWhiteSpace(Name) ? "请填写名称。" : VaultItemRules.Validate(BuildEntry());
    }

    public void Load(Guid id)
    {
        var entry = _session.Entries.FirstOrDefault(item => item.Id == id);
        if (entry is null)
        {
            return;
        }

        IsNewItem = false;
        Apply(entry);
        MarkSelected(id);
        Status = "";
    }

    public void NewItem(VaultItemKind kind)
    {
        var entry = NewEntryForCurrentFilter();
        entry.Kind = kind;
        ItemTemplates.ApplyDefaults(entry);
        if (kind == VaultItemKind.Cluster)
        {
            entry.Nodes.Add(new ClusterNode());
        }

        if (VaultItemKinds.HasAccounts(kind))
        {
            entry.Accounts.Add(new VaultAccount());
        }

        IsNewItem = true;
        Apply(entry);
        ClearSelection();
        Status = kind switch
        {
            VaultItemKind.Login => "新的登录条目。需要密码时点「生成」，默认是 16 位字母和数字。",
            VaultItemKind.SshKey => "粘贴私钥和公钥内容，保存后只写入加密保险库。",
            VaultItemKind.Cluster => "集群内所有节点共用下方的账号和密码 / 密钥。",
            _ when VaultItemKinds.IsPersonal(kind) => "使用简短名称方便查找，私密信息请填入下方遮罩字段。",
            _ => $"新的{VaultItemKinds.DisplayName(kind)}条目。一个实例可以添加多个账号，条目类型保存后不能修改。"
        };
    }

    public void NewTotp()
    {
        NewItem(VaultItemKind.Login);
        Status = QrScreenScanner.IsSupported
            ? "独立验证码只需填写名称和验证码密钥；点密钥旁的扫码图标可识别屏幕上的二维码。"
            : "独立验证码只需填写名称和账号中的验证码密钥。";
    }

    public AccountEditorView? AddAccount()
    {
        if (!ShowAccounts || !CanAddAccount)
        {
            return null;
        }

        var account = CreateAccountView(new VaultAccount(), canGenerate: true, animateOnShow: true);
        Accounts.Add(account);
        return account;
    }

    public void RemoveAccount(AccountEditorView account)
    {
        if (Accounts.Count <= 1)
        {
            account.Clear();
            return;
        }

        Accounts.Remove(account);
    }

    internal void MoveAccount(AccountEditorView account, int offset)
    {
        var index = Accounts.IndexOf(account);
        var next = index + offset;
        if (index >= 0 && next >= 0 && next < Accounts.Count)
        {
            Accounts.Move(index, next);
        }
    }

    private AccountEditorView CreateAccountView(VaultAccount account, bool canGenerate, bool animateOnShow = false)
    {
        var view = new AccountEditorView(account, canGenerate, NotifyDetailEdited) { AnimateOnShow = animateOnShow };
        view.SetKeyOptions(SshKeyOptions);
        view.Configure(ItemTemplates.AccountLabelsOf(_draft), ItemTemplates.SupportsKeyAuth(_draft), _draft.Kind == VaultItemKind.Login);
        return view;
    }

    private void OnAccountsChanged()
    {
        OnPropertyChanged(nameof(AccountsTitle));
        OnPropertyChanged(nameof(CanAddAccount));
        NotifyDetailEdited();
    }

    public static string GeneratePassword() => PasswordGenerator.Generate(PasswordGeneratorOptions.DefaultLogin);

    public string? ToggleFavorite()
    {
        if (!HasDetail)
        {
            return null;
        }

        _draft.Favorite = !_draft.Favorite;
        OnPropertyChanged(nameof(Favorite));
        OnPropertyChanged(nameof(FavoriteText));
        if (IsNewItem)
        {
            return null;
        }

        var stored = _session.Entries.FirstOrDefault(entry => entry.Id == _draft.Id);
        if (stored is null)
        {
            return null;
        }

        stored.Favorite = _draft.Favorite;
        try
        {
            _session.Upsert(stored);
            _session.Save();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }

        Refresh();
        MarkSelected(_draft.Id);
        return null;
    }

    public void RemoveCustomField(CustomFieldEditorView field)
    {
        CustomFields.Remove(field);
        OnPropertyChanged(nameof(HasCustomFields));
    }

    public void AddNode()
    {
        if (Nodes.Count < VaultItemRules.MaxNodes)
        {
            Nodes.Add(new NodeEditorView(new ClusterNode(), Nodes.Count + 1, NotifyDetailEdited) { AnimateOnShow = true });
        }
    }

    public void RemoveNode(NodeEditorView node)
    {
        Nodes.Remove(node);
        for (var i = 0; i < Nodes.Count; i++)
        {
            Nodes[i].Index = i + 1;
        }
    }

    public string? Save()
    {
        if (!HasDetail)
        {
            return "请先选择或新建一条记录。";
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            return "请填写名称。";
        }

        var entry = BuildEntry();
        try
        {
            _session.Upsert(entry);
            _session.Save();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ex.Message;
        }

        _pendingSpaces.Clear();
        _pendingTags.Clear();
        IsNewItem = false;
        Refresh();
        var saved = _session.Entries.First(item => item.Id == entry.Id);
        Apply(saved);
        MarkSelected(entry.Id);
        Status = "已保存。";
        return null;
    }

    public IReadOnlyList<string> ReferencingNames() =>
        HasDetail && !IsNewItem && _draft.Kind == VaultItemKind.SshKey ? _session.ReferencingNames(_draft.Id) : [];

    public bool Delete()
    {
        if (!HasDetail)
        {
            return false;
        }

        var existed = _session.Entries.Any(entry => entry.Id == _draft.Id);
        if (existed)
        {
            _session.Organize([_draft.Id], OrganizationAction.Trash);
        }

        _lastImport.Remove(_draft.Id);
        CloseDetail();
        Refresh();
        Status = "已移入回收站。";
        return true;
    }

    public int ApplyImport(IReadOnlyList<VaultEntry> entries)
    {
        var ids = new List<Guid>();
        foreach (var entry in entries)
        {
            _session.Upsert(entry);
            ids.Add(entry.Id);
        }

        if (ids.Count > 0)
        {
            _session.Save();
        }

        _lastImport = ids;
        OnImportChanged();
        Refresh();
        Status = ids.Count == 0 ? "没有可导入的行。" : $"已导入 {ids.Count} 条。可在本次会话内撤销。";
        return ids.Count;
    }

    public int UndoImport()
    {
        if (_lastImport.Count == 0)
        {
            return 0;
        }

        var removed = _lastImport.Count(id => _session.Remove(id));
        _session.Save();
        if (HasDetail && _lastImport.Contains(_draft.Id))
        {
            CloseDetail();
        }

        _lastImport = [];
        OnImportChanged();
        Refresh();
        Status = $"已撤销导入，移除 {removed} 条。";
        return removed;
    }

    public IReadOnlyList<AuditFinding> Audit() => VaultAudit.Analyze(_session.Entries);

    public async Task<IReadOnlyList<BreachFinding>> CheckBreachesAsync(CancellationToken cancellationToken = default)
    {
        using var client = new HibpRangeClient();
        return await BreachChecker.CheckAsync(_session.Entries, client, cancellationToken);
    }

    public void Reload()
    {
        CloseDetail();
        _lastImport = [];
        OnImportChanged();
        Refresh();
        Status = "保险库已更新。";
    }

    public void RefreshTotp()
    {
        foreach (var account in Accounts)
        {
            account.RefreshTotp();
        }
    }

    public void SelectSpace(string key)
    {
        if (_spaceFilter == key)
        {
            return;
        }

        _spaceFilter = key;
        ApplyFilters();
    }

    public void SelectTag(string key)
    {
        if (_tagFilter == key)
        {
            return;
        }

        _tagFilter = key;
        ApplyFilters();
    }

    public void SelectKind(string key)
    {
        if (_kindFilter == key)
        {
            return;
        }

        _kindFilter = key;
        ApplyFilters();
    }

    public void SetColumns(int columns)
    {
        columns = Math.Clamp(columns, 1, 8);
        if (columns == _columns)
        {
            return;
        }

        _columns = columns;
        BuildRows();
    }

    public void CloseDetail()
    {
        HasDetail = false;
        IsNewItem = false;
        _snapshot = "";
        ClearFields();
        ClearSelection();
    }

    public void ChooseSpace(string name)
    {
        _editSpace = LabelName.Comparer.Equals(_editSpace, name) ? "" : name;
        BuildChoices();
    }

    public void ToggleTag(string name)
    {
        var index = _editTags.FindIndex(tag => LabelName.Comparer.Equals(tag, name));
        if (index >= 0)
        {
            _editTags.RemoveAt(index);
        }
        else
        {
            _editTags.Add(name);
        }

        BuildChoices();
    }

    public string? AddSpaceChoice(string text)
    {
        var name = LabelName.Normalize(text);
        if (name.Length == 0)
        {
            return "请填写空间分类名称。";
        }

        _editSpace = Known(_session.Spaces, _pendingSpaces, name);
        BuildChoices();
        return null;
    }

    public string? AddTagChoice(string text)
    {
        var name = LabelName.Normalize(text);
        if (name.Length == 0)
        {
            return "请填写账号标签名称。";
        }

        name = Known(_session.Tags, _pendingTags, name);
        if (!_editTags.Contains(name, LabelName.Comparer))
        {
            _editTags.Add(name);
        }

        BuildChoices();
        return null;
    }

    public void Refresh()
    {
        _all = _session.Entries.ToList();
        _spaces = _session.Spaces;
        _tags = _session.Tags;
        _views = _all
            .Select(entry => (Entry: entry, View: CreateView(entry)))
            .OrderBy(pair => pair.View.Address, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(pair => pair.View.Username, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        SshKeyOptions = _all
            .Where(entry => entry.Kind == VaultItemKind.SshKey)
            .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(entry => new KeyOptionView
            {
                Id = entry.Id,
                Name = string.IsNullOrWhiteSpace(entry.Name) ? "未命名密钥" : entry.Name,
                Detail = string.Join(" · ", new[] { entry.Field(FieldKeys.KeyType), entry.Field(FieldKeys.Fingerprint) }.Where(text => text.Length > 0))
            })
            .ToList();
        foreach (var account in Accounts)
        {
            account.SetKeyOptions(SshKeyOptions);
        }

        OnPropertyChanged(nameof(SshKeyOptions));
        ApplyFilters();
    }

    private static EntryItemView CreateView(VaultEntry entry)
    {
        var login = entry.Kind == VaultItemKind.Login;
        var title = login ? AddressOf(entry) : (string.IsNullOrWhiteSpace(entry.Name) ? VaultItemKinds.DisplayName(entry.Kind) : entry.Name.Trim());
        var accounts = AccountSummary(entry);
        string subtitle;
        if (login)
        {
            subtitle = accounts.Length == 0 ? "未填写账号" : accounts;
        }
        else
        {
            var parts = new[] { CaptionOf(entry), accounts }.Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
            subtitle = parts.Count == 0 ? VaultItemKinds.DisplayName(entry.Kind) : string.Join(" · ", parts);
        }

        return new EntryItemView
        {
            Id = entry.Id,
            Address = title,
            CanCopyPassword = entry.Accounts.FirstOrDefault()?.Password.Length > 0,
            Username = subtitle,
            KindBadge = EntryIcons.Badge(entry),
            Favorite = entry.Favorite,
            Space = entry.Space.Trim(),
            Tags = entry.Tags.ToList(),
            Logo = EntryIcons.Logo(entry)
        };
    }

    private static string AccountSummary(VaultEntry entry)
    {
        var first = entry.Accounts.Select(account => account.Username.Trim()).FirstOrDefault(name => name.Length > 0) ?? "";
        if (entry.Accounts.Count <= 1)
        {
            return first;
        }

        return first.Length == 0 ? $"{entry.Accounts.Count} 个账号" : $"{first} 等 {entry.Accounts.Count} 个账号";
    }

    private static string CaptionOf(VaultEntry entry) => entry.Kind switch
    {
        VaultItemKind.Server => ItemTemplates.Protocol(entry.Field(FieldKeys.Protocol)).Name,
        VaultItemKind.Database => ItemTemplates.Driver(entry.Field(FieldKeys.Driver)).Name,
        _ => ItemTemplates.Summary(entry)
    };

    private void ApplyFilters()
    {
        _spaceFilter = Resolve(_spaceFilter, _spaces);
        var spaceCounts = new Dictionary<string, int>(LabelName.Comparer);
        var unassigned = 0;
        foreach (var entry in _all)
        {
            if (entry.Space.Length == 0)
            {
                unassigned++;
            }
            else
            {
                spaceCounts[entry.Space] = spaceCounts.GetValueOrDefault(entry.Space) + 1;
            }
        }

        var spaceRows = new List<(string Key, string Name, int Count)> { (AllKey, "全部空间", _all.Count) };
        spaceRows.AddRange(_spaces.Select(space => (space, space, spaceCounts.GetValueOrDefault(space))));
        if (unassigned > 0 || _spaceFilter == NoneKey)
        {
            spaceRows.Add((NoneKey, "未分类", unassigned));
        }

        _tagFilter = Resolve(_tagFilter, _tags);
        var tagCounts = new Dictionary<string, int>(LabelName.Comparer);
        var kindCounts = new Dictionary<VaultItemKind, int>();
        var inSpaceKind = 0;
        var untagged = 0;
        var inSpaceTag = 0;
        var favorites = 0;
        foreach (var entry in _all)
        {
            if (!MatchesSpace(entry))
            {
                continue;
            }

            if (MatchesKind(entry))
            {
                inSpaceKind++;
                if (entry.Tags.Count == 0)
                {
                    untagged++;
                }

                foreach (var tag in entry.Tags)
                {
                    tagCounts[tag] = tagCounts.GetValueOrDefault(tag) + 1;
                }
            }

            if (MatchesTag(entry))
            {
                inSpaceTag++;
                kindCounts[entry.Kind] = kindCounts.GetValueOrDefault(entry.Kind) + 1;
                if (entry.Favorite)
                {
                    favorites++;
                }
            }
        }

        var tagRows = new List<(string Key, string Name, int Count)> { (AllKey, "全部标签", inSpaceKind) };
        tagRows.AddRange(_tags.Select(tag => (tag, tag, tagCounts.GetValueOrDefault(tag))));
        if (untagged > 0 || _tagFilter == NoneKey)
        {
            tagRows.Add((NoneKey, "无标签", untagged));
        }

        var kindRows = new List<(string Key, string Name, int Count)>
        {
            (AllKey, "全部类型", inSpaceTag),
            (FavoriteKey, "收藏", favorites)
        };
        kindRows.AddRange(VaultItemKinds.All.Select(kind => (VaultItemKinds.Code(kind), VaultItemKinds.DisplayName(kind), kindCounts.GetValueOrDefault(kind))));

        if (Sync(SpaceFilters, spaceRows, _spaceFilter) is { } spaces)
        {
            SpaceFilters = spaces;
            OnPropertyChanged(nameof(SpaceFilters));
        }

        var selectedSpace = SpaceFilters.FirstOrDefault(item => item.Key == _spaceFilter)
            ?? SpaceFilters.FirstOrDefault();
        if (!ReferenceEquals(_selectedSpaceFilter, selectedSpace))
        {
            _selectedSpaceFilter = selectedSpace;
            OnPropertyChanged(nameof(SelectedSpaceFilter));
        }
        else if (selectedSpace is not null)
        {
            selectedSpace.IsSelected = true;
            OnPropertyChanged(nameof(SelectedSpaceFilter));
        }

        if (Sync(TagFilters, tagRows, _tagFilter) is { } tags)
        {
            TagFilters = tags;
            OnPropertyChanged(nameof(TagFilters));
        }

        if (Sync(KindFilters, kindRows, _kindFilter) is { } kinds)
        {
            KindFilters = kinds;
            OnPropertyChanged(nameof(KindFilters));
        }

        var matchesSearch = EntrySearch.CreateMatcher(Search);
        var selected = HasDetail ? _draft.Id : Guid.Empty;
        var entries = new List<EntryItemView>();
        IEnumerable<(VaultEntry Entry, EntryItemView View)> sorted = _sort switch
        {
            1 => _views.OrderBy(x => x.Entry.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => _views.OrderByDescending(x => x.Entry.UpdatedAt),
            3 => _views.OrderBy(x => Recent.Rank(x.Entry.Id)),
            4 => _views.OrderByDescending(x => x.Entry.Favorite),
            5 => _views.OrderByDescending(x => x.View.Address, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(x => x.View.Username, StringComparer.CurrentCultureIgnoreCase),
            6 => _views.OrderByDescending(x => x.Entry.Name, StringComparer.CurrentCultureIgnoreCase),
            7 => _views.OrderBy(x => x.Entry.UpdatedAt),
            _ => _views
        };
        foreach (var (entry, view) in sorted)
        {
            if (!MatchesSpace(entry) || !MatchesTag(entry) || !MatchesKind(entry) || !matchesSearch(entry))
            {
                continue;
            }

            view.Query = Search;
            view.IsSelected = view.Id == selected;
            view.ShowSpace = _spaceFilter == AllKey && view.Space.Length > 0;
            entries.Add(view);
        }

        if (!entries.SequenceEqual(Entries))
        {
            Entries = entries;
            OnPropertyChanged(nameof(Entries));
            BuildRows();
            OnPropertyChanged(nameof(EntryCountText));
            OnPropertyChanged(nameof(ShowEmpty));
            OnPropertyChanged(nameof(EmptyText));
        }
    }

    private void BuildRows()
    {
        var rows = new List<EntryRowView>((Entries.Count + _columns - 1) / _columns);
        for (var i = 0; i < Entries.Count; i += _columns)
        {
            rows.Add(new EntryRowView
            {
                Items = Entries.Skip(i).Take(_columns).ToList(),
                Columns = _columns
            });
        }

        EntryRows = rows;
        OnPropertyChanged(nameof(EntryRows));
    }

    private static IReadOnlyList<FilterItemView>? Sync(
        IReadOnlyList<FilterItemView> current,
        List<(string Key, string Name, int Count)> rows,
        string selected)
    {
        if (current.Count == rows.Count && current.Select(item => item.Key).SequenceEqual(rows.Select(row => row.Key)))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                current[i].Count = rows[i].Count;
                current[i].IsSelected = rows[i].Key == selected;
            }

            return null;
        }

        return rows
            .Select(row => new FilterItemView { Key = row.Key, Name = row.Name, Count = row.Count, IsSelected = row.Key == selected })
            .ToList();
    }

    private static string Resolve(string filter, IReadOnlyList<string> names)
    {
        if (filter is AllKey or NoneKey)
        {
            return filter;
        }

        return names.FirstOrDefault(name => LabelName.Comparer.Equals(name, filter)) ?? AllKey;
    }

    private bool MatchesSpace(VaultEntry entry) => _spaceFilter switch
    {
        AllKey => true,
        NoneKey => entry.Space.Length == 0,
        _ => LabelName.Comparer.Equals(entry.Space, _spaceFilter)
    };

    private bool MatchesTag(VaultEntry entry) => _tagFilter switch
    {
        AllKey => true,
        NoneKey => entry.Tags.Count == 0,
        _ => entry.Tags.Contains(_tagFilter, LabelName.Comparer)
    };

    private bool MatchesKind(VaultEntry entry) => _kindFilter switch
    {
        AllKey => true,
        FavoriteKey => entry.Favorite,
        _ => VaultItemKinds.Code(entry.Kind) == _kindFilter
    };

    private static string AddressOf(VaultEntry entry)
    {
        var url = entry.Url.Trim();
        if (url.Length > 0)
        {
            var candidate = url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            {
                var host = uri.Host;
                return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
            }

            return url;
        }

        return string.IsNullOrWhiteSpace(entry.Name) ? "未填写地址" : entry.Name.Trim();
    }

    private VaultEntry NewEntryForCurrentFilter() => new()
    {
        Id = Guid.NewGuid(),
        Name = "",
        Space = _spaceFilter is AllKey or NoneKey ? "" : _spaceFilter,
        Tags = _tagFilter is AllKey or NoneKey ? new List<string>() : new List<string> { _tagFilter },
        Favorite = _kindFilter == FavoriteKey
    };

    private static string Known(IReadOnlyList<string> saved, List<string> pending, string name)
    {
        var existing = saved.Concat(pending).FirstOrDefault(item => LabelName.Comparer.Equals(item, name));
        if (existing is not null)
        {
            return existing;
        }

        pending.Add(name);
        return name;
    }

    private void BuildChoices()
    {
        var unlocked = _session.IsUnlocked;
        var spaces = (unlocked ? _session.Spaces : []).Concat(_pendingSpaces).Distinct(LabelName.Comparer).ToList();
        var tags = (unlocked ? _session.Tags : []).Concat(_pendingTags).Distinct(LabelName.Comparer).ToList();
        SpaceChoices = spaces
            .Select(space => new LabelChipView { Name = space, IsSelected = LabelName.Comparer.Equals(space, _editSpace) })
            .ToList();
        TagChoices = tags
            .Select(tag => new LabelChipView { Name = tag, IsSelected = _editTags.Contains(tag, LabelName.Comparer) })
            .ToList();
        OnPropertyChanged(nameof(SpaceChoices));
        OnPropertyChanged(nameof(TagChoices));
        NotifyDetailEdited();
    }

    private void Apply(VaultEntry entry)
    {
        // 保存会重建账号；展示层仅在本次批量替换完成后重新解析账号 ID。
        _isApplyingDetail = true;
        try
        {
            _draft = entry.Clone();
            Name = entry.Name;
            Note = entry.Note;
            _editSpace = entry.Space;
            _editTags = entry.Tags.ToList();
            _pendingSpaces.Clear();
            _pendingTags.Clear();
            CustomFields.Clear();
            foreach (var field in entry.CustomFields)
            {
                CustomFields.Add(new CustomFieldEditorView(field.Name, field.Value, field.Sensitive, OnFieldChanged));
            }

            Nodes.Clear();
            for (var i = 0; i < entry.Nodes.Count; i++)
            {
                Nodes.Add(new NodeEditorView(entry.Nodes[i], i + 1, NotifyDetailEdited));
            }

            Accounts.Clear();
            if (VaultItemKinds.HasAccounts(entry.Kind))
            {
                var accounts = entry.Accounts.Count == 0 ? [new VaultAccount()] : entry.Accounts;
                for (var i = 0; i < accounts.Count; i++)
                {
                    Accounts.Add(CreateAccountView(accounts[i], IsNewItem || accounts[i].Password.Length == 0));
                }
            }

            OnAccountsChanged();
            HasDetail = true;
            RebuildPresetFields();
            _snapshot = Snapshot();
            BuildChoices();
            OnPropertyChanged(nameof(ShowEmpty));
        }
        finally
        {
            _isApplyingDetail = false;
        }

        OnPropertyChanged(nameof(DetailId));
        NotifyDetailEdited();
    }

    private void RebuildPresetFields()
    {
        PresetFields = ItemTemplates.Fields(_draft)
            .Select(spec => new FieldEditorView(spec, FieldKeys.Read(_draft, spec.Key), false, OnFieldChanged))
            .ToList();
        var labels = ItemTemplates.AccountLabelsOf(_draft);
        var showAuth = ItemTemplates.SupportsKeyAuth(_draft);
        foreach (var account in Accounts)
        {
            account.SetKeyOptions(SshKeyOptions);
            account.Configure(labels, showAuth, _draft.Kind == VaultItemKind.Login);
        }

        UpdateSshInspection();
        OnPropertyChanged(nameof(PresetFields));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(KindName));
        OnPropertyChanged(nameof(KindBadge));
        OnPropertyChanged(nameof(Favorite));
        OnPropertyChanged(nameof(FavoriteText));
        OnPropertyChanged(nameof(ShowProtocol));
        OnPropertyChanged(nameof(SelectedProtocol));
        OnPropertyChanged(nameof(ShowDriver));
        OnPropertyChanged(nameof(SelectedDriver));
        OnPropertyChanged(nameof(ShowSshInfo));
        OnPropertyChanged(nameof(SshReferences));
        OnPropertyChanged(nameof(ShowNodes));
        OnPropertyChanged(nameof(ShowAccounts));
        OnPropertyChanged(nameof(HasCustomFields));
        NotifyDetailEdited();
    }

    private void OnFieldChanged(SecretFieldView field)
    {
        if (field is FieldEditorView preset)
        {
            FieldKeys.Write(_draft, preset.Key, preset.Value);
            if (preset.Key is FieldKeys.PrivateKey or FieldKeys.PublicKey)
            {
                UpdateSshInspection();
            }
        }

        NotifyDetailEdited();
    }

    private void UpdateSshInspection()
    {
        _sshInspection = _draft.Kind == VaultItemKind.SshKey
            ? SshKeyInfo.Inspect(_draft.Field(FieldKeys.PrivateKey), _draft.Field(FieldKeys.PublicKey))
            : new SshKeyInspection(null, null);
        OnPropertyChanged(nameof(SshKeyType));
        OnPropertyChanged(nameof(SshFingerprint));
        OnPropertyChanged(nameof(SshWarning));
        OnPropertyChanged(nameof(HasSshWarning));
    }

    internal VaultEntry BuildEntry()
    {
        var entry = _draft.Clone();
        entry.Name = Name.Trim();
        entry.Note = Note;
        entry.Space = _editSpace;
        entry.Tags = _editTags.ToList();
        entry.CustomFields = CustomFields.Select(field => field.ToModel()).ToList();
        entry.Nodes = Nodes.Select(node => node.ToModel()).ToList();
        entry.Accounts = ShowAccounts ? Accounts.Select(account => account.ToModel()).ToList() : [];
        return entry;
    }

    private void ClearFields()
    {
        _isApplyingDetail = true;
        try
        {
            _draft = new VaultEntry();
            Name = "";
            Note = "";
            Accounts.Clear();
            OnAccountsChanged();
            _editSpace = "";
            _editTags = [];
            _pendingSpaces.Clear();
            _pendingTags.Clear();
            CustomFields.Clear();
            Nodes.Clear();
            RebuildPresetFields();
            BuildChoices();
            OnPropertyChanged(nameof(ShowEmpty));
        }
        finally
        {
            _isApplyingDetail = false;
        }

        OnPropertyChanged(nameof(DetailId));
        NotifyDetailEdited();
    }

    private void NotifyDetailEdited()
    {
        if (!_isApplyingDetail)
        {
            OnPropertyChanged(nameof(IsDirty));
        }
    }

    private void OnImportChanged()
    {
        OnPropertyChanged(nameof(CanUndoImport));
        OnPropertyChanged(nameof(UndoImportText));
    }

    private void ClearSelection()
    {
        foreach (var entry in Entries)
        {
            entry.IsSelected = false;
        }
    }

    private void MarkSelected(Guid id)
    {
        foreach (var entry in Entries)
        {
            entry.IsSelected = entry.Id == id;
        }
    }

    private string Snapshot()
    {
        var entry = BuildEntry();
        return string.Join(
            '\u001f',
            entry.Name,
            entry.Url,
            entry.Note,
            string.Join('\u001e', entry.Accounts.Select(account => string.Join('\u001d', account.Id, account.Username, account.Password, account.Note, account.TotpSecret ?? "", account.Auth, account.SshKeyId?.ToString() ?? ""))),
            entry.Space,
            string.Join('\u001e', entry.Tags),
            string.Join('\u001e', entry.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value)),
            string.Join('\u001e', entry.CustomFields.Select(field => field.Name + "=" + field.Value)),
            entry.SshKeyId?.ToString() ?? "",
            string.Join('\u001e', entry.Nodes.Select(node => string.Join('\u001d', node.Name, node.Role, node.Host, node.Port, node.Service))));
    }
}
