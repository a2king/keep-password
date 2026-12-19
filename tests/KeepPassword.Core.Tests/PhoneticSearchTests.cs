using KeepPassword.Core.Tests.Support;
using KeepPassword.Core.Vault;
using KeepPassword.Core.Autofill;
using Xunit;

namespace KeepPassword.Core.Tests;

public class PhoneticSearchTests
{
    [Theory]
    [InlineData("zgyh admin", true)]
    [InlineData("zhongguoyinhang work", true)]
    [InlineData("admin guest", false)]
    [InlineData("银行 私人", true)]
    [InlineData("guest work", false)]
    public void KeywordsStayWithinOneAccount(string query, bool expected)
    {
        var entry = new VaultEntry { Name = "中国银行", Space = "私人",
            Accounts = [new() { Username = "admin", Note = "work" }, new() { Username = "guest" }] };
        Assert.Equal(expected, EntrySearch.Matches(entry, query));
    }
}
