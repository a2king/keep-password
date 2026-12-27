using KeepPassword.Core.Vault;

namespace KeepPassword.App.Services;

internal enum SharePreset { Basic, Credentials, Full, Custom }

internal sealed class EntryShare
{
    internal sealed record Option(string Label, string Value, bool Basic = false, bool Manual = false)
    {
        public bool Selected { get; set; }
    }

    internal List<Option> Service { get; } = [];
    internal List<Option> Accounts { get; } = [];
    internal List<Option> AccountFields { get; } = [];
    internal List<Option> Extras { get; } = [];
    private readonly List<List<string>> _values = [];

    public EntryShare(VaultEntry entry, Guid? current)
    {
        void Add(string label, string value, bool basic = true)
        {
            if (!string.IsNullOrWhiteSpace(value)) Service.Add(new(label, value, basic));
        }
        Add("名称", entry.Name);
        Add("网址", entry.Url);
        if (entry.Kind == VaultItemKind.Server) Add("协议", ItemTemplates.Protocol(entry.Field(FieldKeys.Protocol)).Name);
        if (entry.Kind == VaultItemKind.Database) Add("类型", ItemTemplates.Driver(entry.Field(FieldKeys.Driver)).Name);
        foreach (var spec in ItemTemplates.Fields(entry))
        {
            var value = entry.Field(spec.Key);
            if (spec.Key is FieldKeys.Host or FieldKeys.Port or FieldKeys.Database or FieldKeys.Product or FieldKeys.ClientId)
                Add(spec.Label, value, spec.Key != FieldKeys.ClientId);
            else if (spec.Key is "ssid" or "wifiPassword" or "noteBody" or FieldKeys.PublicKey && value.Length > 0)
                Extras.Add(new(spec.Label, value, Manual: true));
        }
        foreach (var node in entry.Nodes)
            Add("节点", string.Join(" · ", new[] { node.Name, node.Role, node.Host, node.Port, node.Service }
                .Where(x => !string.IsNullOrWhiteSpace(x))), false);

        int selected = Math.Max(0, entry.Accounts.FindIndex(x => x.Id == current));
        foreach (var account in entry.Accounts)
        {
            Accounts.Add(new Option($"{Accounts.Count + 1}  {(account.Username.Length > 0 ? account.Username : "未命名账号")}", "")
                { Selected = Accounts.Count == selected });
        }
        void Column(string label, Func<VaultAccount, string> read, bool basic = false)
        {
            var values = entry.Accounts.Select(read).ToList();
            if (!values.Any(x => x.Length > 0)) return;
            AccountFields.Add(new(label, "", basic));
            _values.Add(values);
        }
        Column("用户名", x => x.Username, true);
        Column("密码", x => ItemTemplates.UsesKeyAuth(entry, x) ? "" : x.Password);
        Column("账号说明", x => x.Note);
        if (entry.Note.Length > 0) Extras.Add(new("条目备注", entry.Note));
        foreach (var field in entry.CustomFields.Where(f => f.Value.Length > 0))
            Extras.Add(new(field.Name.Length > 0 ? field.Name : "自定义字段", field.Value, Manual: field.Sensitive));
        Apply(SharePreset.Basic);
    }

    public void Apply(SharePreset preset)
    {
        if (preset == SharePreset.Custom) return;
        foreach (var field in Service.Concat(AccountFields).Concat(Extras))
            field.Selected = !field.Manual && (preset == SharePreset.Full || field.Basic ||
                preset == SharePreset.Credentials && AccountFields.Contains(field) && field.Label == "密码");
    }

    public string Render(bool markdown)
    {
        var sections = new List<string>();
        void Section(IEnumerable<Option> fields, string heading = "")
        {
            var lines = fields.Where(x => x.Selected && x.Value.Length > 0)
                .Select(x => $"{x.Label}：{x.Value}").ToList();
            if (lines.Count == 0) return;
            if (heading.Length > 0) lines.Insert(0, heading);
            sections.Add(string.Join(Environment.NewLine, lines));
        }
        Section(Service);
        for (int i = 0; i < Accounts.Count; i++)
        {
            if (!Accounts[i].Selected) continue;
            Section(AccountFields.Select((field, j) => field with { Value = _values[j][i] }),
                $"【账号 {i + 1}】");
        }
        Section(Extras);
        var nl = Environment.NewLine;
        var text = string.Join(nl + nl, sections);
        if (!markdown || text.Length == 0) return text;
        // Keep punctuation and multiline passwords literal, even when a value contains a code fence.
        int run = 0, length = 3;
        foreach (var c in text)
        {
            run = c == (char)96 ? run + 1 : 0;
            length = Math.Max(length, run + 1);
        }
        var fence = new string((char)96, length);
        return $"{fence}text{nl}{text}{nl}{fence}";
    }
}
