using KeepPassword.Core.Totp;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Services;

internal sealed class QuickSearchIndex
{
    private static readonly string[] PublicFields =
    [
        "kp.websites", FieldKeys.Host, FieldKeys.Port, FieldKeys.Protocol, FieldKeys.Driver, FieldKeys.Database,
        FieldKeys.Product, FieldKeys.KeyType, FieldKeys.Fingerprint, FieldKeys.ClientId, FieldKeys.Environment
    ];

    internal static IReadOnlyList<string> SecretFields { get; } =
        [FieldKeys.ApiKey, FieldKeys.Secret, FieldKeys.Token, FieldKeys.PrivateKey, FieldKeys.Passphrase];

    internal static IReadOnlyList<QuickSearchIndex> Capture(IEnumerable<VaultEntry> entries, bool includeNotes = false) =>
        entries.Where(entry => entry.Active).Select(entry => new QuickSearchIndex(entry, includeNotes)).ToArray();

    private QuickSearchIndex(VaultEntry source, bool includeNotes)
    {
        Entry = new VaultEntry
        {
            Id = source.Id, Name = source.Name, Kind = source.Kind, Url = source.Url, Space = source.Space,
            Favorite = source.Favorite, Tags = source.Tags.ToList(), Nodes = source.Nodes.Select(node => node.Clone()).ToList(),
            Note = includeNotes ? source.Note : "",
            Accounts = source.Accounts.Select(account => new VaultAccount
            {
                Id = account.Id, Username = account.Username, Note = includeNotes ? account.Note : ""
            }).ToList(),
            Fields = PublicFields.Where(key => source.Fields.ContainsKey(key))
                .ToDictionary(key => key, source.Field, StringComparer.Ordinal)
        };
        if (includeNotes)
        {
            Entry.CustomFields = source.CustomFields.Select(field => new VaultCustomField
            {
                Name = field.Name, Value = field.Sensitive ? "" : field.Value, Sensitive = field.Sensitive
            }).ToList();
        }
        Accounts = source.Accounts.GroupBy(account => account.Id).ToDictionary(group => group.Key, group =>
        {
            var account = group.First();
            return new AccountAvailability(!string.IsNullOrEmpty(account.Password),
                TotpGenerator.TryParseSecret(account.TotpSecret ?? "", out _),
                account.PasswordHistory.Select(previous => previous.ReplacedAt).ToArray());
        });
        AvailableSecrets = SecretFields.Concat(ItemTemplates.Fields(source).Where(f => f.Sensitive).Select(f => f.Key))
            .Where(key => source.Field(key).Length > 0).ToHashSet(StringComparer.Ordinal);
    }

    public VaultEntry Entry { get; }
    public IReadOnlyDictionary<Guid, AccountAvailability> Accounts { get; }
    public IReadOnlySet<string> AvailableSecrets { get; }

    internal sealed record AccountAvailability(bool HasPassword, bool HasCode, IReadOnlyList<DateTimeOffset> History);
}
