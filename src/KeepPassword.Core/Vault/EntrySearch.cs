using System.Text.RegularExpressions;

namespace KeepPassword.Core.Vault;

public static class EntrySearch
{
    private static readonly Regex Separators = new(@"[\s\p{P}\p{S}]+");

    private static readonly string[] SearchableFields =
    [
        FieldKeys.Host,
        FieldKeys.Port,
        FieldKeys.Protocol,
        FieldKeys.Driver,
        FieldKeys.Database,
        FieldKeys.Environment,
        FieldKeys.Product,
        FieldKeys.KeyType,
        FieldKeys.Fingerprint,
        FieldKeys.ClientId
    ];

    public static IReadOnlyList<VaultEntry> Query(IEnumerable<VaultEntry> entries, string? query) =>
        entries.Where(CreateMatcher(query)).ToList();

    public static bool Matches(VaultEntry entry, string needle) =>
        Matches(entry, needle, Separators.Replace(needle, ""));

    public static Func<VaultEntry, bool> CreateMatcher(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return static _ => true;
        }

        var needle = query.Trim();
        var normalizedNeedle = Separators.Replace(needle, "");
        return entry => Matches(entry, needle, normalizedNeedle);
    }

    public static Func<VaultEntry, VaultAccount?, bool> CreateAccountMatcher(string query)
    {
        var needle = query.Trim();
        var normalized = Separators.Replace(needle, "");
        return (entry, account) => Matches(entry, needle, normalized, account);
    }

    private static bool Matches(VaultEntry entry, string needle, string normalizedNeedle, VaultAccount? account = null)
    {
        bool Contains(string? value) =>
            !string.IsNullOrEmpty(value) &&
            (value.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
             (normalizedNeedle.Length > 0 &&
              Separators.Replace(value, "").Contains(normalizedNeedle, StringComparison.OrdinalIgnoreCase)));

        return Contains(entry.Name)
            || Contains(entry.Url) || Contains(entry.Field("kp.websites"))
            || (account is null ? entry.Accounts.Any(item => Contains(item.Username) || Contains(item.Note))
                : Contains(account.Username) || Contains(account.Note))
            || Contains(entry.Note)
            || Contains(entry.Space)
            || entry.Tags.Any(Contains)
            || Contains(VaultItemKinds.DisplayName(entry.Kind))
            || SearchableFields.Any(key => Contains(entry.Field(key)))
            || entry.CustomFields.Any(field => Contains(field.Name) || (!field.Sensitive && Contains(field.Value)))
            || entry.Nodes.Any(node => Contains(node.Name) || Contains(node.Role) || Contains(node.Host) || Contains(node.Service));
    }
}
