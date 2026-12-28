using System.Security.Cryptography;
using System.Text;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Paths;
using KeepPassword.Core.Vault;

namespace KeepPassword.Core.Autofill;

// Separate from the vault key and the quick-unlock file. Never create a key during lookup.
internal static class MacAutofillIndex
{
    private static string KeyPath => Path.Combine(
        Path.GetDirectoryName(CacheDirectory.SettingsFile())!, "autofill", "index.key");

    // Reject an old index after replacing, moving or restoring a vault.
    private static byte[] Context(string vaultPath)
    {
        var file = new FileInfo(vaultPath);
        return Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"keep-password/mac-autofill/v1|{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}"));
    }

    internal static void Write(string vaultPath, string indexPath, byte[] json)
    {
        var key = VaultStore.LoadOrCreateDeviceKey(KeyPath);
        try
        {
            var (nonce, ciphertext, tag) = VaultCipher.Encrypt(key, json, Context(vaultPath));
            VaultStore.WriteProtectedFile(indexPath, [.. nonce, .. tag, .. ciphertext]);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static byte[] Read(string vaultPath, byte[] stored)
    {
        const int start = VaultCipher.NonceLength + VaultCipher.TagLength;
        if (stored.Length <= start) throw new CryptographicException();
        var key = File.ReadAllBytes(KeyPath);
        try
        {
            if (key.Length != Argon2Id.HashLength) throw new CryptographicException();
            return VaultCipher.Decrypt(key, stored[..VaultCipher.NonceLength], stored[start..],
                stored[VaultCipher.NonceLength..start], Context(vaultPath));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
