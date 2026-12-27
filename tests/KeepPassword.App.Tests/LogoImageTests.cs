using KeepPassword.App.Views;
using KeepPassword.Core.Vault;
using SkiaSharp;

namespace KeepPassword.App.Tests;

public class LogoImageTests
{
    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void UploadProducesSquarePngWithinFieldLimit(SKEncodedImageFormat format)
    {
        using var source = new SKBitmap(256, 128);
        source.Erase(SKColors.RoyalBlue);
        using var encoded = source.Encode(format, 90);
        var value = LogoCatalog.Normalize(encoded.ToArray());
        Assert.StartsWith("png:", value);
        Assert.True(value.Length <= VaultItemRules.MaxValueLength);
        using var output = SKBitmap.Decode(Convert.FromBase64String(value[4..]));
        Assert.Equal(128, output.Width);
        Assert.Equal(output.Width, output.Height);
        Assert.Equal(0, output.GetPixel(0, 0).Alpha);
        Assert.Equal(255, output.GetPixel(64, 64).Alpha);
        Assert.Throws<InvalidDataException>(() => LogoCatalog.Normalize(encoded.ToArray(), browser: true));
    }

    [Fact]
    public void BrowserOnlyAcceptsBoundedPng()
    {
        using var source = new SKBitmap(64, 64);
        source.Erase(SKColors.Orange);
        using var encoded = source.Encode(SKEncodedImageFormat.Png, 100);
        Assert.StartsWith("png:", LogoCatalog.Normalize(encoded.ToArray(), browser: true));
        using var jpg = source.Encode(SKEncodedImageFormat.Jpeg, 85);
        Assert.Throws<InvalidDataException>(() => LogoCatalog.Normalize(jpg.ToArray(), browser: true));
        Assert.Throws<InvalidDataException>(() => LogoCatalog.Normalize([1,2,3]));
        Assert.Throws<InvalidDataException>(() => LogoCatalog.Normalize(new byte[5242881]));
    }
}
