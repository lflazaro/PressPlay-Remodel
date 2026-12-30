using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace PressPlay.Tests;

/// <summary>Runs something on a thread like the one of the windows, with its messages going round.</summary>
internal static class Sta
{
    public static void Run(Action action) => Run(() =>
    {
        action();
        return Task.CompletedTask;
    });

    public static void Run(Func<Task> action)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await action();
                }
                catch (Exception ex)
                {
                    error = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "It never ended.");
        error?.Throw();
    }

    /// <summary>Waits for something without stopping the thread.</summary>
    public static async Task Until(Func<bool> condition, string what, double seconds = 20)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed.TotalSeconds < seconds, $"Still waiting: {what}");
            await Task.Delay(10);
        }
    }
}
