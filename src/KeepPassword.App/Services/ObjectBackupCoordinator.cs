using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Threading;
using KeepPassword.Core.Crypto;
using KeepPassword.Core.Sync;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Services;

internal sealed record ObjectBackupProfile(ObjectStorageConnection Connection, BackupKeyEnvelope? Key, bool Automatic,
    DateTimeOffset? LastSuccess = null, long SavedWriteTime = 0, long SavedLength = 0);

internal sealed class ObjectBackupCoordinator : IDisposable
{
    private static readonly byte[] ProfileAad = "keep-password/object-backup/profile/v1"u8.ToArray();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private VaultSession? _session;
    private CancellationTokenSource? _lifetime;
    private (long Time, long Length) _observed;
    private DateTimeOffset _readyAt;
    private int _failures;
    private PendingBackup? _pending;

    private sealed record PendingBackup(ObjectBackupVersion Version, byte[] Bytes, (long Time, long Length) Stamp);
    private sealed record EncryptedProfile(byte[] Nonce, byte[] Ciphertext, byte[] Tag);

    public ObjectBackupCoordinator() => _timer.Tick += OnTick;

    public event Action? Changed;
    public ObjectBackupProfile? Profile { get; private set; }
    public bool Busy { get; private set; }
    public string Status { get; private set; } = "";

