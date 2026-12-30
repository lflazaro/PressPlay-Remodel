using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>Where a file comes from: what it says about itself, what doesn't fit, and a place to write down the answers.</summary>
public sealed class VerifyDialog : ChromeWindow
{
    private const int Pictures = 6;
    private readonly EditorSession _session;
    private readonly ProjectClip _clip;
    private readonly CancellationTokenSource _closed = new();
    private readonly List<OriginSign> _signs;
    private readonly int _pictureCount;
    private readonly TextBlock _hash = Ui.Text("Working it out…", "Small", wraps: true);
    private string? _sha;

    public VerifyDialog(EditorSession session, ProjectClip clip)
    {
        (_session, _clip) = (session, clip);
        (Title, Width, Height, MinWidth, MinHeight, IsDialog, WindowStartupLocation) = ("Verify file", 960, 720, 760, 480, true, WindowStartupLocation.CenterOwner);
        var info = clip.Info;
        _signs = Verification.SignsOf(info, DateTime.UtcNow);
        _pictureCount = info.HasVideo ? info.IsImage ? 1 : Pictures : 0;

        // ── What the file says ──
        var facts = Ui.Column(7,
            Fact("Recorded", info.CreationTimeUtc is { } created ? created.ToLocalTime().ToString("F") : null),
            Fact("Place", info.Location.Length > 0 ? info.Location : null, Verification.CoordinatesOf(info.Location) is { } at ? Ui.Button("Map", () => OpenMap(at), IconKind.Location, tip: "Opens OpenStreetMap in the browser") : null),
            Fact("Device", info.Device.Length > 0 ? info.Device : null),
            Fact("Software", info.Software.Length > 0 ? info.Software : null),
            Fact("Format", clip.TechnicalSummary + (info.Duration > 0 && !info.IsImage ? $" · {TimeCode.FormatShort(info.Duration)}" : "")),
            Fact("File", $"{ExportDialog.SizeText(info.FileSize / 1e6)}, written on {info.FileTimeUtc.ToLocalTime():g}"),
            Ui.Columns("92,*,Auto", Ui.Text("Fingerprint", "Label"), _hash.With(h => h.FontFamily = new FontFamily("Consolas")), Ui.Button(null, () =>
            {
                if (_sha is not null) _session.CopyText(_sha, "Copied");
            }, IconKind.Copy, "SmallTool", "Copy the SHA-256")).With(g => g.ToolTip = "Proves which file you received"));

        var signs = Ui.Column(8, _signs.Count == 0
            ? new UIElement[] { Ui.Text("Nothing unusual in the file. Check the content too.", "Label", wraps: true) }
            : _signs.Select(s => (UIElement)Ui.Card(Ui.Columns("Auto,*", Ui.Icon(s.IsWarning ? IconKind.Warning : IconKind.Done, 18, s.IsWarning ? Palette.Warn : Palette.Good, new Thickness(0, 1, 11, 0)).With(i => i.VerticalAlignment = VerticalAlignment.Top),
                Ui.Column(2, Ui.Text(s.Title, wraps: true).With(t => t.FontWeight = FontWeights.SemiBold), Ui.Text(s.Detail, "Small", wraps: true))))).ToArray());

        // ── What the journalist finds out ──
        var answers = Ui.Column(9,
            Answer("Recorded by, sent by", Ui.Field(clip.Source, v => clip.Source = v, "Name and contact")),
            Answer("What and where", Ui.Field(clip.Location, v => clip.Location = v, null)),
            Answer("Rights", Ui.Choice(Enum.GetValues<RightsStatus>(), clip.Rights, RundownNames.NameOf, v => clip.Rights = v)),
            Answer("Evidence", Ui.Field(clip.Notes, v => clip.Notes = v, "Calls, other footage, weather, shadows…", isParagraph: true).With(b => b.Height = 92)));

        var strip = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        for (int i = 0; i < _pictureCount; i++)
            strip.Children.Add(new Plate { Kind = PlateKind.Well, CornerRadius = new CornerRadius(3), Height = 88, Margin = new Thickness(i == 0 ? 0 : 4, 0, 0, 0), Padding = new Thickness(3, 3, 3, 4), Child = new Image { Stretch = Stretch.Uniform } });
        var search = _pictureCount == 0 ? null : Ui.Card(Ui.Columns("*,Auto", Ui.Column(2, Ui.Text("Reverse image search"), Ui.Text("For Google Lens, TinEye or Yandex", "Small", wraps: true)),
            Ui.Button("Save frames…", SavePictures, IconKind.FrameGrab).Margin(14, 0, 0, 0).With(b => b.VerticalAlignment = VerticalAlignment.Center)));

        var left = Ui.Column(16, Ui.Column(8, Ui.Text("File data", "Subtitle"), facts), Ui.Column(8, Ui.Text("Signs", "Subtitle"), signs));
        var right = Ui.Column(16, Ui.Column(8, Ui.Text("Your findings", "Subtitle"), answers), search);
        var name = Ui.Text(clip.DisplayName, "PanelTitle");
        name.ToolTip = clip.FilePath;
        var page = Ui.Column(14, name, _pictureCount > 0 ? strip : null, Ui.Columns("*,26,*", left, null, right));
        page.Margin = new Thickness(26, 12, 20, 18);
        Content = Dialogs.Page(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }, null,
            Ui.Button("Copy report", () => _session.CopyText(Verification.Report(clip, _signs, _sha, DateTime.Now), "Copied"), IconKind.Copy), Ui.Button("Close", Close, style: "Primary").With(b => b.IsCancel = b.IsDefault = true));
        Loaded += (_, _) =>
        {
            FillPictures(strip);
            FillHash();
        };
        Closed += (_, _) =>
        {
            _closed.Cancel();
            session.Commit("Details of the file");
        };
    }

    private static UIElement Fact(string name, string? value, UIElement? action = null) =>
        Ui.Columns("92,*,Auto", Ui.Text(name, "Label"), Ui.Text(value ?? "It doesn't say", value is null ? "Small" : null, wraps: true), action);

    private static UIElement Answer(string question, FrameworkElement control)
    {
        System.Windows.Automation.AutomationProperties.SetName(control, question);
        return Ui.Column(3, Ui.Text(question, "Label"), control);
    }

    private static void OpenMap((double Latitude, double Longitude) at)
    {
        string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
        Process.Start(new ProcessStartInfo($"https://www.openstreetmap.org/?mlat={N(at.Latitude)}&mlon={N(at.Longitude)}#map=16/{N(at.Latitude)}/{N(at.Longitude)}") { UseShellExecute = true });
    }

    private double TimeOf(int i) => _pictureCount == 1 ? 0 : _clip.Info.Duration * (i + 0.5) / _pictureCount;

    private async void FillPictures(Panel strip)
    {
        var shown = new Progress<(int Number, BitmapSource Picture)>(p => ((Image)((Border)strip.Children[p.Number]).Child).Source = p.Picture);
        await Task.Run(() => ReadPictures(480, (n, picture) => ((IProgress<(int, BitmapSource)>)shown).Report((n, picture))));
    }

    private void ReadPictures(int maxWidth, Action<int, BitmapSource> use)
    {
        try
        {
            int n = 0;
            foreach (var picture in ClipPictures.Read(_clip.FilePath, _clip.Info, Enumerable.Range(0, _pictureCount).Select(TimeOf), maxWidth))
            {
                using (picture)
                    if (picture is not null) use(n, ThumbnailService.ToBitmap(picture));
                n++;
                if (_closed.IsCancellationRequested)
                    return;
            }
        }
        catch (Exception ex) when (ex is IOException or FFmpegException or InvalidOperationException or OpenCvSharp.OpenCVException)
        {
            Log.Warn($"Pictures of {_clip.FileName}", ex);
        }
    }

    private async void FillHash()
    {
        try
        {
            _sha = await MediaProbe.Sha256Async(_clip.FilePath, _closed.Token);
            _hash.Text = _sha;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _hash.Text = ex.Message;
        }
    }

    private async void SavePictures()
    {
        var dialog = new OpenFolderDialog { Title = "Folder for the pictures" };
        if (Directory.Exists(_session.Settings.LastExportFolder)) dialog.InitialDirectory = _session.Settings.LastExportFolder;
        if (dialog.ShowDialog(this) != true)
            return;
        var folder = dialog.FolderName;
        var name = MainWindow.SafeName(Path.GetFileNameWithoutExtension(_clip.FileName));
        try
        {
            var files = await Task.Run(() => SavePictures(folder, name));
            if (files.Count > 0) MainWindow.Reveal(files[0]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Tell(this, "Can't save there", ex.Message, IconKind.Warning);
        }
    }

    internal List<string> SavePictures(string folder, string name)
    {
        var files = new List<string>();
        ReadPictures(int.MaxValue, (n, picture) =>
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 94 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            var file = Path.Combine(folder, _pictureCount == 1 ? $"{name} - picture.jpg" : $"{name} - picture {n + 1}.jpg");
            using var stream = File.Create(file);
            encoder.Save(stream);
            files.Add(file);
        });
        return files;
    }
}
