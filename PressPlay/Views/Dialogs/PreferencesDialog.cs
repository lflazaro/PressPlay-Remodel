using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>How each person likes to work. Everything takes effect at once.</summary>
public sealed class PreferencesDialog : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly ListBox _pages = new() { Width = 176, Margin = new Thickness(10, 10, 10, 10) };
    private readonly ScrollViewer _page = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

    private AppSettings Settings => _session.Settings;

    public PreferencesDialog(EditorSession session)
    {
        _session = session;
        (Title, Width, Height, MinWidth, MinHeight, IsDialog, WindowStartupLocation) = ("Preferences", 800, 600, 700, 420, true, WindowStartupLocation.CenterOwner);
        foreach (var (name, icon, build) in new (string, IconKind, Func<UIElement>)[]
        {
            ("Editing", IconKind.Razor, EditingPage), ("New projects", IconKind.New, ProjectsPage), ("Playback", IconKind.Play, PlayingPage), ("Recording", IconKind.Voice, RecordingPage),
            ("Backups", IconKind.Shield, CopiesPage), ("FFmpeg", IconKind.Chip, FFmpegPage)
        })
        {
            var item = new ListBoxItem { Content = Ui.Row(Ui.Icon(icon, 17), Ui.Text(name)), Tag = build, Padding = new Thickness(10, 8, 10, 8) };
            AutomationProperties.SetName(item, name);
            _pages.Items.Add(item);
        }
        AutomationProperties.SetName(_pages, "Sections");
        _pages.SelectionChanged += (_, _) => ShowPage();
        Content = Dialogs.Page(Ui.Columns("Auto,*", new Plate { Kind = PlateKind.Well, CornerRadius = new CornerRadius(4), Margin = new Thickness(10, 10, 0, 10), Padding = new Thickness(3), Child = _pages }, _page), null, Ui.Button("Close", Close, style: "Primary").With(b => (b.IsCancel, b.IsDefault, b.MinWidth) = (true, true, 100)));
        _pages.SelectedIndex = 0;
        Closed += (_, _) => Settings.Save();
    }

    private void ShowPage()
    {
        if (_pages.SelectedItem is not ListBoxItem { Tag: Func<UIElement> build })
            return;
        _page.Content = new Border { Padding = new Thickness(26, 18, 26, 18), Child = build() };
        _page.ScrollToTop();
    }

    private static StackPanel Page(string title, params UIElement?[] rows) => Ui.Column(12, rows.Prepend(Ui.Text(title, "PanelTitle").Margin(0, 0, 0, 4)).ToArray());

    private static NumberBox Number(double value, double min, double max, double step, Action<double> set, string suffix, int decimals = 0)
    {
        var box = new NumberBox { Minimum = min, Maximum = max, Step = step, Decimals = decimals, Suffix = suffix, Value = value, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        box.Changing += set;
        return box;
    }

    private UIElement EditingPage() => Page("Editing",
        Dialogs.Field("Photo length", Number(Settings.StillSeconds, 0.2, 120, 0.5, v => Settings.StillSeconds = v, " s", 1)),
        Dialogs.Field("Graphic length", Number(Settings.GraphicSeconds, 0.5, 120, 0.5, v => Settings.GraphicSeconds = v, " s", 1), null),
        Dialogs.Field("Transition length", Number(Settings.TransitionSeconds, 0.04, 5, 0.1, v => Settings.TransitionSeconds = v, " s", 2)),
        Dialogs.Field("Timeline", Ui.Column(8,
            Ui.Check("Follow the playhead", Settings.FollowPlayhead, v => Settings.FollowPlayhead = v),
            Ui.Check("Audio scrubbing", Settings.ScrubWithSound, v => Settings.ScrubWithSound = v))));

    private UIElement ProjectsPage()
    {
        var sizes = FrameSize.Common.ToList();
        var size = sizes.FirstOrDefault(s => s.Width == Settings.DefaultWidth && s.Height == Settings.DefaultHeight);
        if (size is null) sizes.Add(size = new FrameSize(Settings.DefaultWidth, Settings.DefaultHeight, ""));
        var brand = Settings.Brand;
        var swatches = Ui.Row(new[] { brand.PrimaryColor, brand.AccentColor, brand.TextColor }.Select(c => (UIElement)new Border { Width = 30, Height = 20, CornerRadius = new CornerRadius(3), Background = Palette.Make(c), BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1), Child = new Border { Background = Bevel.Shine } }).ToArray());
        return Page("New projects",
            Dialogs.Field("Picture", Ui.Choice(sizes, size, s => s.Label, s => (Settings.DefaultWidth, Settings.DefaultHeight) = (s.Width, s.Height))),
            Dialogs.Field("Frame rate", Ui.Choice(FrameRates.Common.Append(Settings.DefaultFps).Distinct().Order(), Settings.DefaultFps, FrameRates.ToLabel, f => Settings.DefaultFps = f)),
            Dialogs.Field("Reporter", Ui.Field(Settings.Reporter, v => Settings.Reporter = v.Trim(), "Your name")),
            Dialogs.Field("Reading speed", Number(Settings.WordsPerMinute, 60, 320, 5, v => Settings.WordsPerMinute = v, " words/min"), null),
            Dialogs.Field("Station look", Ui.Column(8, Ui.Row(swatches, Ui.Text(brand.StationName.Length > 0 ? brand.StationName : "Unnamed", "Label")),
                Ui.Button("Copy from this project", () =>
                {
                    Settings.Brand = _session.Project.Brand.Clone();
                    ShowPage();
                }).With(b => b.HorizontalAlignment = HorizontalAlignment.Left)), "Set it in the Graphics panel"));
    }

    private UIElement PlayingPage()
    {
        var size = Ui.Text("Working it out…", "Label");
        size.VerticalAlignment = VerticalAlignment.Center;
        async void Measure()
        {
            long bytes = await Task.Run(() => SizeOf(AppPaths.Cache));
            size.Text = $"{ExportDialog.SizeText(bytes / 1e6)} in use";
        }
        Measure();
        var empty = Ui.Button("Clear", async () =>
        {
            size.Text = "Emptying it…";
            await Task.Run(() => PcmStore.TrimCache(AppPaths.Cache, 0));
            Measure();
        }, IconKind.Trash, tip: "Rebuilt when needed");
        var card = Ui.Text("Looking for it…", "Label", wraps: true);
        async void LookAtCard()
        {
            try
            {
                var encoders = (await EncoderCatalog.ListAsync()).Where(e => e.IsHardware).ToList();
                var works = await Task.WhenAll(encoders.Select(EncoderCatalog.WorksAsync));
                var usable = encoders.Where((_, i) => works[i]).ToList();
                card.Text = usable.Count == 0 ? "No hardware encoder" : string.Join("\n", usable.GroupBy(e => e.EngineLabel).Select(g => $"{g.Key}: {string.Join(", ", g.Select(e => e.CodecLabel))}"));
            }
            catch (Exception ex) when (ex is IOException or FFmpegException or System.ComponentModel.Win32Exception)
            {
                card.Text = "FFmpeg not found";
            }
        }
        LookAtCard();
        return Page("Playback",
            Dialogs.Field("Preview quality", Ui.Choice(Enum.GetValues<PreviewQuality>(), Settings.PreviewQuality, q => q switch { PreviewQuality.Automatic => "Automatic", PreviewQuality.Full => "Full", PreviewQuality.Half => "Half", _ => "A quarter" }, q => Settings.PreviewQuality = q), "Exports are always full quality"),
            Dialogs.Field("Proxies", Ui.Check("Use proxies for 4K and HEVC", Settings.UseProxies, v => Settings.UseProxies = v), "Exports use the originals"),
            Dialogs.Field("Cache", Ui.Column(8, Ui.Row(Number(Settings.CacheLimitGigabytes, 1, 2000, 1, v => Settings.CacheLimitGigabytes = v, " GB max"), size), empty.With(b => b.HorizontalAlignment = HorizontalAlignment.Left)), null),
            Dialogs.Field("Graphics card", card, null));
    }

    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private UIElement RecordingPage()
    {
        var microphones = Recording.VoiceRecorder.Microphones().ToList();
        var choices = microphones.Select(m => (Id: m.Id, m.Name)).Prepend((Id: "", Name: "Windows default")).ToList();
        return Page("Recording",
            Dialogs.Field("Microphone", Ui.Choice(choices, choices.FirstOrDefault(c => c.Id == Settings.Microphone, choices[0]), c => c.Name, c => Settings.Microphone = c.Id)),
            Dialogs.Field("Countdown", Number(Settings.CountdownSeconds, 0, 10, 1, v => Settings.CountdownSeconds = (int)v, " s"), null),
            Dialogs.Field("Folder", Ui.Column(8, Ui.Text(AppPaths.RecordingsFor(_session.FilePath, create: false), "Label", wraps: true), Ui.Button("Open folder", () => OpenFolder(AppPaths.RecordingsFor(_session.FilePath)), IconKind.Folder).With(b => b.HorizontalAlignment = HorizontalAlignment.Left)),
                null));
    }

    private UIElement CopiesPage() => Page("Backups",
        Dialogs.Field("Autosave", Ui.Check("Save a recovery copy", Settings.Autosave, v => Settings.Autosave = v), null),
        Dialogs.Field("Every", Number(Settings.AutosaveSeconds, 5, 3600, 5, v => Settings.AutosaveSeconds = v, " s")),
        Dialogs.Field("Versions kept", Number(Settings.KeptVersions, 0, 500, 5, v => Settings.KeptVersions = (int)v, " copies"), "One per save"),
        Dialogs.Field("", Ui.Button("Open folder", () => OpenFolder(AppPaths.Autosave), IconKind.Folder).With(b => b.HorizontalAlignment = HorizontalAlignment.Left)));

    private UIElement FFmpegPage()
    {
        var state = Ui.Text("", "Label", wraps: true);
        async void Tell()
        {
            state.Text = FFmpeg.FfmpegPath is { } path ? $"{await FFmpeg.VersionAsync()}\n{Path.GetDirectoryName(path)}" : "Not found";
            state.Foreground = FFmpeg.IsAvailable ? Palette.TextSoft : Palette.Warn;
        }
        Tell();
        return Page("FFmpeg",
            Ui.Text("Any recent build works; its encoders appear in the export window.", "Label", wraps: true),
            Dialogs.Field("In use", state),
            Dialogs.Field("", Ui.Wrap(8, Ui.Button("Choose folder…", () =>
            {
                var dialog = new OpenFolderDialog { Title = "Folder with ffmpeg.exe and ffprobe.exe" };
                if (dialog.ShowDialog(this) != true)
                    return;
                if (FFmpeg.TryUse(dialog.FolderName)) Settings.FfmpegFolder = dialog.FolderName;
                else Dialogs.Tell(this, "FFmpeg not found", "Choose the folder with ffmpeg.exe and ffprobe.exe.", IconKind.Warning);
                Tell();
            }, IconKind.Folder), Ui.Button("Auto detect", () =>
            {
                Settings.FfmpegFolder = "";
                FFmpeg.Locate();
                Tell();
            }, IconKind.Search), Ui.Button("Download page", () => Process.Start(new ProcessStartInfo(FFmpeg.DownloadPage) { UseShellExecute = true }), IconKind.Globe))));
    }

    private static void OpenFolder(string folder) => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
}
