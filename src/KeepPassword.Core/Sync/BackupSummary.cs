using System.Globalization;

namespace KeepPassword.Core.Sync;

// OSS metadata is a display hint only. Never use it to authorize a restore.
internal sealed record BackupSummary(string Platform, string KeyId, int Count)
{
    internal const string Header = "x-oss-meta-kp-summary";
    public string WireValue => FormattableString.Invariant($"v1:{Platform}:{KeyId}:{Count}");
    public override string ToString() => $"{Platform} · {Count} 条 · 密钥 {KeyId}";

    internal static BackupSummary? Parse(string? value)
    {
        if (value is not { Length: <= 48 } ||
            value.Split(':') is not ["v1", var platform, var id, var count] ||
            platform is not ("Mac" or "iOS") || id.Length != 12 || !id.All(char.IsAsciiHexDigitUpper) ||
            !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var total))
            return null;
        return new(platform, id, total);
    }
}
