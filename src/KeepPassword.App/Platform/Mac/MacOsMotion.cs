using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Platform.Mac;

[SupportedOSPlatform("macos")]
internal static class MacOsMotion
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private static readonly nint SharedWorkspace = sel_registerName("sharedWorkspace");
    private static readonly nint ShouldReduceMotion = sel_registerName("accessibilityDisplayShouldReduceMotion");

    public static bool ReduceMotion
    {
        get
        {
            var workspace = objc_msgSend(objc_getClass("NSWorkspace"), SharedWorkspace);
            return workspace != 0 && GetBool(workspace, ShouldReduceMotion);
        }
    }

    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC)] private static extern nint objc_msgSend(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool GetBool(nint receiver, nint selector);
}
