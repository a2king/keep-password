using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Services;

internal sealed class TouchIdException(string message, bool systemSettings = false, bool cancelled = false)
    : Exception(message)
{
    internal bool SystemSettings { get; } = systemSettings;
    internal bool Cancelled { get; } = cancelled;

    internal static void Check(int status)
    {
        if (status == 0) return;
        throw status switch
        {
            -128 => new TouchIdException("已取消 Touch ID 验证。", cancelled: true),
            -34018 => new TouchIdException("此版本缺少系统钥匙串权限。请安装带有效开发签名和描述文件的 Mac 版本。"),
            -25293 => new TouchIdException("指纹验证未通过。请重试，或使用短密钥。"),
            -25300 => new TouchIdException("本机授权已失效。请用短密钥解锁，在设置中停用后重新启用 Touch ID。"),
            -25308 => new TouchIdException("系统暂时无法显示验证窗口。请先解锁 Mac 并返回应用。"),
            _ => new TouchIdException($"无法访问系统钥匙串（{status}）。请使用短密钥。")
        };
    }
}

// A fresh context for each read. The keychain's biometryCurrentSet ACL is the
// authority, not a successful capability check or a preference on disk.
[SupportedOSPlatform("macos")]
internal sealed class MacTouchId : IDisposable
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint receiver, nint selector);
    [DllImport(ObjC)] private static extern void objc_release(nint obj);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool CanEvaluate(nint context, nint selector, nint policy, out nint error);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SetString(nint context, nint selector, nint value);

    static MacTouchId() => NativeLibrary.Load("/System/Library/Frameworks/LocalAuthentication.framework/LocalAuthentication");

    internal nint Handle { get; } = objc_msgSend(objc_getClass("LAContext"), sel_registerName("new"));

    internal void EnsureAvailable()
    {
        if (Handle == 0) throw new TouchIdException("无法启动系统身份验证。");
        if (CanEvaluate(Handle, sel_registerName("canEvaluatePolicy:error:"), 1, out var error))
        {
            if (objc_msgSend(Handle, sel_registerName("biometryType")) == 1) return;
            throw new TouchIdException("这台 Mac 没有可用的 Touch ID。请使用短密钥。");
        }

        throw objc_msgSend(error, sel_registerName("code")) switch
        {
            -7 => new TouchIdException("请在「系统设置 → 触控 ID 与密码」中添加指纹，完成后返回此处重试。", true),
            -8 => new TouchIdException("Touch ID 暂时锁定。请用登录密码解锁 Mac 后重试。"),
            -5 => new TouchIdException("请先在系统设置中为当前 Mac 用户设置登录密码。", true),
            _ => new TouchIdException("Touch ID 不可用。请检查指纹传感器或带触控 ID 的妙控键盘。", true)
        };
    }

    internal void Configure(nint reason, nint empty)
    {
        SetString(Handle, sel_registerName("setLocalizedReason:"), reason);
        SetString(Handle, sel_registerName("setLocalizedFallbackTitle:"), empty);
    }

    internal void Cancel() => objc_msgSend(Handle, sel_registerName("invalidate"));

    public void Dispose()
    {
        if (Handle != 0) objc_release(Handle);
    }
}
