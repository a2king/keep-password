using System.Diagnostics;
using Avalonia.Threading;
using Avalonia.Controls;

namespace KeepPassword.App.Views;

internal static class Tween
{
    public static async Task RunAsync(TimeSpan duration, Action<double> step, Func<double, double>? ease = null,
        CancellationToken cancellationToken = default, TopLevel? frameSource = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (duration <= TimeSpan.Zero)
        {
            step(1);
            return;
        }

        var done = new TaskCompletionSource();
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        // Some backends deliver frame callbacks at 30 Hz or suspend them when minimized.
        // Keep the timer as a fallback and coalesce signals that arrive together.
        var lastUpdate = double.NegativeInfinity;
        void Advance()
        {
            if (done.Task.IsCompleted) return;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var elapsed = clock.Elapsed.TotalMilliseconds;
                if (frameSource != null && elapsed < duration.TotalMilliseconds && elapsed - lastUpdate < 7) return;
                lastUpdate = elapsed;
                var t = Math.Min(1, elapsed / duration.TotalMilliseconds);
                step(ease is null ? t : ease(t));
                if (t >= 1)
                {
                    timer.Stop();
                    done.TrySetResult();
                }
            }
            catch (OperationCanceledException)
            {
                timer.Stop();
                done.TrySetCanceled(cancellationToken);
            }
            catch (Exception ex)
            {
                timer.Stop();
                done.TrySetException(ex);
            }
        }

        void OnFrame(TimeSpan _)
        {
            Advance();
            if (!done.Task.IsCompleted) frameSource?.RequestAnimationFrame(OnFrame);
        }

        timer.Tick += (_, _) => Advance();
        using var registration = cancellationToken.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (!done.Task.IsCompleted)
            {
                timer.Stop();
                done.TrySetCanceled(cancellationToken);
            }
        }));
        try
        {
            step(0);
            timer.Start();
            frameSource?.RequestAnimationFrame(OnFrame);
            await done.Task;
        }
        finally
        {
            timer.Stop();
        }
    }

    public static double CubicOut(double t) => 1 - Math.Pow(1 - t, 3);

    public static double BackOut(double t)
    {
        const double c1 = 1.70158;
        const double c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }
}
