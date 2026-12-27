using Avalonia.Media;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Views;

internal static class EntryIcons
{
    // Offline marks. Never contact hosts from the vault to fetch an icon.
    private static readonly Lazy<Dictionary<string, IImage>> Sites = new(() => new()
    {
        ["microsoft.com"] = DatabaseIcons.Build([
            ("#f25022","M0 0h11v11H0z"), ("#7fba00","M13 0h11v11H13z"),
            ("#00a4ef","M0 13h11v11H0z"), ("#ffb900","M13 13h11v11H13z")]),
        ["google.com"] = DatabaseIcons.Build([
            ("#4285f4","M12 10H23Q24 17 19 21L15 18Q18 17 18 14H12Z"),
            ("#34a853","M19 21Q16 24 12 24Q4 24 1 17L5 14Q8 21 15 18Z"),
            ("#fbbc05","M1 17Q-1 12 1 7L5 10Q4 12 5 14Z"),
            ("#ea4335","M1 7Q4 0 12 0Q17 0 20 3L16 7Q9 2 5 10Z")]),
        ["gitlab.com"] = DatabaseIcons.Build([
            ("#e24329","M0 12L4 1L8 10H16L20 1L24 12L12 23Z"),
            ("#fc6d26","M0 12L8 10L12 23L16 10L24 12L12 23Z")]),
        ["github.com"] = DatabaseIcons.Build([
            ("#64748b","M12 0A12 12 0 1 0 12 24A12 12 0 1 0 12 0"),
            ("#ffffff","M5 5L9 7Q12 6 15 7L19 5L18 9Q23 16 14 18L15 24H9L10 18Q1 16 6 9Z")])
    });

    private static readonly Dictionary<VaultItemKind, IImage> Types = new();

    private static IImage TypeIcon(VaultItemKind kind)
    {
        if (Types.TryGetValue(kind, out var icon)) return icon;
        return Types[kind] = new DrawingImage(new GeometryDrawing
        {
            Geometry = Details.DetailHeaderContent.Icon(kind),
            Pen = new Pen(Brush.Parse("#5684da"), 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round)
        });
    }

    internal static IReadOnlyDictionary<string, IImage> SiteIcons => Sites.Value;

    public static IImage? Logo(VaultEntry entry)
    {
        if (Avalonia.Application.Current is null || !Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return null;
        return LogoCatalog.Resolve(entry.Field(LogoCatalog.Key)) ?? AutomaticLogo(entry);
    }

    internal static IImage? AutomaticLogo(VaultEntry entry)
    {
        if (Avalonia.Application.Current is null || !Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return null;
        if (entry.Kind == VaultItemKind.Database) return DatabaseIcons.Find(entry.Field(FieldKeys.Driver)) ?? TypeIcon(entry.Kind);
        if (entry.Kind == VaultItemKind.Server) return ServerIcons.Find(entry.Field(FieldKeys.Protocol)) ?? TypeIcon(entry.Kind);
        if (entry.Kind != VaultItemKind.Login || string.IsNullOrWhiteSpace(entry.Url)) return TypeIcon(entry.Kind);
        var host = DomainGrouping.HostOf(entry.Url);
        return Sites.Value.FirstOrDefault(site => host == site.Key || host.EndsWith("." + site.Key, StringComparison.OrdinalIgnoreCase)).Value
            ?? LogoCatalog.ForHost(host);
    }

    public static string Badge(VaultEntry entry)
    {
        if (entry.Kind == VaultItemKind.Login && DomainGrouping.HostOf(entry.Url) is { Length: > 0 } host)
        {
            var site = DomainGrouping.TryRegistrableDomain(host, out var domain) ? domain : host;
            return site[..Math.Min(2, site.Length)].ToUpperInvariant();
        }
        return VaultItemKinds.Badge(entry.Kind);
    }
}
