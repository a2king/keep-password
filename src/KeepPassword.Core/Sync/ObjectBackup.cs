using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Vault;

namespace KeepPassword.Core.Sync;

internal sealed record BackupKeyEnvelope(string KeyId, byte[] Salt, byte[] Nonce, byte[] Ciphertext, byte[] Tag);

internal static class ObjectBackup
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    private const int Version = 1;

    private sealed record Snapshot(int Version, string Name, byte[] Data, BackupKeyEnvelope? Key, byte[] Integrity);

    public static BackupKeyEnvelope ProtectKey(VaultSession session, string passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length is < 12 or > 1024)
            throw new ArgumentException("备份口令须为 12 至 1024 个字符。");
        if (!session.UsesIndependentKey)
            throw new InvalidOperationException("请先升级保险库密钥格式。");

        var dataKey = session.CopyDataKey();
        var salt = RandomNumberGenerator.GetBytes(Argon2Id.SaltLength);
        try
        {
            var wrappingKey = Argon2Id.Derive(passphrase, KdfProfile.Interactive, salt);
            try
            {
                var keyId = VaultKeyFile.Id(dataKey);
                var (nonce, ciphertext, tag) = VaultCipher.Encrypt(wrappingKey, dataKey, KeyAad(keyId));
                return new BackupKeyEnvelope(keyId, salt, nonce, ciphertext, tag);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(wrappingKey);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    public static byte[] Create(VaultSession session, string name, BackupKeyEnvelope? key) =>
        CreateUpload(session, name, key, false).Bytes;

    public static (byte[] Bytes, BackupSummary? Summary) CreateUpload(VaultSession session, string name,
        BackupKeyEnvelope? key, bool includeMacSummary)
    {
        var (data, dataKey, count) = session.CaptureObjectBackup(includeMacSummary);
        try
        {
            if (key is not null && key.KeyId != VaultKeyFile.Id(dataKey))
                throw new InvalidOperationException("保险库密钥已更换，请重新设置备份口令。");

            var integrity = Authenticate(dataKey, name, data, key);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Snapshot(Version, name, data, key, integrity));
            if (bytes.Length > MaxBytes)
                throw new InvalidDataException("保险库备份超过大小上限。");
            return (bytes, includeMacSummary ? new BackupSummary("Mac", VaultKeyFile.Id(dataKey), count) : null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    // Validate the actual archive before prompting for a destination or replacing local data.
    public static (string KeyId, int Count) Preview(string name, byte[] bytes, string passphrase, string? localKey) =>
        Restore(name, bytes, passphrase, localKey, (data, key) =>
        {
            var (_, entries, _) = VaultStore.DecodeObjectBackup(data, key);
            return (VaultKeyFile.Id(key), entries.Count(entry => !entry.IsDeleted));
        });

    public static VaultSession Restore(VaultStore store, string path, string shortKey, string name,
        byte[] bytes, string passphrase, string? localKey) =>
        Restore(name, bytes, passphrase, localKey, (data, key) => store.RestoreObjectBackup(path, shortKey, data, key));

    public static string RestoreInto(VaultSession session, string name, byte[] bytes, string passphrase, string? localKey) =>
        Restore(name, bytes, passphrase, localKey, session.ReplaceFromObjectBackup);

    private static T Restore<T>(string name, byte[] bytes, string passphrase, string? localKey, Func<byte[], byte[], T> restore)
    {
        var snapshot = ReadSnapshot(bytes, name);
        var dataKey = localKey is not null ? VaultKeyFile.Parse(localKey) : UnwrapKey(snapshot.Key, passphrase);
        try
        {
            var integrity = Authenticate(dataKey, name, snapshot.Data, snapshot.Key);
            if (!CryptographicOperations.FixedTimeEquals(integrity, snapshot.Integrity))
                throw new CredentialRejectedException("备份验证失败，请检查密钥或选择另一版本。");

            return restore(snapshot.Data, dataKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    private static Snapshot ReadSnapshot(byte[] bytes, string name)
    {
        if (bytes.Length is 0 or > MaxBytes)
            throw new InvalidDataException("对象存储备份大小不正确。");
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(bytes);
            if (snapshot is not { Version: Version, Data.Length: > 0, Integrity.Length: 32 } || snapshot.Name != name)
                throw new InvalidDataException("对象存储备份格式不正确。");
            return snapshot;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("对象存储备份无法读取。", ex);
        }
    }

    private static byte[] UnwrapKey(BackupKeyEnvelope? envelope, string passphrase)
    {
        if (envelope is null)
            throw new CredentialRejectedException("此备份仅含数据，请选择对应的 .kpkey 文件。");
        if (envelope is not { KeyId.Length: 12, Salt.Length: Argon2Id.SaltLength,
            Nonce.Length: VaultCipher.NonceLength, Ciphertext.Length: Argon2Id.HashLength, Tag.Length: VaultCipher.TagLength })
            throw new InvalidDataException("备份中的加密密钥格式不正确。");
        if (string.IsNullOrEmpty(passphrase) || passphrase.Length > 1024)
            throw new CredentialRejectedException("请输入备份口令。");

        var key = Argon2Id.Derive(passphrase, KdfProfile.Interactive, envelope.Salt);
        try
        {
            return VaultCipher.Decrypt(key, envelope.Nonce, envelope.Ciphertext, envelope.Tag, KeyAad(envelope.KeyId));
        }
        catch (CryptographicException)
        {
            throw new CredentialRejectedException("备份口令错误，或备份中的密钥已损坏。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] KeyAad(string keyId) => Encoding.UTF8.GetBytes("keep-password/object-backup/key/v1/" + keyId);

    private static byte[] Authenticate(byte[] dataKey, string name, byte[] data, BackupKeyEnvelope? key)
    {
        var macKey = HMACSHA256.HashData(dataKey, "keep-password/object-backup/auth/v1"u8);
        try
        {
            using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, macKey);
            mac.AppendData(Encoding.UTF8.GetBytes(name + "\n"));
            mac.AppendData(SHA256.HashData(data));
            mac.AppendData(JsonSerializer.SerializeToUtf8Bytes(key));
            return mac.GetHashAndReset();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(macKey);
        }
    }
}
