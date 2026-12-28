using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KeepPassword.Core.Crypto;

namespace KeepPassword.Core.Vault;

public sealed partial class VaultStore
{
    public bool UsesIndependentKey(string path)
    {
        var version = ReadEnvelope(path).Version;
        return version is IndependentKeyVersion or FormatVersion;
    }

    private static byte[] PayloadAad(string account, int version) => version switch
    {
        LegacyPasswordVersion => VaultCipher.AssociatedData(account),
        IndependentKeyVersion => Encoding.UTF8.GetBytes("keep-password/payload/v2|" + account),
        _ => Encoding.UTF8.GetBytes("keep-password/payload/v3|" + account)
    };

    private static byte[] PasswordWrapAad(string account) =>
        Encoding.UTF8.GetBytes("keep-password/password-wrap/v2|" + account);

    internal static CipherDto WrapDataKey(string password, KdfMaterial kdf, byte[] dataKey, string account)
    {
        var wrappingKey = Argon2Id.Derive(password, kdf.Profile, kdf.Salt);
        try
        {
            return CipherDto.From(VaultCipher.Encrypt(wrappingKey, dataKey, PasswordWrapAad(account)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrappingKey);
        }
    }

    internal static byte[] UnwrapDataKey(string password, KdfMaterial kdf, CipherDto? wrap, string account)
    {
        var wrappingKey = Argon2Id.Derive(password, kdf.Profile, kdf.Salt);
        if (wrap is null) // Legacy v1 vault, upgraded explicitly when changing its master password.
        {
            return wrappingKey;
        }
        try
        {
            return Unwrap(wrappingKey, wrap, PasswordWrapAad(account));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrappingKey);
        }
    }

    internal static void UpdateKeyHeader(string path, KdfMaterial kdf, CipherDto? passwordWrap, bool keyFileSaved)
    {
        var envelope = ReadEnvelope(path);
        if (envelope.Version is not (IndependentKeyVersion or FormatVersion))
        {
            throw new InvalidDataException("请先升级保险库密钥格式。");
        }

        if (envelope.Version == IndependentKeyVersion)
        {
            ValidatePasswordWrap(passwordWrap);
        }
        else if (passwordWrap is not null)
        {
            throw new InvalidDataException("本地密钥保险库不能写入主密码保护层。");
        }

        envelope.Kdf = KdfDto.From(kdf);
        envelope.PasswordWrap = passwordWrap;
        envelope.KeyFileSaved = keyFileSaved;
        // The payload, nonce and authentication tag are deliberately preserved byte-for-byte.
        WriteEnvelope(path, envelope);
    }

    private static void WriteEnvelope(string path, EnvelopeDto envelope, bool overwrite = true) =>
        WriteProtectedFile(path, JsonSerializer.SerializeToUtf8Bytes(envelope, EnvelopeOptions), overwrite);

