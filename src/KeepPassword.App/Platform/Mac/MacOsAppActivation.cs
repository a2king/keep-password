using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Platform.Mac;

[SupportedOSPlatform("macos")]
internal static class MacOsAppActivation
{
    // NSApplicationActivationPolicyAccessory keeps the status item and background
    // services running. Restore regular policy before bringing the main window forward.
    public static void SetDockVisible(bool visible)
    {
        var app = objc_msgSend(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        nint policy = visible ? 0 : 1;
        if (app != 0 && objc_msgSend(app, sel_registerName("activationPolicy")) != policy)
            SetActivationPolicy(app, sel_registerName("setActivationPolicy:"), policy);
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SetActivationPolicy(nint receiver, nint selector, nint policy);

    public static void Activate()
    {
        try
        {
            NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
            var app = objc_msgSend(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
            if (app != 0)
            {
                objc_msgSend_bool(app, sel_registerName("activateIgnoringOtherApps:"), true);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_getClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_msgSend(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_bool(nint receiver, nint selector, bool value);
}
