using KeepPassword.Core.Tests.Support;
using KeepPassword.Core.Vault;
using KeepPassword.Core.Autofill;
using Xunit;

namespace KeepPassword.Core.Tests;

public class OrganizationTests
{
    private static VaultEntry Login() => new() { Name = "mail", Url = "https://example.com", Accounts =
        [new() { Username = "alpha", Password = "original" }, new() { Username = "beta", Password = "second" }] };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchiveTrashRestoreAndPurge(bool local)
    {
        var path = TestVault.NewPath();
        using var session = local ? TestVault.CreateLocalUnlocked(path) : TestVault.CreateUnlocked(path);
        var item = Login();
        session.Upsert(item);
        session.Organize([item.Id], OrganizationAction.Websites, "https://example.net");
        Assert.Equal(4, AutofillMatcher.Catalog(session.Entries).Count);
        Assert.Single(AutofillMatcher.SearchCatalog(session.Entries, "ALPHA example.net"));
        Assert.Empty(AutofillMatcher.SearchCatalog(session.Entries, "original"));
        Assert.Empty(AutofillMatcher.SearchCatalog(session.Entries, "alpha beta"));
        session.Organize([item.Id], OrganizationAction.Archive);
        Assert.Empty(session.Entries);
        Assert.Empty(AutofillMatcher.Catalog(session.AllRecords));
        session.Organize([item.Id], OrganizationAction.Trash);
        using var reopened = TestVault.Store().UnlockWithShortKey(path, "short-key");
        Assert.True(reopened.AllRecords.Single().InTrash);
        reopened.Organize([item.Id], OrganizationAction.Restore);
        Assert.Equal(2, reopened.Entries.Single().Websites.Count());
        reopened.Organize([item.Id], OrganizationAction.Trash);
        reopened.Organize([item.Id], OrganizationAction.Purge);
        if (local) Assert.True(reopened.AllRecords.Single().IsDeleted);
        else Assert.Empty(reopened.AllRecords);
    }

    [Fact]
    public void HistoryFollowsAccountAndBatchFailureRollsBack()
    {
        using var session = TestVault.CreateUnlocked(TestVault.NewPath());
        var item = Login();
        session.Upsert(item);
        item.Accounts[1].Password = "new";
        session.Upsert(item);
        var id = item.Accounts[1].Id;
        session.Organize([item.Id], OrganizationAction.DefaultAccount, accountId: id);
        var previous = session.Entries.Single().Accounts[0].PasswordHistory.Single();
        session.Organize([item.Id], OrganizationAction.RestorePassword, accountId: id, previous: previous);
        Assert.Equal("second", session.Entries.Single().Accounts[0].Password);
        Assert.Throws<InvalidOperationException>(() => session.Organize([item.Id, Guid.NewGuid()], OrganizationAction.Archive));
        Assert.Single(session.Entries);
        session.Organize([item.Id], OrganizationAction.Duplicate);
        Assert.Equal(2, session.Entries.Count);
        Assert.Empty(session.Entries.Single(x => x.Id != item.Id).Accounts[0].PasswordHistory);
    }
}
