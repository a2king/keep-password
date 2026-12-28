using System.Security.Cryptography;
using KeepPassword.Core.Autofill;
using KeepPassword.Core.Import;

namespace KeepPassword.Core.Vault;

public sealed partial class VaultSession
{
    internal byte[] CreateDeviceGrant(string shortKey)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            if (_shortWrap is null || _deviceQuick) throw new InvalidOperationException("请先设置本机短密钥。");
            if (!VerifyShortKey(shortKey)) throw new CredentialRejectedException("短密钥不正确。");
            return Crypto.Argon2Id.Derive(shortKey, _shortWrap.Profile, _shortWrap.Salt);
        }
    }

    public (int Active, int Archived, int Trashed, int Pending) InspectBackup(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 256 * 1024 * 1024) throw new InvalidDataException("备份超过 256 MB，无法在此检查。");
        var contents = new byte[checked((int)file.Length)];
        file.ReadExactly(contents);
        lock (_gate)
        {
            EnsureUnlocked();
            var (_, records, _) = VaultStore.DecodeObjectBackup(contents, _dataKey);
            var timestamps = records.ToDictionary(x => x.Id, x => x.UpdatedAt);
            return (records.Count(x => x.Active), records.Count(x => x.IsArchived), records.Count(x => x.InTrash),
                _entries.Count(x => !timestamps.TryGetValue(x.Id, out var stamp) || x.UpdatedAt > stamp));
        }
    }

    internal bool HasBackupRecords
    {
        get { lock (_gate) { EnsureUnlocked(); return _entries.Count != 0; } }
    }

    internal (byte[] Data, byte[] Key, int Count) CaptureObjectBackup(bool countEntries)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return (VaultStore.ExportEncryptedBackupBytes(_path), CopyDataKey(), countEntries ? AliveEntries(_entries).Count() : 0);
        }
    }

    internal string ReplaceFromObjectBackup(byte[] backup, byte[] sourceKey)
    {
        var (_, entries, labels) = VaultStore.DecodeObjectBackup(backup, sourceKey);
        lock (_gate)
        {
            EnsureUnlocked();
            var rollback = _path + $".before-restore-{Guid.NewGuid():N}.kpvault";
            VaultStore.WriteProtectedFile(rollback, VaultStore.ExportEncryptedBackupBytes(_path), overwrite: false);

            VaultStore.WriteFile(_path, Account, _kdf, _shortKey, _dataKey, entries, _recovery, labels,
                _passwordWrap, _keyFileSaved, _formatVersion);
            _entries.Clear();
            _entries.AddRange(entries);
            _labels.Spaces.Clear();
            _labels.Spaces.AddRange(labels.Spaces);
            _labels.Tags.Clear();
            _labels.Tags.AddRange(labels.Tags);
            AutofillIndexStore.Write(_path, AliveEntries(_entries).Select(entry => entry.Clone()).ToList());
            return rollback;
        }
    }

    private VaultStore.CipherDto? _passwordWrap;
    private bool _keyFileSaved;

    public bool UsesIndependentKey
    {
        get
        {
            lock (_gate)
            {
                EnsureUnlocked();
                return _formatVersion >= VaultStore.IndependentKeyVersion;
            }
        }
    }

    public bool HasMasterPassword
    {
        get
        {
            lock (_gate)
            {
                EnsureUnlocked();
                return _passwordWrap is not null;
            }
        }
    }

    public bool NeedsKeyFileSave
    {
        get
        {
            lock (_gate)
            {
                EnsureUnlocked();
                return _formatVersion >= VaultStore.IndependentKeyVersion && !_keyFileSaved;
            }
        }
    }

    public string EncryptionKeyId
    {
        get { lock (_gate) { EnsureUnlocked(); return VaultKeyFile.Id(_dataKey); } }
    }

    /// <summary>返回数据密钥副本，调用方负责清零。仅用于同步包裹/解密云端文件。</summary>
    public byte[] CopyDataKey()
    {
        lock (_gate)
        {
            EnsureUnlocked();
            return _dataKey.ToArray();
        }
    }

    public string PendingEncryptionKey
    {
        get
        {
            lock (_gate)
            {
                EnsureUnlocked();
                if (!NeedsKeyFileSave) throw new InvalidOperationException("密钥已保存，请使用你保管的密钥文件。");
                return VaultKeyFile.Encode(_dataKey);
            }
        }
    }

    /// <summary>
    /// 重新导出加密密钥：先验证本机短密钥（本地密钥保险库）或主密码（旧格式），再返回完整密钥文本。
    /// 用于丢了 .kpkey 但这台电脑还能解锁的情况。返回的是长期有效的明文密钥，调用方应立即写入文件并丢弃。
    /// </summary>
    public string RevealEncryptionKey(string credential)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            if (_formatVersion < VaultStore.IndependentKeyVersion)
                throw new InvalidOperationException("请先在设置中更换一次主密码，升级保险库并保存独立加密密钥。");
            if (_passwordWrap is null)
            {
                if (!VerifyShortKey(credential)) throw new CredentialRejectedException("短密钥不正确。");
            }
            else
            {
                if (string.IsNullOrEmpty(credential)) throw new CredentialRejectedException("主密码不正确。");
                VerifyMasterPassword(credential);
            }

            return VaultKeyFile.Encode(_dataKey);
        }
    }

    private void VerifyMasterPassword(string password)
    {
        byte[] derived;
        try { derived = VaultStore.UnwrapDataKey(password, _kdf, _passwordWrap, Account); }
        catch (CryptographicException) { throw new CredentialRejectedException("主密码不正确。"); }
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(derived, _dataKey))
                throw new CredentialRejectedException("主密码不正确。");
        }
        finally { CryptographicOperations.ZeroMemory(derived); }
    }

    public void VerifyEncryptionKey(string encryptionKey)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            if (_formatVersion < VaultStore.IndependentKeyVersion)
                throw new InvalidOperationException("请先在设置中更换一次主密码，升级保险库并保存独立加密密钥。");
            var entered = VaultKeyFile.Parse(encryptionKey);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(entered, _dataKey))
                    throw new CredentialRejectedException("此加密密钥与当前保险库不匹配。");
            }
            finally { CryptographicOperations.ZeroMemory(entered); }
        }
    }

    public void SaveEncryptionKeyFile(string path, string encryptionKey)
    {
        lock (_gate)
        {
            VerifyEncryptionKey(encryptionKey);
            EnsureExternalPath(path);
            if (!string.Equals(Path.GetExtension(path), ".kpkey", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("加密密钥文件请使用 .kpkey 扩展名。", nameof(path));
            if (File.Exists(path))
            {
                try { VerifyEncryptionKey(VaultKeyFile.Read(path)); }
                catch (Exception ex) when (ex is CredentialRejectedException or InvalidDataException)
                {
                    throw new IOException("这个位置已有其他文件或不同的密钥，请选择新的文件名。原文件已保留。", ex);
                }
            }
            else
            {
                var bytes = VaultKeyFile.Serialize(_dataKey);
                try { VaultStore.WriteProtectedFile(path, bytes, overwrite: false); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            // Only acknowledge after the user's file was written successfully. Cancellation or
            // write errors leave the setup pending, including across process restarts.
            VaultStore.UpdateKeyHeader(_path, _kdf, _passwordWrap, keyFileSaved: true);
            _keyFileSaved = true;
        }
    }

    /// <summary>密钥来自用户已有的密钥文件或其他已同步设备：不再提醒保存新的密钥文件。</summary>
    internal void MarkKeyFileSaved()
    {
        lock (_gate)
        {
            EnsureUnlocked();
            if (_keyFileSaved || _formatVersion < VaultStore.IndependentKeyVersion) return;
            VaultStore.UpdateKeyHeader(_path, _kdf, _passwordWrap, keyFileSaved: true);
            _keyFileSaved = true;
        }
    }

    public string ExportCsv(string encryptionKey)
    {
        lock (_gate)
        {
            VerifyEncryptionKey(encryptionKey);
            return CsvExporter.Export(_entries);
        }
    }

    public int RestoreBackup(string backupPath, string encryptionKey)
    {
        var entries = EncryptedBackup.ReadEntries(backupPath, encryptionKey);
        lock (_gate)
        {
            EnsureUnlocked();
            if (_formatVersion < VaultStore.IndependentKeyVersion)
                throw new InvalidOperationException("请先更换主密码，将当前保险库升级为独立加密密钥。");
            var previous = _entries.ToList();
            var spaces = _labels.Spaces.ToList();
            var tags = _labels.Tags.ToList();
            try
            {
                ReplaceAll(entries);
                Save();
                return _entries.Count;
            }
            catch
            {
                _entries.Clear();
                _entries.AddRange(previous);
                _labels.Spaces.Clear();
                _labels.Spaces.AddRange(spaces);
                _labels.Tags.Clear();
                _labels.Tags.AddRange(tags);
                throw;
            }
        }
    }

    public void EnsureExternalPath(string path)
    {
        var target = Path.GetFullPath(path);
        var vault = Path.GetFullPath(_path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(target, vault, comparison) || string.Equals(target, vault + ".quick", comparison)
            || string.Equals(target, vault + ".tmp", comparison))
            throw new ArgumentException("不能覆盖正在使用的保险库文件。", nameof(path));
    }
}
