using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

public sealed class AboutDialog : ChromeWindow
{
    /// <summary>What the program is made with, and under which licence.</summary>
    private static readonly (string Name, string For, string Licence)[] Parts =
    {
        ("FFmpeg", "reads and writes the media", "LGPL / GPL"),
        ("OpenCV and OpenCvSharp", "preview pictures and following faces", "Apache 2.0"),
        ("Skia and SkiaSharp", "graphics and compositing", "BSD, MIT"),
        ("NAudio", "speakers and microphone", "MIT"),
        ("SharpVectors", "drawings in SVG", "BSD"),
        ("QuestPDF", "documents in PDF", "Community licence"),
        ("ClosedXML", "spreadsheets", "MIT"),
        ("CommunityToolkit.Mvvm", "", "MIT")
    };

    public AboutDialog()
    {
        (Title, Width, SizeToContent, IsDialog, ResizeMode, WindowStartupLocation) = ("About PressPlay", 520, SizeToContent.Height, true, ResizeMode.NoResize, WindowStartupLocation.CenterOwner);
        var words = Ui.Column(0, SplashWindow.Wordmark(38), Ui.Text("Video editor for journalism", "Label"), Ui.Text($"Version {SplashWindow.Version}  ·  © 2025–{DateTime.Now.Year}", "Small", margin: new Thickness(0, 10, 0, 0)));
        words.VerticalAlignment = VerticalAlignment.Center;
        var parts = Ui.Column(3, Parts.Select(p => (UIElement)Ui.Columns("*,Auto", Ui.Text(p.For.Length > 0 ? $"{p.Name}: {p.For}" : p.Name, "Small"), Ui.Text(p.Licence, "Small"))).ToArray());
        var ffmpeg = Ui.Text("", "Small", wraps: true);
        var page = Ui.Column(18, Ui.Row(new LogoMark { Size = 104 }, words.With(w => w.Margin = new Thickness(18, 0, 0, 0))), Ui.Column(6, Ui.Text("Made with", "Label"), parts), ffmpeg);
        page.Margin = new Thickness(28, 16, 28, 20);
        Content = Dialogs.Page(page, null, Ui.Button("Website", () => Process.Start(new ProcessStartInfo(MainWindow.Website) { UseShellExecute = true }), IconKind.Globe), Ui.Button("Close", Close, style: "Primary").With(b => b.IsCancel = b.IsDefault = true));
        Loaded += async (_, _) =>
        {
            if (FFmpeg.FfmpegPath is not { } path)
            {
                ffmpeg.Text = "FFmpeg isn't installed.";
                return;
            }
            ffmpeg.Text = path;
            ffmpeg.Text = $"{await FFmpeg.VersionAsync()}\n{path}";
        };
    }
}