    internal static void WriteProtectedFile(string path, byte[] bytes, bool overwrite = true)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough))
            {
                FileProtection.RestrictToCurrentUser(temp);
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite);
        }
        finally
        {
            TryDeleteFile(temp);
        }
    }

    private static void ValidatePasswordWrap(CipherDto? wrap)
    {
        if (wrap is null || wrap.Algorithm != "aes-256-gcm")
        {
            throw new InvalidDataException("保险库密钥保护信息已损坏。");
        }
        RequireDecodedLength(wrap.Nonce, VaultCipher.NonceLength);
        RequireDecodedLength(wrap.Tag, VaultCipher.TagLength);
        RequireDecodedLength(wrap.Ciphertext, Argon2Id.HashLength);
    }

    internal static IReadOnlyList<VaultEntry> ReadEntriesWithKey(string path, string encryptionKey)
    {
        var envelope = ReadEnvelope(path, allowBackup: true);
        RequireIndependentKey(envelope);
        var dataKey = VaultKeyFile.Parse(encryptionKey);
        try
        {
            return DecryptPayload(envelope.Account, dataKey, envelope.Cipher!, envelope.Version).Entries;
        }
        catch (CryptographicException)
        {
            throw new CredentialRejectedException("加密密钥不匹配，或备份文件已损坏。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    /// <summary>用当前会话数据密钥解密另一份同密钥保险库字节（云同步合并用）。</summary>
    public static IReadOnlyList<VaultEntry> ReadEntriesWithDataKey(byte[] fileBytes, byte[] dataKey) =>
        ReadSyncPayload(fileBytes, dataKey).Entries;

    internal static (IReadOnlyList<VaultEntry> Entries, VaultLabels? Labels) ReadSyncPayload(byte[] fileBytes, byte[] dataKey)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);
        ArgumentNullException.ThrowIfNull(dataKey);
        EnvelopeDto envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EnvelopeDto>(fileBytes, EnvelopeOptions)
                ?? throw new InvalidDataException("保险库文件无法读取。");
            if (envelope.Format == "keep-password-backup")
            {
                ValidateBackupEnvelope(envelope);
            }
            else
            {
                ValidateEnvelope(envelope);
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new InvalidDataException("保险库文件无法读取。", ex);
        }

        RequireIndependentKey(envelope);
        try
        {
            var (entries, labels) = DecryptPayload(envelope.Account, dataKey, envelope.Cipher!, envelope.Version);
            return (entries, OperatingSystem.IsMacOS() ? labels : null);
        }
        catch (CryptographicException)
        {
            throw new CredentialRejectedException("加密密钥不匹配，或云端保险库已损坏。");
        }
    }

    internal static void ExportEncryptedBackup(string vaultPath, string destination) =>
        WriteProtectedFile(destination, ExportEncryptedBackupBytes(vaultPath));

    internal static byte[] ExportEncryptedBackupBytes(string vaultPath)
    {
        var source = ReadEnvelope(vaultPath);
        RequireIndependentKey(source);
        // A portable backup contains no password-wrapped data key or quick-unlock material.
        // Knowing a past master password alone cannot unlock an exported backup.
        var backupVersion = source.Version >= FormatVersion ? FormatVersion : IndependentKeyVersion;
        return JsonSerializer.SerializeToUtf8Bytes(new EnvelopeDto
        {
            Version = backupVersion,
            Format = "keep-password-backup",
            Account = source.Account,
            Cipher = source.Cipher
        }, EnvelopeOptions);
    }

    internal VaultSession RestoreObjectBackup(string path, string shortKey, byte[] backup, byte[] dataKey)
    {
        if (string.IsNullOrEmpty(shortKey))
            throw new ArgumentException("请填写短密钥。", nameof(shortKey));
        if (File.Exists(path))
            throw new InvalidOperationException("目标位置已有保险库，请选择空目录。");

        var (account, entries, labels) = DecodeObjectBackup(backup, dataKey);
        return CreateLocalSession(path, shortKey, account, dataKey.ToArray(), entries, labels, true);
    }

    internal static (string Account, List<VaultEntry> Entries, VaultLabels Labels) DecodeObjectBackup(byte[] backup, byte[] dataKey)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<EnvelopeDto>(backup, EnvelopeOptions);
            if (envelope is not { Format: "keep-password-backup" })
                throw new InvalidDataException("加密备份文件格式不正确。");
            ValidateBackupEnvelope(envelope);
            var (entries, labels) = DecryptPayload(envelope.Account, dataKey, envelope.Cipher!, envelope.Version);
            return (envelope.Account, entries, labels);
        }
        catch (CryptographicException)
        {
            throw new CredentialRejectedException("加密密钥不匹配，或备份文件已损坏。");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentNullException)
        {
            throw new InvalidDataException("加密备份文件无法读取。", ex);
        }
    }

    private static void ValidateBackupEnvelope(EnvelopeDto envelope)
    {
        if (envelope.Version is not (IndependentKeyVersion or FormatVersion)
            || envelope.Account is null || envelope.Account.Length > 256 || envelope.PasswordWrap is not null
            || envelope.Kdf is not null || envelope.ShortKey is not null || envelope.Recovery is not null
            || envelope.Cipher is not { Algorithm: "aes-256-gcm" } cipher)
            throw new InvalidDataException("加密备份文件格式不正确。");
        RequireDecodedLength(cipher.Nonce, VaultCipher.NonceLength);
        RequireDecodedLength(cipher.Tag, VaultCipher.TagLength);
        if (Convert.FromBase64String(cipher.Ciphertext).Length is 0 or > 16 * 1024 * 1024)
            throw new InvalidDataException("加密备份文件内容不正确。");
    }

    public VaultSession RecoverWithKey(string path, string encryptionKey, string newMasterPassword)
    {
        if (string.IsNullOrEmpty(newMasterPassword))
        {
            throw new ArgumentException("请填写新的主密码。", nameof(newMasterPassword));
        }

        var envelope = ReadEnvelope(path);
        if (envelope.Version >= FormatVersion && envelope.PasswordWrap is null)
        {
            throw new InvalidOperationException("此保险库无主密码。请改用加密密钥重置短密钥。");
        }

        RequireIndependentKey(envelope);
        var dataKey = VaultKeyFile.Parse(encryptionKey);
        var handedOff = false;
        try
        {
            var (entries, labels) = DecryptPayload(envelope.Account, dataKey, envelope.Cipher!, envelope.Version);
            var kdf = new KdfMaterial(Profile, RandomNumberGenerator.GetBytes(Argon2Id.SaltLength));
            var passwordWrap = WrapDataKey(newMasterPassword, kdf, dataKey, envelope.Account);
            UpdateKeyHeader(path, kdf, passwordWrap, envelope.KeyFileSaved);
            DeleteQuickUnlock(path);
            var session = new VaultSession(path, envelope.Account, kdf, envelope.ShortKey!.ToMaterial(), dataKey,
                entries, labels: labels, passwordWrap: passwordWrap, keyFileSaved: envelope.KeyFileSaved,
                formatVersion: envelope.Version);
            handedOff = true;
            return session;
        }
        catch (CryptographicException)
        {
            throw new CredentialRejectedException("加密密钥不匹配，或保险库文件已损坏。");
        }
        finally
        {
            if (!handedOff)
            {
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }
    }

    private static void RequireIndependentKey(EnvelopeDto envelope)
    {
        if (envelope.Version is not (IndependentKeyVersion or FormatVersion))
        {
            throw new InvalidOperationException("这是旧版保险库。请先打开原保险库，在设置中更换主密码并保存加密密钥，再重新导出备份。");
        }
    }
}
