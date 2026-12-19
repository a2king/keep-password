using KeepPassword.Core.Tests.Support;
using KeepPassword.Core.Vault;
using KeepPassword.Core.Autofill;
using Xunit;

namespace KeepPassword.Core.Tests;

public class PersonalItemTests
{
    [Fact]
    public void EncryptedRoundTripSupportsAllFivePersonalTemplates()
    {
        var path = TestVault.NewPath();
        using var session = TestVault.CreateLocalUnlocked(path);
        foreach (var kind in VaultItemKinds.All.Where(VaultItemKinds.IsPersonal))
        {
            var entry = new VaultEntry { Name = "Personal", Kind = kind };
            Assert.NotNull(VaultItemRules.Validate(entry));
            foreach (var field in ItemTemplates.Fields(entry))
            {
                Assert.True(field.Sensitive);
                entry.SetField(field.Key, "personal-test-secret");
            }
            session.Upsert(entry);
        }
        session.Save();
        using var opened = TestVault.Store().UnlockWithShortKey(path, "short-key");
        Assert.Equal(5, opened.Entries.Select(x => x.Kind).Distinct().Count());
        Assert.Empty(AutofillMatcher.Catalog(opened.Entries));
        Assert.DoesNotContain("personal-test-secret", File.ReadAllText(path));
        foreach (var entry in opened.Entries)
            Assert.All(ItemTemplates.Fields(entry), f => Assert.Equal("personal-test-secret", entry.Field(f.Key)));
    }
}
