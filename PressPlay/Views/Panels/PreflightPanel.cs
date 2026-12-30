using System.Windows;
using System.Windows.Controls;
using PressPlay.Audio;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Panels;

/// <summary>The check before airing.</summary>
public sealed class PreflightPanel : PanelBase
{
    private readonly StackPanel _list = new() { Margin = new Thickness(9, 0, 8, 14) };
    private readonly TextBlock _verdict = Ui.Text("", "Subtitle", wraps: true), _detail = Remark(""), _loudness = Remark("");
    private readonly ContentControl _sign = new() { Focusable = false, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Button _measure;
    private string _shown = "?";
    private CancellationTokenSource? _measuring;

    public PreflightPanel(EditorSession session, CommandSet commands) : base(session, commands, "Preflight check")
    {
        Above.Children.Add(new Plate { Kind = PlateKind.Screen, CornerRadius = new CornerRadius(4), Margin = new Thickness(9, 9, 9, 9), Padding = new Thickness(12, 9, 12, 10), Child = Ui.Columns("Auto,*", _sign, Ui.Column(1, _verdict, _detail)) });
        _measure = Ui.Button("Measure loudness", Measure, IconKind.Audio);
        Foot(Ui.Columns("*,Auto", _loudness.With(t => t.VerticalAlignment = VerticalAlignment.Center), _measure));
        _loudness.Text = "Exports are levelled for each destination.";
        Scroll.Content = _list;
    }

    protected override void Update()
    {
        var findings = Preflight.Check(Session.Editor, Session.Settings, DateTime.Now);
        int blockers = findings.Count(f => f.Severity == Severity.Blocker), warnings = findings.Count(f => f.Severity == Severity.Warning);
        var (icon, brush, verdict, detail) = Project.DurationFrames == 0 ? (IconKind.Info, Palette.TextFaint, "Nothing to check yet", "The timeline is empty.")
            : blockers > 0 ? (IconKind.Error, Palette.Bad, blockers == 1 ? "1 blocker" : $"{blockers} blockers", warnings == 0 ? "Everything else is fine." : warnings == 1 ? "And 1 warning." : $"And {warnings} warnings.")
            : warnings > 0 ? (IconKind.Warning, Palette.Warn, warnings == 1 ? "1 warning" : $"{warnings} warnings", "No blockers.")
            : (IconKind.Done, Palette.Good, "Ready to air", findings.Count == 0 ? "Everything is in order." : "Only a few suggestions.");
        _sign.Content = Ui.Icon(icon, 26, brush);
        (_verdict.Text, _detail.Text) = (verdict, detail);

        // Drawn again only if something is different, so that the list doesn't jump under the pointer.
        var key = string.Join("\n", findings.Select(f => $"{f.Severity}|{f.Title}|{f.Detail}|{f.Frame}"));
        if (key == _shown)
        {
            // The findings hold on to objects that undo may have replaced.
            for (int i = 0; i < findings.Count && i < _list.Children.Count; i++)
                ((FrameworkElement)_list.Children[i]).Tag = findings[i];
            return;
        }
        _shown = key;
        _list.Children.Clear();
        foreach (var finding in findings)
            _list.Children.Add(CardOf(finding));
    }

    private UIElement CardOf(Finding finding)
    {
        var brush = finding.Severity switch { Severity.Blocker => Palette.Bad, Severity.Warning => Palette.Warn, _ => Palette.TextSoft };
        var card = new Plate { Kind = PlateKind.Card, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 9), Margin = new Thickness(0, 0, 0, 4), Tag = finding };
        Finding Now() => (Finding)card.Tag;
        var title = Ui.Text(finding.Title, wraps: true);
        title.FontWeight = FontWeights.SemiBold;
        var buttons = Ui.Row(
            finding.Frame is { } frame ? Ui.Button(Time(frame), () => Go(Now()), IconKind.Play, "Quiet", "Go there") : finding.Clip is not null ? Ui.Button("Show the file", () => Go(Now()), IconKind.Media, "Quiet") : null,
            finding.Fix is not null ? Ui.Button(finding.FixName, () => Fix(Now())) : null);
        buttons.Visibility = buttons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var picture = Ui.Icon(finding.Icon, 18, brush, new Thickness(0, 1, 10, 0));
        picture.VerticalAlignment = VerticalAlignment.Top;
        card.Child = Ui.Columns("Auto,*", picture, Ui.Column(3, title, Remark(finding.Detail), buttons.Margin(0, 4, 0, 0)));
        return card;
    }

    private void Go(Finding finding)
    {
        if (finding.Frame is { } frame)
            GoTo(frame);
        if (finding.Item is { } item && Project.TrackOf(item) is not null)
            Session.Select(item);
        else if (finding is { Clip: { } clip, Frame: null })
        {
            Session.Select(null);
            ClipRequested?.Invoke(clip);
        }
    }

    /// <summary>The user wants to see a file in the media panel.</summary>
    public event Action<ProjectClip>? ClipRequested;

    private void Fix(Finding finding)
    {
        finding.Fix?.Invoke();
        Session.CommitEdit(finding.FixName ?? finding.Title);
        UpdateNow();
    }

    // ── Loudness ────────────────────────────────────────────────────────────

    private async void Measure()
    {
        if (_measuring is not null)
        {
            _measuring.Cancel();
            return;
        }
        if (Project.DurationFrames == 0)
            return;
        _measuring = new CancellationTokenSource();
        _measure.Content = "Stop";
        _loudness.Text = "Listening…";
        try
        {
            var result = await StoryLoudness.MeasureAsync(Project, Session.Sound, new Progress<double>(p => _loudness.Text = $"Listening… {p * 100:0} %"), _measuring.Token);
            _loudness.Text = Describe(result);
        }
        catch (OperationCanceledException)
        {
            _loudness.Text = "Stopped.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Loudness", ex);
            _loudness.Text = $"It couldn't be measured: {ex.Message}";
        }
        finally
        {
            _measuring = null;
            _measure.Content = "Measure the loudness";
        }
    }

    private static string Describe(LoudnessResult result)
    {
        if (double.IsNegativeInfinity(result.Integrated) || result.Integrated < -69)
            return "The story is silent.";
        double difference = result.Integrated + 23;
        var verdict = Math.Abs(difference) <= 1 ? "right for television" : difference > 0 ? $"{difference:0.0} dB over TV level" : $"{-difference:0.0} dB under TV level";
        var range = result.Range > 15 ? " Wide dynamic range." : "";
        return $"{Decibels.Lufs(result.Integrated)}, {verdict}. Peak {Decibels.Format(result.TruePeak)}.{range}";
    }
}
