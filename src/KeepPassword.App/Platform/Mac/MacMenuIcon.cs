using SkiaSharp;

namespace KeepPassword.App.Platform.Mac;

internal static class MacMenuIcon
{
    // AppKit uses only the alpha channel of a template. Leave the keyhole and
    // the outside transparent so the menu bar can show through in any appearance.
    internal static MemoryStream Create()
    {
        using var bitmap = new SKBitmap(36, 36, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        using var shield = SKPath.ParseSvgPathData(
            "M17 1.5 Q18 0.8 19 1.5 Q25 5.4 30 5.8 Q32 6 32 8 V16 Q32 27 19 34 Q18 34.6 17 34 Q4 27 4 16 V8 Q4 6 6 5.8 Q11 5.4 17 1.5 Z " +
            "M16.2 18.5 A4.3 4.3 0 1 1 19.8 18.5 L21 24 Q21.2 25 20 25 H16 Q14.8 25 15 24 Z");
        shield.FillType = SKPathFillType.EvenOdd;
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.DrawPath(shield, paint);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new MemoryStream(png.ToArray(), writable: false);
    }
}
