using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Platform.Mac;

/// <summary>读取 Mac 空闲时间，并在锁屏、休眠时通知调用方。</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOsAutoLock : IDisposable
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const uint CombinedSessionState = 0;
    private const uint AnyInputEvent = uint.MaxValue;

    private readonly Action _onLock;
    private readonly List<nint> _observers = [];
    private bool _disposed;

    public MacOsAutoLock(Action onLock)
    {
        _onLock = onLock;
        try
        {
            ObserveDistributed("com.apple.screenIsLocked");
            ObserveWorkspace("NSWorkspaceWillSleepNotification");
            ObserveWorkspace("NSWorkspaceScreensDidSleepNotification");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    public static TimeSpan ReadIdle()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return TimeSpan.Zero;
        }

        try
        {
            var seconds = CGEventSourceSecondsSinceLastEventType(CombinedSessionState, AnyInputEvent);
            return seconds < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(seconds);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return TimeSpan.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var observer in _observers)
        {
            try
            {
                RemoveObserver(observer);
            }
            catch (Exception)
            {
            }
        }

        _observers.Clear();
    }

    private void ObserveDistributed(string name) =>
        _observers.Add(AddObserver(
            objc_msgSend(objc_getClass("NSDistributedNotificationCenter"), sel_registerName("defaultCenter")),
            name));

    private void ObserveWorkspace(string name)
    {
        var workspace = objc_msgSend(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        var center = objc_msgSend(workspace, sel_registerName("notificationCenter"));
        _observers.Add(AddObserver(center, name));
    }

    private nint AddObserver(nint center, string name)
    {
        if (center == 0)
        {
            return 0;
        }

        var observer = CreateObserver();
        var notification = NSString(name);
        objc_msgSend_observer(center, sel_registerName("addObserver:selector:name:object:"),
            observer, sel_registerName("keepPasswordLock:"), notification, 0);
        return observer;
    }

    private static void RemoveObserver(nint observer)
    {
        if (observer == 0)
        {
            return;
        }

        var distributed = objc_msgSend(objc_getClass("NSDistributedNotificationCenter"), sel_registerName("defaultCenter"));
        objc_msgSend(distributed, sel_registerName("removeObserver:"), observer);
        var workspace = objc_msgSend(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        var center = objc_msgSend(workspace, sel_registerName("notificationCenter"));
        objc_msgSend(center, sel_registerName("removeObserver:"), observer);
    }

    private nint CreateObserver()
    {
        var cls = objc_allocateClassPair(objc_getClass("NSObject"), "KeepPasswordAutoLockObserver", 0);
        if (cls != 0)
        {
            class_addMethod(cls, sel_registerName("keepPasswordLock:"), LockCallback, "v@:@");
            objc_registerClassPair(cls);
        }
        else
        {
            cls = objc_getClass("KeepPasswordAutoLockObserver");
        }

        var observer = objc_msgSend(objc_msgSend(cls, sel_registerName("alloc")), sel_registerName("init"));
        lock (Gate)
        {
            Instances[observer] = this;
        }

        return observer;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<nint, MacOsAutoLock> Instances = [];
    private static readonly LockCallbackProc LockCallback = OnLockNotification;

    private static void OnLockNotification(nint self, nint selector, nint notification)
    {
        MacOsAutoLock? owner;
        lock (Gate)
        {
            Instances.TryGetValue(self, out owner);
        }

        owner?._onLock();
    }

    private static nint NSString(string value)
    {
        var text = objc_msgSend(objc_getClass("NSString"), sel_registerName("alloc"));
        return objc_msgSend_string(text, sel_registerName("initWithUTF8String:"), value);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LockCallbackProc(nint self, nint selector, nint notification);

    [DllImport(CoreGraphics)]
    private static extern double CGEventSourceSecondsSinceLastEventType(uint state, uint eventType);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_getClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint sel_registerName(string name);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_msgSend(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_msgSend(nint receiver, nint selector, nint arg);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_observer(nint receiver, nint selector, nint observer, nint selectorArg, nint name, nint obj);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint objc_msgSend_string(nint receiver, nint selector, string value);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern nint objc_allocateClassPair(nint superclass, string name, nint extraBytes);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern void objc_registerClassPair(nint cls);

    [DllImport("/usr/lib/libobjc.A.dylib")]
    private static extern bool class_addMethod(nint cls, nint name, LockCallbackProc imp, string types);
}
