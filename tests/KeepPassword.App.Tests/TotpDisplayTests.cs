using KeepPassword.App.ViewModels;

namespace KeepPassword.App.Tests;

public class TotpDisplayTests
{
    [Theory]
    [InlineData("012345", "012 345")]
    [InlineData("12345678", "1234 5678")]
    [InlineData("密钥无法识别", "密钥无法识别")]
    public void CodeSpacingDoesNotChangeClipboardValue(string code, string display)
    {
        var row = new TotpRowView { EntryId = Guid.NewGuid(), AccountId = Guid.NewGuid(), Name = "Demo", Secret = null, Code = code };
        Assert.Equal(display, row.DisplayCode);
        Assert.Equal(code, row.Code);
    }
}
