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

    public static bool Matches(VaultEntry entry, string needle) => CreateMatcher(needle)(entry);

    public static Func<VaultEntry, bool> CreateMatcher(string? query)
    {
        var matches = CreateAccountMatcher(query ?? "");
        return entry => matches(entry, null);
    }

    public static Func<VaultEntry, VaultAccount?, bool> CreateAccountMatcher(string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(t => (Text: t, Key: Separators.Replace(t, ""))).ToArray();
        bool MatchesAll(VaultEntry entry, VaultAccount? account) =>
            terms.All(t => Matches(entry, t.Text, t.Key, account));
        return (entry, account) => entry.Active && (account is null && entry.Accounts.Count > 0
            ? entry.Accounts.Any(a => MatchesAll(entry, a)) : MatchesAll(entry, account));
    }

    private static bool Matches(VaultEntry entry, string needle, string normalizedNeedle, VaultAccount? account = null)
    {
        bool Contains(string? value) =>
            !string.IsNullOrEmpty(value) &&
            (value.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
             (normalizedNeedle.Length > 0 &&
              Separators.Replace(value, "").Contains(normalizedNeedle, StringComparison.OrdinalIgnoreCase)));

        bool Phonetic(string text) => PhoneticSearch.Contains(text, normalizedNeedle);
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
            || entry.Nodes.Any(node => Contains(node.Name) || Contains(node.Role) || Contains(node.Host) || Contains(node.Service))
            || Phonetic(entry.Name) || Phonetic(entry.Space) || entry.Tags.Any(Phonetic)
            || (account != null && Phonetic(account.Username));
    }
}
