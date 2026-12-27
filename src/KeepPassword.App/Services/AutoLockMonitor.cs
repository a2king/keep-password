using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Win32;

namespace KeepPassword.App.Services;

public sealed class AutoLockMonitor : IDisposable
{
    private readonly Action _lock;
    private readonly DispatcherTimer _timer;
    private readonly TimeProvider _timeProvider;
    private readonly Func<int> _getIdleMinutes;
    private Platform.Mac.MacOsAutoLock? _mac;
    private Window? _mainWindow;
    private IDisposable[] _inputSubscriptions = [];
    private long _lastActivity;
    private bool _started;
    private bool _locked;

    public AutoLockMonitor(Action @lock)
        : this(@lock, TimeProvider.System, () => DesktopPreferences.Current.IdleMinutes)
    {
    }

    internal AutoLockMonitor(Action @lock, TimeProvider timeProvider, Func<int> getIdleMinutes)
    {
        _lock = @lock;
        _timeProvider = timeProvider;
        _getIdleMinutes = getIdleMinutes;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => CheckIdle();
    }

    public void Start(Window? mainWindow = null)
    {
        if (_started || !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
        {
            return;
        }

        _started = true;
        _locked = false;
        _lastActivity = _timeProvider.GetTimestamp();
        _mainWindow = mainWindow;
        if (_mainWindow is not null)
        {
            _mainWindow.PropertyChanged += OnMainWindowChanged;
        }

        _inputSubscriptions =
        [
            WatchInput(InputElement.KeyDownEvent),
            WatchInput(InputElement.TextInputEvent),
            WatchInput(InputElement.PointerPressedEvent),
            WatchInput(InputElement.PointerMovedEvent),
            WatchInput(InputElement.PointerWheelChangedEvent)
        ];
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
        if (_mainWindow is not null)
        {
            _mainWindow.PropertyChanged -= OnMainWindowChanged;
            _mainWindow = null;
        }

        foreach (var subscription in _inputSubscriptions)
        {
            subscription.Dispose();
        }
        _inputSubscriptions = [];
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

    private void OnMainWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty && _mainWindow?.WindowState == WindowState.Minimized)
        {
            DispatchLock();
        }
    }

    private IDisposable WatchInput<TEventArgs>(RoutedEvent<TEventArgs> inputEvent)
        where TEventArgs : RoutedEventArgs
    {
        // Observe input across the app's top levels, including dialogs and popups.
        var route = inputEvent.RoutingStrategies.HasFlag(RoutingStrategies.Tunnel)
            ? RoutingStrategies.Tunnel
            : RoutingStrategies.Bubble;
        return inputEvent.AddClassHandler<TopLevel>((_, _) => _lastActivity = _timeProvider.GetTimestamp(),
            route, handledEventsToo: true);
    }

    internal void CheckIdle()
    {
        if (!_started)
        {
            return;
        }

        var minutes = _getIdleMinutes();
        if (minutes > 0 && _timeProvider.GetElapsedTime(_lastActivity) >= TimeSpan.FromMinutes(minutes))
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

    private void DispatchLock() => Dispatcher.UIThread.Post(() =>
    {
        if (!_started || _locked)
        {
            return;
        }

        _locked = true;
        _lock();
    });
}
