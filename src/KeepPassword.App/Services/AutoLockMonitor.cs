using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Threading;
using KeepPassword.Core.Autofill;
using Microsoft.Win32;

namespace KeepPassword.App.Services;

public sealed class AutoLockMonitor : IDisposable
{
    private readonly Action _lock;
    private readonly DispatcherTimer _timer;
    private Platform.Mac.MacOsAutoLock? _mac;
    private bool _started;
    private bool _locked;

    public AutoLockMonitor(Action @lock)
    {
        _lock = @lock;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => CheckIdle();
    }

    public void Start()
    {
        if (_started || !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
        {
            return;
        }

        _started = true;
        _locked = false;
        if (OperatingSystem.IsWindows())
        {
            SubscribeWindowsEvents();
        }
        else if (OperatingSystem.IsMacOS())
        {
            _mac = new Platform.Mac.MacOsAutoLock(OnMacSessionLock);
        }

        _timer.Start();
    }

    public void Stop()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        _timer.Stop();
        if (OperatingSystem.IsWindows())
        {
            UnsubscribeWindowsEvents();
        }

        if (OperatingSystem.IsMacOS())
        {
            _mac?.Dispose();
        }

        _mac = null;
    }

    private void OnMacSessionLock()
    {
        if (!_started)
        {
            return;
        }

        if (DesktopPreferences.Current.LockOnWorkstationLock || DesktopPreferences.Current.LockOnSuspend)
        {
            DispatchLock();
        }
    }

    [SupportedOSPlatform("windows")]
    private void SubscribeWindowsEvents()
    {
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerMode;
    }

    [SupportedOSPlatform("windows")]
    private void UnsubscribeWindowsEvents()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerMode;
    }

    public void Dispose() => Stop();

    private void CheckIdle()
    {
        if (!_started)
        {
            return;
        }

        var idle = OperatingSystem.IsMacOS() ? Platform.Mac.MacOsAutoLock.ReadIdle() : WindowsIdle.Read();
        var minutes = DesktopPreferences.Current.IdleMinutes;
        if (minutes > 0 && idle >= TimeSpan.FromMinutes(minutes))
        {
            DispatchLock();
        }
    }

    [SupportedOSPlatform("windows")]
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLogoff
            || (e.Reason == SessionSwitchReason.SessionLock && DesktopPreferences.Current.LockOnWorkstationLock))
        {
            DispatchLock();
        }
    }

    [SupportedOSPlatform("windows")]
    private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend && DesktopPreferences.Current.LockOnSuspend)
        {
            DispatchLock();
        }
    }

    private void DispatchLock()
    {
        if (_locked)
        {
            return;
        }

        _locked = true;
        Dispatcher.UIThread.Post(_lock);
    }

    private static class WindowsIdle
    {
        public static TimeSpan Read()
        {
            if (!OperatingSystem.IsWindows())
            {
                return TimeSpan.Zero;
            }

            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info))
            {
                return TimeSpan.Zero;
            }

            var idle = unchecked((uint)Environment.TickCount - info.dwTime);
            return TimeSpan.FromMilliseconds(idle);
        }

        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }
    }
}
