using KeepPassword.Core.Autofill;
using KeepPassword.Core.Messaging;
using KeepPassword.Core.Vault;
using KeepPassword.Core.Tests.Support;

namespace KeepPassword.Core.Tests;

public sealed class BrowserWorkflowTests
{
    [Fact]
    public void IconImportRequiresMatchingAccountAndOnlyChangesTheLogo()
    {
        var path = TestVault.NewPath();
        using var session = TestVault.CreateUnlocked(path);
        var entry = new VaultEntry { Name = "Portal", Url = "https://portal.example.org", Accounts =
            [new VaultAccount { Username = "person", Password = "test-password" }] };
        session.Upsert(entry);
        session.Save();
        AutofillRequest Request(string url, Guid account)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new { type = "browser-icon", url,
                entryId = entry.Id, accountId = account, iconPng = "image" });
            Assert.True(AutofillProtocol.TryParseDiscover(json, out var request));
            Assert.Equal("image", request.IconPng);
            return request;
        }
        var id = entry.Accounts[0].Id;
        const string logo = "png:example";
        var matched = Request(entry.Url, id);
        Assert.Equal("error", BrowserLoginEditor.SaveIcon(session, Request("https://other.test", id), logo).Type);
        Assert.Equal("error", BrowserLoginEditor.SaveIcon(session, Request(entry.Url, Guid.NewGuid()), logo).Type);
        Assert.Equal("saved", BrowserLoginEditor.SaveIcon(session, matched, logo).Type);
        Assert.Equal("unchanged", BrowserLoginEditor.SaveIcon(session, matched, logo).Type);
        session.Lock();
        Assert.Equal("locked", BrowserLoginEditor.SaveIcon(session, matched, logo).Type);
        using var reopened = TestVault.Store().UnlockWithShortKey(path, "short-key");
        var saved = Assert.Single(reopened.Entries);
        Assert.Equal(logo, saved.Field(VaultEntry.LogoField));
        Assert.Equal("test-password", saved.Accounts[0].Password);
        Assert.Empty(saved.Accounts[0].PasswordHistory);
    }

    [Fact]
    public void BrowserSpaces_ListsEmptySpacesAndReusesExistingNames()
    {
        Assert.True(AutofillProtocol.TryParseDiscover("""{"type":"browser-spaces"}""", out var request));
        Assert.Equal("browser-spaces", request.Operation);
        using var session = TestVault.CreateUnlocked(TestVault.NewPath());
        session.AddSpace("Work");
        session.AddSpace("Empty");
        var reply = AutofillProtocol.Serialize(new AutofillResponse { Type = "spaces", Spaces = session.Spaces });
        Assert.Contains("Empty", reply);
        foreach (var name in new[] { "work", "Personal" })
            Assert.Equal("saved", BrowserLoginEditor.Save(session, new AutofillRequest
            {
                Operation = "browser-save", Url = "https://example.test", Space = name,
                ShortKey = "short-key", Username = "test", Password = "dummy"
            }).Type);
        Assert.Equal(3, session.Spaces.Count);
        Assert.Contains(session.Entries, item => item.Space == "Work");
        Assert.Contains(session.Entries, item => item.Space == "Personal");
    }

    [Theory]
    [InlineData("http://localhost:8000", "来源", "http://localhost:8000/login", true)]
    [InlineData("http://localhost:8000", "来源", "http://localhost:8001/login", false)]
    [InlineData("http://intranet:8000", "", "http://intranet:8001", false)]
    [InlineData("http://[::1]:8000", "来源", "http://[::1]:8000", true)]
    [InlineData("https://prod.example.com", "主机", "https://test.example.com", false)]
    [InlineData("https://prod.example.com", "来源", "http://prod.example.com", false)]
    [InlineData("https://admin.example.com/root", "路径", "https://admin.example.com/root/login", true)]
    [InlineData("https://admin.example.com/root", "路径", "https://admin.example.com/root-other", false)]
    public void AddressRuleIsTheSameForUnlockedAndIndexedCandidates(string saved, string mode, string page, bool matches)
    {
        var entry = new VaultEntry { Url = saved, Accounts = [new VaultAccount { Password = "dummy" }] };
        entry.SetField(FieldKeys.BrowserMatch, mode);
        var request = new AutofillRequest { Origin = AutofillOrigin.Browser, Url = page };
        Assert.Equal(matches, AutofillMatcher.Match([entry], request).Count == 1);
        Assert.Equal(matches, AutofillMatcher.MatchCatalog(AutofillMatcher.Catalog([entry]), request).Count == 1);
    }

    [Fact]
    public void SaveAndUpdateRequireAuthorizationAndKeepHistoryWhenReopened()
    {
        var path = TestVault.NewPath();
        using (var session = TestVault.CreateUnlocked(path))
        {
            AutofillRequest Create(string key) => new()
            {
                Operation = "browser-save", Url = "http://localhost:8081/register?ignored=1",
                Username = "tester", Password = "first-test-password", ShortKey = key
            };

            Assert.Equal("error", BrowserLoginEditor.Save(session, Create("wrong")).Type);
            Assert.Empty(session.Entries);
            Assert.Equal("saved", BrowserLoginEditor.Save(session, Create("short-key")).Type);
            Assert.Equal("error", BrowserLoginEditor.Save(session, Create("short-key")).Type);
            var entry = Assert.Single(session.Entries);
            var account = Assert.Single(entry.Accounts);

            AutofillRequest Update(int port) => new()
            {
                Operation = "browser-update", Url = $"http://localhost:{port}/change",
                EntryId = entry.Id, AccountId = account.Id, ShortKey = "short-key", Password = "second-test-password"
            };
            Assert.Equal("error", BrowserLoginEditor.Save(session, Update(8082)).Type);
            Assert.Equal("saved", BrowserLoginEditor.Save(session, Update(8081)).Type);
            Assert.Equal("unchanged", BrowserLoginEditor.Save(session, Update(8081)).Type);
        }

        using var reopened = TestVault.Store().UnlockWithShortKey(path, "short-key");
        var saved = Assert.Single(reopened.Entries);
        Assert.Equal("http://localhost:8081", saved.Url);
        var current = Assert.Single(saved.Accounts);
        Assert.Equal("second-test-password", current.Password);
        Assert.Equal("first-test-password", Assert.Single(current.PasswordHistory).Password);
    }

    [Fact]
    public void UnlockedSessionAllowsFillAndSaveUntilLocked()
    {
        using var session = TestVault.CreateUnlocked(TestVault.NewPath());
        var save = new AutofillRequest { Operation = "browser-save", Url = "https://example.com", Username = "test", Password = "dummy" };
        Assert.Equal("saved", BrowserLoginEditor.Save(session, save).Type);
        var entry = Assert.Single(session.Entries);
        var login = new AutofillRequest { Operation = "fill-candidate", Url = save.Url, EntryId = entry.Id, AccountId = entry.Accounts[0].Id };
        Assert.Equal("fill", AutofillCoordinator.FillCandidate(session, login).Type);
        session.Lock();
        Assert.Equal("locked", AutofillCoordinator.FillCandidate(session, login).Type);
        Assert.Equal("locked", BrowserLoginEditor.Save(session, save).Type);
    }

    [Fact]
    public void CopyRequestsRequireMatchingSiteAccountAndUnlockedVault()
    {
        using var session = TestVault.CreateUnlocked(TestVault.NewPath());
        var account = new VaultAccount { Username = "tester", Password = "dummy", TotpSecret = "JBSWY3DPEHPK3PXP" };
        var entry = new VaultEntry { Url = "https://example.com", Accounts = [account] };
        session.Upsert(entry);
        AutofillRequest Request(string operation, string url)
        {
            Assert.True(AutofillProtocol.TryParseDiscover($$"""
                {"type":"{{operation}}","entryId":"{{entry.Id}}","accountId":"{{account.Id}}","url":"{{url}}"}
                """, out var parsed));
            return parsed;
        }
        foreach (var op in new[] { "copy-username", "copy-password", "copy-otp" })
        {
            Assert.Equal("cancelled", AutofillCoordinator.FillCandidate(session, Request(op, "https://other.test")).Type);
            var result = AutofillCoordinator.FillCandidate(session, Request(op, entry.Url));
            if (op != "copy-otp") Assert.Equal("fill", result.Type);
            else Assert.True(result.Type == "otp" || result.RetrySeconds != null);
        }
        session.Lock();
        Assert.Equal("locked", AutofillCoordinator.FillCandidate(session, Request("copy-password", entry.Url)).Type);
    }

    [Fact]
    public void OtpReturnsOnlyTheCurrentCodeWhenUnlocked()
    {
        using var session = TestVault.CreateUnlocked(TestVault.NewPath());
        var account = new VaultAccount { Username = "tester", Password = "dummy", TotpSecret = "JBSWY3DPEHPK3PXP" };
        var entry = new VaultEntry { Url = "https://example.com", Accounts = [account] };
        session.Upsert(entry);
        var response = AutofillCoordinator.FillCandidate(session, new AutofillRequest
        {
            Operation = "fill-otp", Url = entry.Url, EntryId = entry.Id, AccountId = account.Id
        });
        Assert.Null(response.Password);
        Assert.Null(response.Username);
        if (response.Type == "otp") Assert.Matches(@"^\d{6}$", response.Code!);
        else Assert.Contains("即将刷新", response.Message);
    }
}
