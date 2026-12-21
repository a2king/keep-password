using System.Text;

namespace KeepPassword.Core.Vault;

internal static class PhoneticSearch
{
    // Single-character readings from Windows ICU Han-Latin, U+4E00..U+9FFF.
    private static readonly Lazy<string[]> Readings = new(() =>
    {
        using var stream = typeof(PhoneticSearch).Assembly.GetManifestResourceStream("HanReadings")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().TrimEnd().Split('|');
    });

    internal static bool Contains(string value, string normalized)
    {
        if (normalized.Length < 2 || !normalized.All(char.IsAsciiLetterOrDigit)
            || !value.Any(c => c is >= '一' and <= '\u9fff')) return false;
        var full = new StringBuilder();
        var initials = new StringBuilder();
        char last = default;
        foreach (var c in value)
        {
            if (c is >= '一' and <= '\u9fff')
            {
                var word = c == '行' && last == '银' ? "hang" :
                    c == '重' && value.Contains("重庆") ? "chong" : Readings.Value[c - '一'];
                if (word.Length > 0) { full.Append(word); initials.Append(word[0]); }
            }
            else if (char.IsAsciiLetterOrDigit(c)) { full.Append(c); initials.Append(c); }
            last = c;
        }
        return full.ToString().Contains(normalized, StringComparison.OrdinalIgnoreCase)
            || initials.ToString().Contains(normalized, StringComparison.OrdinalIgnoreCase);
    }
}
