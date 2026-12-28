using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Services;

[SupportedOSPlatform("macos")]
internal sealed class MacDeviceGrant : IDisposable
{
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Sec = "/System/Library/Frameworks/Security.framework/Security";
    private static readonly nint Framework = NativeLibrary.Load(Sec);
    private static readonly nint Foundation = NativeLibrary.Load(CF);
    private static nint Key(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(Framework, name));
    private static nint True => Marshal.ReadIntPtr(NativeLibrary.GetExport(Foundation, "kCFBooleanTrue"));

    [DllImport(CF)] private static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keys, nint values);
    [DllImport(CF)] private static extern void CFDictionarySetValue(nint dict, nint key, nint value);
    [DllImport(CF)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CF)] private static extern nint CFDataCreate(nint allocator, byte[] data, nint length);
    [DllImport(CF)] private static extern nint CFDataGetLength(nint data);
    [DllImport(CF)] private static extern nint CFDataGetBytePtr(nint data);
    [DllImport(CF)] private static extern void CFRelease(nint obj);
    [DllImport(Sec)] private static extern nint SecAccessControlCreateWithFlags(nint allocator, nint protection, nuint flags, nint error);
    [DllImport(Sec)] private static extern int SecItemAdd(nint query, nint result);
    [DllImport(Sec)] private static extern int SecItemCopyMatching(nint query, out nint result);
    [DllImport(Sec)] private static extern int SecItemDelete(nint query);

    private readonly List<nint> _owned = [];
    private readonly nint _query;

    public MacDeviceGrant(string id)
    {
        try
        {
            _query = Own(CFDictionaryCreateMutable(0, 0, NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryKeyCallBacks"),
                NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryValueCallBacks")));
            Set("kSecClass", Key("kSecClassGenericPassword"));
            Set("kSecUseDataProtectionKeychain", True);
            Set("kSecAttrService", Own(CFStringCreateWithCString(0, "Keep Password Device Unlock", 0x08000100)));
            Set("kSecAttrAccount", Own(CFStringCreateWithCString(0, id, 0x08000100)));
        }
        catch { Dispose(); throw; }
    }

    private nint Own(nint value)
    {
        if (value == 0) throw new InvalidOperationException();
        _owned.Add(value);
        return value;
    }
    private void Set(string key, nint value) => CFDictionarySetValue(_query, Key(key), value);

    public void Remove()
    {
        var status = SecItemDelete(_query);
        if (status != -25300) TouchIdException.Check(status);
    }

    public void Add(byte[] grant)
    {
        // kSecAccessControlBiometryCurrentSet. No passcode-only fallback.
        Set("kSecAttrAccessControl", Own(SecAccessControlCreateWithFlags(0,
            Key("kSecAttrAccessibleWhenUnlockedThisDeviceOnly"), 1u << 3, 0)));
        Set("kSecValueData", Own(CFDataCreate(0, grant, grant.Length)));
        TouchIdException.Check(SecItemAdd(_query, 0));
    }

    public byte[] Read(bool enrolling = false, CancellationToken cancellation = default, string? unlockReason = null)
    {
        using var context = new MacTouchId();
        context.EnsureAvailable();
        var reason = enrolling ? "启用此 Mac 上的指纹解锁" : unlockReason ?? "解锁 Keep Password 保险库";
        context.Configure(Own(CFStringCreateWithCString(0, reason, 0x08000100)),
            Own(CFStringCreateWithCString(0, "", 0x08000100)));
        Set("kSecUseAuthenticationContext", context.Handle);
        Set("kSecReturnData", True);
        using var registration = cancellation.Register(context.Cancel);
        cancellation.ThrowIfCancellationRequested();
        TouchIdException.Check(SecItemCopyMatching(_query, out var data));
        if (CFDataGetLength(Own(data)) != 32) throw new InvalidOperationException();
        var grant = new byte[32];
        Marshal.Copy(CFDataGetBytePtr(data), grant, 0, grant.Length);
        return grant;
    }

    public void Dispose()
    {
        foreach (var ptr in _owned) CFRelease(ptr);
        _owned.Clear();
    }
}
