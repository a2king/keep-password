using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using KeepPassword.Core.Vault;
using SkiaSharp;

namespace KeepPassword.App.Views;

internal sealed record LogoChoice(string Id, string Name, string Category, string Aliases, Func<IImage?> Load)
{
    private IImage? _image;
    public IImage? Image => _image ??= Load();
}

internal static class LogoCatalog
{
    internal const string Key = VaultEntry.LogoField;
    internal const string Png = "png:";
    private sealed record Brand(string Id, string Name, string Category, string Aliases, string[] Domains, string Color, string Path);
    private static readonly Dictionary<string, LogoChoice> Domains = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<Dictionary<string, LogoChoice>> Catalog = new(Build);
    private static readonly ConditionalWeakTable<string, Bitmap> Pictures = new();
    public static IEnumerable<LogoChoice> All => Catalog.Value.Values;

    private static Dictionary<string, LogoChoice> Build()
    {
        var items = new Dictionary<string, LogoChoice>();
        foreach (var (site, icon) in EntryIcons.SiteIcons)
            items.Add(site, new(site, site switch
            {
                "github.com" => "GitHub", "gitlab.com" => "GitLab", "google.com" => "Google", _ => "Microsoft"
            }, "常用", site, () => icon));
        using var stream = AssetLoader.Open(new Uri("avares://KeepPassword/Assets/Brands/catalog.json"));
        foreach (var brand in JsonSerializer.Deserialize<Brand[]>(stream)!)
        {
            var item = new LogoChoice(brand.Id, brand.Name, brand.Category,
                brand.Aliases + " " + string.Join(" ", brand.Domains),
                () => DatabaseIcons.Build([(brand.Color, brand.Path)]));
            items.Add(item.Id, item);
            foreach (var domain in brand.Domains) Domains.Add(domain, item);
        }
        foreach (var protocol in ItemTemplates.Protocols.Where(p => p.Code != "generic"))
            items.Add(protocol.Code, new(protocol.Code, protocol.Name, "运维", "服务器", () => ServerIcons.Find(protocol.Code)));
        foreach (var driver in ItemTemplates.Drivers.Where(d => d.Code != "sqlserver"))
            items.Add(driver.Code, new(driver.Code, driver.Name, "数据", "数据库", () => DatabaseIcons.Find(driver.Code)));

        return items;
    }

    public static IImage? ForHost(string host)
    {
        if (host.Length == 0) return null;
        _ = Catalog.Value;
        while (host.Length > 0)
        {
            if (Domains.TryGetValue(host, out var item)) return item.Image;
            var dot = host.IndexOf('.');
            if (dot < 0) break;
            host = host[(dot + 1)..];
        }
        return null;
    }

    public static IImage? Resolve(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > VaultItemRules.MaxValueLength) return null;
        if (!value.StartsWith(Png, StringComparison.Ordinal)) return Catalog.Value.GetValueOrDefault(value)?.Image;
        // Never keep private artwork alive through a process-wide strong cache.
        try
        {
            return Pictures.GetValue(value, encoded =>
            {
                var bytes = Convert.FromBase64String(encoded[Png.Length..]);
                using var codec = CheckImage(bytes, true);
                using var input = new MemoryStream(bytes);
                return new Bitmap(input);
            });
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidDataException or InvalidOperationException)
        {
            return null;
        }
    }

    private static SKCodec CheckImage(byte[] data, bool smallPng)
    {
        using var buffer = SKData.CreateCopy(data);
        var codec = SKCodec.Create(buffer) ?? throw new InvalidDataException("无法读取图片。");
        var info = codec.Info;
        var valid = smallPng ? codec.EncodedFormat == SKEncodedImageFormat.Png && info.Width <= 128 && info.Height <= 128
            : codec.EncodedFormat is SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp
                && info.Width <= 4096 && info.Height <= 4096;
        if (valid && info.Width > 0 && info.Height > 0) return codec;
        codec.Dispose();
        throw new InvalidDataException("请使用尺寸不超过 4096 × 4096 的 PNG、JPEG 或 WebP 图片。");
    }

    public static string Normalize(byte[] data, bool browser = false)
    {
        if (data.Length == 0 || data.Length > (browser ? 49152 : 5242880))
            throw new InvalidDataException("请选择不超过 5 MB 的图片。");
        using var codec = CheckImage(data, browser);
        using var source = new SKBitmap(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("图片解码失败。");
        // Re-encode only pixels, dropping metadata. Reduce noisy images to fit the vault field limit.
        for (var side = 128; side >= 64; side -= 32)
        {
            using var tile = new SKBitmap(side, side, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(tile);
            canvas.Clear(SKColors.Transparent);
            var scale = (float)side / Math.Max(source.Width, source.Height);
            var x = (side - source.Width * scale) / 2;
            var y = (side - source.Height * scale) / 2;
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
            canvas.DrawBitmap(source, new SKRect(x, y, side - x, side - y), paint);
            using var png = tile.Encode(SKEncodedImageFormat.Png, 100);
            var value = Png + Convert.ToBase64String(png.ToArray());
            if (value.Length <= VaultItemRules.MaxValueLength) return value;
        }
        throw new InvalidDataException("图片过大，请换一张图片。");
    }
}
