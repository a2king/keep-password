using KeepPassword.Core.Vault;

namespace KeepPassword.Core.Autofill;

public static class BrowserAddress
{
    public static Uri? Parse(string? value, bool allowBareHost = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var address = value.Trim();
        if (allowBareHost && !address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri : null;
    }

    public static bool Matches(string? website, string mode, string? page)
    {
        var saved = Parse(website, allowBareHost: true);
        var target = Parse(page);
        if (saved is null || target is null) return false;
        var sameHost = string.Equals(saved.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase);
        var sameOrigin = sameHost && saved.Scheme == target.Scheme && saved.Port == target.Port;
        return mode.Trim() switch
        {
            "主机" => sameHost && (target.Scheme == "https" || saved.Scheme == "http"),
            "来源" => sameOrigin,
            "路径" => sameOrigin && (target.AbsolutePath == saved.AbsolutePath
                || target.AbsolutePath.StartsWith(saved.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal)),
            "" => saved.Scheme == target.Scheme &&
                (sameHost && saved.Port == target.Port
                 || saved.IsDefaultPort && target.IsDefaultPort
                 && DomainGrouping.HostsMatch(saved.IdnHost, target.IdnHost)
                 && saved.HostNameType == UriHostNameType.Dns && target.HostNameType == UriHostNameType.Dns),
            _ => false
        };
    }
}
