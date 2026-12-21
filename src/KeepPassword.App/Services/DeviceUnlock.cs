using System.Security.Cryptography;
using System.Text;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Services;

internal static class DeviceUnlock
{
    public static bool Supported => OperatingSystem.IsMacOSVersionAtLeast(10, 15) || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public static string Label => OperatingSystem.IsMacOS() ? "Touch ID" : "Windows Hello";
    private static string Id(string vault) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(vault))));
    private static string Location(string vault) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KeepPassword", "DeviceUnlock", Id(vault) + ".device");
    public static bool Enabled(string vault) => Supported && File.Exists(Location(vault));

    public static void Remove(string vault)
    {
        if (OperatingSystem.IsMacOS())
        {
            using var keychain = new MacDeviceGrant(Id(vault));
            keychain.Remove();
        }
        File.Delete(Location(vault));
    }

    public static void Enable(VaultSession session, string key, nint handle)
    {
        var vault = session.VaultPath;
        var grant = session.CreateDeviceGrant(key);
        try
        {
            if (OperatingSystem.IsWindows() && WindowsConsent.Verify(handle))
            {
                if (!session.IsUnlocked) throw new InvalidOperationException();
                var blob = ProtectedData.Protect(grant, Convert.FromHexString(Id(vault)), DataProtectionScope.CurrentUser);
                VaultStore.WriteProtectedFile(Location(vault), blob);
            }
            else if (OperatingSystem.IsMacOS())
            {
                using var keychain = new MacDeviceGrant(Id(vault));
                keychain.Remove();
                keychain.Add(grant);
                try
                {
                    using var check = new MacDeviceGrant(Id(vault));
                    var verified = check.Read();
                    try { if (!CryptographicOperations.FixedTimeEquals(grant, verified) || !session.IsUnlocked) throw new InvalidOperationException(); }
                    finally { CryptographicOperations.ZeroMemory(verified); }
                    VaultStore.WriteProtectedFile(Location(vault), [1]);
                }
                catch { Remove(vault); throw; }
            }
            else throw new InvalidOperationException();
        }
        finally { CryptographicOperations.ZeroMemory(grant); }
    }

    public static VaultSession Open(VaultStore store, string vault, nint handle)
    {
        if (!Enabled(vault)) throw new InvalidOperationException();
        byte[] grant;
        if (OperatingSystem.IsWindows() && WindowsConsent.Verify(handle))
            grant = ProtectedData.Unprotect(File.ReadAllBytes(Location(vault)), Convert.FromHexString(Id(vault)), DataProtectionScope.CurrentUser);
        else if (OperatingSystem.IsMacOS())
        {
            using var keychain = new MacDeviceGrant(Id(vault));
            grant = keychain.Read();
        }
        else throw new InvalidOperationException();
        try { return store.OpenWithDeviceGrant(vault, grant); }
        finally { CryptographicOperations.ZeroMemory(grant); }
    }
}
