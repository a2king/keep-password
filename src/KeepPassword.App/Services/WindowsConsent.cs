using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Services;

// Desktop WinRT interop. Bind the system consent dialog to the foreground vault window.
[SupportedOSPlatform("windows")]
internal static class WindowsConsent
{
    [DllImport("combase.dll")] private static extern int RoInitialize(int initialization);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString(string value, int length, out nint handle);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    private delegate int Request(nint self, nint window, nint message, in Guid iid, out nint operation);
    private delegate int Read(nint self, out int value);
    private delegate int Cancel(nint self);
    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));
    private static nint Text(string value)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(value, value.Length, out var result));
        return result;
    }

    internal static bool Verify(nint window)
    {
        if (window == 0) return false;
        Marshal.ThrowExceptionForHR(RoInitialize(1));
        nint name = 0, prompt = 0, factory = 0, operation = 0, info = 0;
        try
        {
            name = Text("Windows.Security.Credentials.UI.UserConsentVerifier");
            prompt = Text("验证身份以使用 Keep Password 设备解锁");
            var interop = new Guid("39e050c3-4e74-441a-8dc0-b81104df949c");
            var asyncResult = new Guid("fd596ffd-2318-558f-9dbe-d21df43764a5");
            var asyncInfo = new Guid("00000036-0000-0000-c000-000000000046");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, interop, out factory));
            Marshal.ThrowExceptionForHR(Method<Request>(factory, 6)(factory, window, prompt, asyncResult, out operation));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(operation, ref asyncInfo, out info));
            var getStatus = Method<Read>(info, 7);
            var deadline = Environment.TickCount64 + 90000;
            while (Environment.TickCount64 < deadline)
            {
                if (getStatus(info, out int status) != 0) return false;
                if (status != 0) return status == 1 && Method<Read>(operation, 8)(operation, out int result) == 0 && result == 0;
                Thread.Sleep(60);
            }
            Method<Cancel>(info, 9)(info);
            return false;
        }
        finally
        {
            if (info != 0) Marshal.Release(info);
            if (operation != 0) Marshal.Release(operation);
            if (factory != 0) Marshal.Release(factory);
            WindowsDeleteString(name);
            WindowsDeleteString(prompt);
            RoUninitialize();
        }
    }
}
