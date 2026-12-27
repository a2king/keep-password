using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using KeepPassword.App.Services;

namespace KeepPassword.App.Tests;

public class AutoLockMonitorTests
{
    [AvaloniaFact]
    public void InputInEitherAppWindowRestartsIdleTimeout()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;

        var time = new TestTimeProvider();
        var locks = 0;
        using var monitor = new AutoLockMonitor(() => locks++, time, () => 3);
        var main = new Window();
        var search = new Window();
        try
        {
            main.Show();
            monitor.Start(main);

            time.Advance(TimeSpan.FromMinutes(2));
            main.MouseMove(new Point(20, 20), RawInputModifiers.None);
            time.Advance(TimeSpan.FromMinutes(2));
            monitor.CheckIdle();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, locks);

            search.Show(main);
            search.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
            time.Advance(TimeSpan.FromMinutes(2));
            monitor.CheckIdle();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, locks);

            search.Close();
            main.Hide();
            time.Advance(TimeSpan.FromMinutes(1));
            monitor.CheckIdle();
            monitor.CheckIdle();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, locks);
        }
        finally
        {
            search.Close();
            main.Close();
        }
    }

    [AvaloniaFact]
    public void MinimizingTheMainWindowLocksWithIdleTimeoutDisabled()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;

        var locks = 0;
        using var monitor = new AutoLockMonitor(() => locks++, new TestTimeProvider(), () => 0);
        var main = new Window();
        var other = new Window();
        try
        {
            main.Show();
            other.Show();
            monitor.Start(main);

            other.WindowState = WindowState.Minimized;
            main.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, locks);

            main.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, locks);

            monitor.Stop();
            main.WindowState = WindowState.Normal;
            main.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, locks);
        }
        finally
        {
            other.Close();
            main.Close();
        }
    }

    [AvaloniaFact]
    public void DisabledTimeoutAllowsInactivityAndRestartStartsFresh()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;

        var time = new TestTimeProvider();
        var locks = 0;
        var minutes = 0;
        using var monitor = new AutoLockMonitor(() => locks++, time, () => minutes);
        monitor.Start();
        time.Advance(TimeSpan.FromMinutes(10));
        monitor.CheckIdle();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, locks);

        monitor.Stop();
        minutes = 3;
        monitor.CheckIdle();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, locks);

        monitor.Start();
        time.Advance(TimeSpan.FromMinutes(3) - TimeSpan.FromMilliseconds(1));
        monitor.CheckIdle();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, locks);

        time.Advance(TimeSpan.FromMilliseconds(1));
        monitor.CheckIdle();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, locks);
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }
}