    public void Attach(VaultSession session)
    {
        Detach();
        _session = session;
        _lifetime = new CancellationTokenSource();
        try
        {
            var path = ProfilePath(session);
            if (File.Exists(path))
            {
                if (new FileInfo(path).Length > 128 * 1024)
                    throw new InvalidDataException();
                var saved = File.ReadAllBytes(path);
                var plaintext = ProtectProfile(session, saved, encrypt: false);
                try
                {
                    Profile = JsonSerializer.Deserialize<ObjectBackupProfile>(plaintext)
                        ?? throw new InvalidDataException();
                    ObjectStorageClient.CheckConnection(Profile.Connection);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
        }
        catch (Exception ex) when (IsExpected(ex) || ex is JsonException)
        {
            Profile = null;
            Status = "无法读取对象存储配置，请重新配置。";
        }
        _timer.Start();
        Changed?.Invoke();
    }

    public void Save(ObjectBackupProfile profile)
    {
        var session = ActiveSession();
        if (Busy)
            throw new InvalidOperationException("备份正在进行，请稍后重试。");
        Persist(session, profile);
        Profile = profile;
        _observed = default;
        _readyAt = DateTimeOffset.UtcNow;
        _pending = null;
        _failures = 0;
        Status = profile.Automatic ? "已开启自动备份。" : "已保存对象存储配置。";
        Changed?.Invoke();
    }

    public async Task BackupAsync()
    {
        if (Busy || Profile is not { } profile)
            return;
        var session = ActiveSession();
        var lifetime = _lifetime!;
        var ct = lifetime.Token;
        Busy = true;
        Status = "正在备份…";
        Changed?.Invoke();
        try
        {
            var stamp = VaultStamp(session);
            if (_pending is not { } pending || pending.Stamp != stamp)
            {
                var version = ObjectBackupVersion.New(profile.Key is not null);
                var includeSummary = OperatingSystem.IsMacOS() && profile.Connection.Provider == ObjectStorageProvider.Oss;
                var (bytes, summary) = await Task.Run(() => ObjectBackup.CreateUpload(session, version.Name, profile.Key, includeSummary), ct);
                ct.ThrowIfCancellationRequested();
                pending = new PendingBackup(version with { Summary = summary }, bytes, stamp);
                _pending = pending;
            }
            await new ObjectStorageClient(profile.Connection).PutAsync(pending.Version, pending.Bytes, ct);
            ct.ThrowIfCancellationRequested();
            var completed = profile with { LastSuccess = DateTimeOffset.UtcNow, SavedWriteTime = stamp.Time, SavedLength = stamp.Length };
            Persist(session, completed);
            Profile = completed;
            _pending = null;
            _failures = 0;
            Status = "已完成对象存储备份。";
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            if (!ct.IsCancellationRequested)
            {
                _failures = Math.Min(_failures + 1, 6);
                var transient = ex is OperationCanceledException or IOException or HttpRequestException
                    { StatusCode: null or System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests or >= System.Net.HttpStatusCode.InternalServerError };
                _readyAt = transient ? DateTimeOffset.UtcNow.AddSeconds(5 * (1 << _failures)) : DateTimeOffset.MaxValue;
                Status = DescribeError(ex) + (transient && profile.Automatic ? " 等待自动重试。" : "");
            }
        }
        finally
        {
            if (ReferenceEquals(_lifetime, lifetime))
            {
                Busy = false;
                Changed?.Invoke();
            }
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (Busy || _session is not { IsUnlocked: true } session || Profile is not { Automatic: true } profile)
            return;

        try
        {
            var stamp = VaultStamp(session);
            if (stamp == (profile.SavedWriteTime, profile.SavedLength))
                return;
            if (OperatingSystem.IsMacOS() && profile.Connection.Provider == ObjectStorageProvider.Oss &&
                profile.LastSuccess is null && !session.HasBackupRecords)
            {
                const string empty = "首次自动备份已跳过空保险库。请先恢复历史版本或添加条目。";
                if (Status != empty) { Status = empty; Changed?.Invoke(); }
                return;
            }
            if (_observed != stamp)
            {
                _observed = stamp;
                _readyAt = DateTimeOffset.UtcNow.AddSeconds(3);
                return;
            }
            if (DateTimeOffset.UtcNow >= _readyAt)
                await BackupAsync();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            var status = DescribeError(ex);
            if (Status != status)
            {
                Status = status;
                Changed?.Invoke();
            }
        }
    }

    private VaultSession ActiveSession() => _session is { IsUnlocked: true } session
        ? session : throw new InvalidOperationException("请先解锁保险库。");

    private static (long Time, long Length) VaultStamp(VaultSession session)
    {
        var file = new FileInfo(session.VaultPath);
        return (file.LastWriteTimeUtc.Ticks, file.Length);
    }

    private static string ProfilePath(VaultSession session) => session.VaultPath + ".object-backup";

    private static void Persist(VaultSession session, ObjectBackupProfile profile)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(profile);
        try
        {
            VaultStore.WriteProtectedFile(ProfilePath(session), ProtectProfile(session, plaintext, encrypt: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] ProtectProfile(VaultSession session, byte[] bytes, bool encrypt)
    {
        if (OperatingSystem.IsWindows())
        {
            return encrypt
                ? ProtectedData.Protect(bytes, ProfileAad, DataProtectionScope.CurrentUser)
                : ProtectedData.Unprotect(bytes, ProfileAad, DataProtectionScope.CurrentUser);
        }

        var key = session.CopyDataKey();
        try
        {
            if (encrypt)
            {
                var (nonce, ciphertext, tag) = VaultCipher.Encrypt(key, bytes, ProfileAad);
                return JsonSerializer.SerializeToUtf8Bytes(new EncryptedProfile(nonce, ciphertext, tag));
            }
            var saved = JsonSerializer.Deserialize<EncryptedProfile>(bytes) ?? throw new InvalidDataException();
            return VaultCipher.Decrypt(key, saved.Nonce, saved.Ciphertext, saved.Tag, ProfileAad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static bool IsExpected(Exception ex) => ex is ArgumentException or InvalidOperationException or IOException
        or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or CredentialRejectedException
        or InvalidDataException or System.Xml.XmlException or CryptographicException;

    internal static string DescribeError(Exception ex) => ex switch
    {
        OperationCanceledException => "对象存储请求超时。",
        HttpRequestException { StatusCode: null } => "无法连接对象存储，请检查网络、证书和 Endpoint。",
        UnauthorizedAccessException or IOException => "无法读写本地保险库或备份配置。",
        System.Xml.XmlException => "无法读取对象存储返回的版本列表。",
        CryptographicException => "无法验证或保护备份。",
        _ => ex.Message
    };

    public void Detach()
    {
        _timer.Stop();
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _session = null;
        Profile = null;
        Busy = false;
        Status = "";
        _pending = null;
        _observed = default;
        _readyAt = default;
        _failures = 0;
        Changed?.Invoke();
    }

    public void Dispose() => Detach();
}
