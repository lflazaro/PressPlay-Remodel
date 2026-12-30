using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Media;
using PressPlay.Views;
using PressPlay.Views.Dialogs;

namespace PressPlay;

public partial class App : Application
{
    private EditorSession? _session;
    private MainWindow? _window;
    private int _errors;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnError;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Rescue(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Background task", args.Exception);
            args.SetObserved();
        };

        var splash = new SplashWindow();
        splash.Show();
        // Lets the splash be drawn before the rest takes over the thread.
        Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

        var settings = AppSettings.Load();
        FFmpeg.Locate(settings.FfmpegFolder);
        _session = new EditorSession(settings);
        _window = new MainWindow(settings, _session);
        MainWindow = _window;
        _window.Revealed += async (_, _) =>
        {
            splash.Close();
            await StartAsync(e.Args, settings);
        };
        _window.Show();
    }

    private async Task StartAsync(string[] args, AppSettings settings)
    {
        var window = _window!;
        if (!FFmpeg.IsAvailable)
            window.AskForFFmpeg();
        var file = args.FirstOrDefault(a => !a.StartsWith('-'));
        bool isRecovered = file is null && window.OfferRecovery();
        if (file is not null && File.Exists(file))
            window.OpenFile(Path.GetFullPath(file));
        else if (!isRecovered)
            window.Welcome();

        // Nobody is waiting for these.
        await Task.Delay(4000);
        try
        {
            await Task.Run(() => PcmStore.TrimCache(AppPaths.Cache, (long)(settings.CacheLimitGigabytes * 1e9)));
            await EncoderCatalog.WarmUpAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Start-up chores: {ex.Message}");
        }
    }

    private void OnError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error", e.Exception);
        e.Handled = true;
        // One mistake can be survived; many in a row mean that something is really broken.
        if (++_errors > 12)
        {
            Rescue(null);
            Shutdown(1);
            return;
        }
        _session?.Notify($"Something went wrong: {e.Exception.Message}", NoticeKind.Error, "Technical log", () => Views.MainWindow.Reveal(Log.CurrentFile));
    }

    private void Rescue(Exception? error)
    {
        if (error is not null)
            Log.Error("The program is closing because of an error", error);
        try { _session?.EmergencySave(); }
        catch (Exception ex) { Log.Error("Emergency save", ex); }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows is shutting down: there may be no time for questions.
        Rescue(null);
        base.OnSessionEnding(e);
    }
}
