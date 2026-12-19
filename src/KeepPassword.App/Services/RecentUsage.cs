using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using KeepPassword.Core.Paths;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Services;

// Local MRU only. Never touch UpdatedAt, sync data, or the locked search index.
internal sealed class RecentUsage
{
    private const int Limit = 30;
    private static readonly ConditionalWeakTable<VaultSession, RecentUsage> Instances = new();
    private readonly string _file;
    private readonly List<(Guid Entry, Guid Account)> _items = [];

    internal static RecentUsage For(VaultSession session) => Instances.GetValue(session, s =>
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.VaultPath)));
        return new RecentUsage(Path.Combine(Path.GetDirectoryName(CacheDirectory.SettingsFile())!, "recent", hash));
    });

    internal RecentUsage(string file)
    {
        _file = file;
        try
        {
            if (!File.Exists(file)) return;
            foreach (var line in File.ReadLines(file).Take(Limit))
                if (line.Length == 64 && Guid.TryParseExact(line[..32], "N", out var entry)
                    && Guid.TryParseExact(line[32..], "N", out var account))
                    _items.Add((entry, account));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal (Guid Entry, Guid Account)[] Snapshot() => _items.ToArray();

    internal int Rank(Guid entry, Guid? account = null)
    {
        var index = _items.FindIndex(x => x.Entry == entry && (account is null || x.Account == account));
        return index < 0 ? int.MaxValue : index;
    }

    internal void Record(Guid entry, Guid? account)
    {
        if (entry == Guid.Empty) return;
        _items.Remove((entry, account ?? Guid.Empty));
        _items.Insert(0, (entry, account ?? Guid.Empty));
        if (_items.Count > Limit) _items.RemoveAt(Limit);
        Save();
    }

    internal void Clear()
    {
        _items.Clear();
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllLines(_file, _items.Select(x => $"{x.Entry:N}{x.Account:N}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
