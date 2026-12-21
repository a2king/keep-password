using KeepPassword.Core.Tests.Support;
using KeepPassword.Core.Vault;
using KeepPassword.Core.Autofill;
using Xunit;

namespace KeepPassword.Core.Tests;

public class DeviceGrantTests
{
    [Fact]
    public void WrongKeyWrongVaultRevocationAndLock()
    {
        var path = TestVault.NewPath();
        using var vault = TestVault.CreateLocalUnlocked(path);
        using var other = TestVault.CreateLocalUnlocked(TestVault.NewPath());
        Assert.Throws<CredentialRejectedException>(() => vault.CreateDeviceGrant("wrong"));
        var grant = vault.CreateDeviceGrant("short-key");
        Assert.Throws<UnlockFailedException>(() => TestVault.Store().OpenWithDeviceGrant(other.VaultPath, grant));
        using (var opened = TestVault.Store().OpenWithDeviceGrant(path, grant))
            Assert.True(opened.VerifyShortKey("short-key"));
        vault.ChangeShortKeyWithCurrent("short-key", "replacement");
        Assert.Throws<UnlockFailedException>(() => TestVault.Store().OpenWithDeviceGrant(path, grant));
        vault.Lock();
        Assert.ThrowsAny<Exception>(() => vault.CreateDeviceGrant("replacement"));
    }

    [Fact]
    public void InspectBackupIsReadOnlyAndRejectsWrongKeyAndCorruption()
    {
        using var vault = TestVault.CreateLocalUnlocked(TestVault.NewPath());
        using var other = TestVault.CreateLocalUnlocked(TestVault.NewPath());
        var backup = TestVault.NewPath();
        EncryptedBackup.Export(vault.VaultPath, backup);
        vault.Upsert(new VaultEntry { Name = "mail", Accounts = [new() { Username = "ada", Password = "dummy" }] });
        vault.Save();
        var before = File.ReadAllBytes(vault.VaultPath);
        Assert.Equal(1, vault.InspectBackup(backup).Pending);
        Assert.Throws<CredentialRejectedException>(() => other.InspectBackup(backup));
        File.WriteAllText(backup, "broken");
        Assert.Throws<InvalidDataException>(() => vault.InspectBackup(backup));
        Assert.Equal(before, File.ReadAllBytes(vault.VaultPath));
    }
}
