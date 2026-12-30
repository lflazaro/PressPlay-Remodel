using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>
/// Teleprompter with the text of the rundown or any other. It can cover the second monitor, turn the letters for a
/// glass, and be driven with the keyboard or with the remote control used for slides.
/// </summary>
public sealed class TeleprompterWindow : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly Prompter _prompter = new();
    private readonly Border _bar;
    private readonly TextBlock _time = Ui.Text("", "Figures"), _empty = Ui.Text("", "Label", wraps: true);
    private readonly NumberBox _pace, _size;
    private readonly Button _play, _screen;
    private readonly System.Windows.Controls.Primitives.ToggleButton _mirror;
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private WindowState _before;
    private Rect _boundsBefore;
    private bool _isCovering;

    /// <summary>A text from elsewhere instead of the one in the rundown.</summary>
    private string? _ownText;

    private AppSettings Settings => _session.Settings;

    public TeleprompterWindow(EditorSession session)
    {
        _session = session;
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, Background) = ("Teleprompter", 1000, 640, 680, 340, WindowStartupLocation.CenterOwner, Brushes.Black);
        (_prompter.TextSize, _prompter.IsMirrored, _prompter.WordsPerMinute) = (Settings.TeleprompterSize, Settings.TeleprompterMirrored, session.Project.Story.WordsPerMinute);

        _play = Ui.Button("Start", Toggle, IconKind.Play, "Primary", "Start or stop  (Space)");
        _play.MinWidth = 96;
        _pace = new NumberBox { Minimum = 60, Maximum = 320, Step = 5, Suffix = " words/min", Value = _prompter.WordsPerMinute, Width = 122, ToolTip = "Speed  (↑ and ↓)" };
        _pace.Changing += v => _prompter.WordsPerMinute = v;
        _size = new NumberBox { Minimum = 18, Maximum = 160, Step = 2, Value = _prompter.TextSize, Width = 56, ToolTip = "Text size  (+ and −)" };
        _size.Changing += v => Settings.TeleprompterSize = _prompter.TextSize = v;
        _mirror = Ui.Toggle(IconKind.Flip, "Mirror  (M)", Settings.TeleprompterMirrored, Mirror, "ToolToggle");
        _screen = Ui.Button(null, ToggleCover, IconKind.Fullscreen, "Tool", "Full screen  (F11)");
        var more = Ui.Button(null, ShowTexts, IconKind.Menu, "Tool", "Open text");
        _time.VerticalAlignment = VerticalAlignment.Center;
        foreach (var button in new FrameworkElement[] { _play, _mirror, _screen, more }) button.Focusable = false;

        FrameworkElement Named(string name, FrameworkElement control) => Ui.Row(Ui.Icon(name == "Size" ? IconKind.Text : IconKind.Speed, 16), control);
        _bar = new Plate
        {
            Kind = PlateKind.Bar, Padding = new Thickness(14, 9, 14, 10), VerticalAlignment = VerticalAlignment.Bottom,
            Child = Ui.Columns("Auto,Auto,*,Auto", Ui.Row(_play, Tool(IconKind.PreviousCut, "Previous part  (←)", () => _prompter.GoToPart(-1)), Tool(IconKind.NextCut, "Next part  (→)", () => _prompter.GoToPart(1))),
                _time.Margin(14, 0, 14, 0), null, Ui.Row(Named("Speed", _pace), Named("Size", _size).Margin(8, 0, 0, 0), _mirror.Margin(4, 0, 0, 0), more, _screen))
        };
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.MaxWidth = 420;
        _empty.TextAlignment = TextAlignment.Center;
        Content = new Grid { Background = Brushes.Black, Children = { _prompter, _empty, _bar } };

        _prompter.RunningChanged += () =>
        {
            _play.Content = _prompter.IsRunning ? "Stop" : "Start";
            Look.SetIcon(_play, _prompter.IsRunning ? IconKind.Pause : IconKind.Play);
            Wake();
        };
        _prompter.Moved += () => _time.Text = _prompter.Remaining > 0 ? $"{TimeCode.FormatShort(_prompter.Remaining)} left" : "";
        _prompter.PartReached += part =>
        {
            // The voice panel offers the part that is being read.
            if (part.Tag is RundownSegment segment && session.Project.Rundown.Contains(segment)) session.CurrentPart = segment;
        };
        _prompter.MouseLeftButtonUp += (_, _) => Toggle();
        _idle.Tick += (_, _) => Sleep();
        session.Changed += ShowRundown;
        Loaded += (_, _) =>
        {
            Load();
            Focus();
        };
        Closed += (_, _) =>
        {
            _idle.Stop();
            _prompter.IsRunning = false;
            session.Changed -= ShowRundown;
            Settings.Save();
        };
    }

    private static Button Tool(IconKind icon, string tip, Action action) => Ui.Button(null, action, icon, "Tool", tip).With(b => b.Focusable = false);

    private void Toggle()
    {
        if (!_prompter.IsRunning && _prompter.Remaining <= 0) _prompter.GoToStart();
        _prompter.IsRunning = !_prompter.IsRunning;
    }

    private void Mirror(bool isMirrored)
    {
        Settings.TeleprompterMirrored = _prompter.IsMirrored = isMirrored;
        _mirror.IsChecked = isMirrored;
    }

    // ── The text ────────────────────────────────────────────────────────────

    private string _shown = "";

    /// <summary>Follows what is written in the rundown while the window is open.</summary>
    private void ShowRundown()
    {
        if (_ownText is null && !_prompter.IsRunning) Load();
    }

    private void Load()
    {
        var parts = _ownText is null ? PartsOf(_session.Project).ToList() : PartsOf(_ownText);
        var key = string.Join("\n", parts.Select(p => p.Heading + p.Text));
        if (key == _shown && parts.Count > 0)
            return;
        _shown = key;
        _prompter.SetText(parts);
        if (_ownText is null && _session.CurrentPart is { } part) _prompter.GoTo(part);
        _empty.Text = parts.Count > 0 ? "" : "The outline has no script yet. Open or paste a text below.";
        _play.IsEnabled = parts.Count > 0;
    }

    /// <summary>A text from elsewhere. If it is a script with its marks (VO, SOT…), they aren't there to be read.</summary>
    internal static List<PrompterPart> PartsOf(string text)
    {
        if (RundownText.HasMarks(text))
        {
            var project = new Project();
            foreach (var part in RundownText.Parse(text))
            {
                // Its name was made with its first words, which are going to be there anyway.
                if (part.IsRead) part.Title = part.Speaker;
                project.Rundown.Add(part);
            }
            if (PartsOf(project).ToList() is { Count: > 0 } parts)
                return parts;
        }
        return new List<PrompterPart> { new(null, "", text, Palette.AccentLight) };
    }

    /// <summary>What somebody has to read. The rest is announced, so the reader knows what comes in between.</summary>
    internal static IEnumerable<PrompterPart> PartsOf(Project project)
    {
        foreach (var line in RundownTimes.Of(project).Lines.Where(l => !l.Part.IsFloated))
        {
            var part = line.Part;
            var name = RundownNames.TitleOf(part);
            if (part.IsBlock)
                yield return new PrompterPart(part, $"BLOCK {line.Number}{(part.Title.Trim().Length > 0 ? $" · {part.Title.Trim().ToUpper()}" : "")}", "", Palette.Of(part.Kind));
            else if (part.IsRead && part.Script.Trim().Length > 0)
                yield return new PrompterPart(part, name.ToUpper(), part.Script.Trim(), Palette.Of(part.Kind));
            else if (part.Kind is SegmentKind.Soundbite or SegmentKind.NaturalSound or SegmentKind.Tape or SegmentKind.Live)
                yield return new PrompterPart(part, $"▸ {name}{(line.Planned > 0 ? $"  {TimeCode.FormatShort(line.Planned)}" : "")}", "", Palette.Of(part.Kind));
        }
    }

    private void ShowTexts(Button button)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Add(string text, IconKind icon, Action action, bool isEnabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = isEnabled };
            Look.SetIcon(item, icon);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Step outline", IconKind.Outline, () => Use(null));
        Add("Open a file…", IconKind.Open, OpenText);
        Add("Paste text", IconKind.Paste, () => Use(TextClipboard.Read()), TextClipboard.HasText);
        Add("Write here…", IconKind.Edit, () =>
        {
            if (Dialogs.Dialogs.AskParagraph(this, "Text of the teleprompter", null, _ownText ?? "", "Use it") is { Length: > 0 } text) Use(text);
        });
        menu.IsOpen = true;
    }

    private void Use(string? text)
    {
        _ownText = string.IsNullOrWhiteSpace(text) ? null : text;
        Load();
    }

    private void OpenText()
    {
        var dialog = new OpenFileDialog { Filter = "Texts|*.txt;*.rtf;*.rttp;*.md|All files|*.*", Title = "Text for the teleprompter" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            Use(ReadText(dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Dialogs.Dialogs.Tell(this, "Can't read the file", ex.Message, IconKind.Warning);
        }
    }

    /// <summary>Plain text, or rich text such as the teleprompter files of the previous version (.rttp).</summary>
    internal static string ReadText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.AsSpan().StartsWith("{\\rtf"u8))
        {
            var document = new FlowDocument();
            var range = new TextRange(document.ContentStart, document.ContentEnd);
            using var stream = new MemoryStream(bytes);
            range.Load(stream, DataFormats.Rtf);
            return range.Text.Trim();
        }
        return Captions.SubtitleFile.Decode(bytes).Trim();
    }

    // ── The window ──────────────────────────────────────────────────────────

    private void ToggleCover()
    {
        if (_isCovering)
        {
            _isCovering = false;
            TitleHeight = new GridLength(40);
            (WindowStyle, ResizeMode) = (WindowStyle.SingleBorderWindow, ResizeMode.CanResize);
            (Left, Top, Width, Height) = (_boundsBefore.X, _boundsBefore.Y, _boundsBefore.Width, _boundsBefore.Height);
            WindowState = _before;
        }
        else
        {
            (_before, _boundsBefore) = (WindowState, RestoreBounds.IsEmpty ? new Rect(Left, Top, Width, Height) : RestoreBounds);
            var target = Screens.Other(Owner ?? this) ?? Screens.Of(this);
            WindowState = WindowState.Normal;
            TitleHeight = new GridLength(0);
            ResizeMode = ResizeMode.NoResize;
            _isCovering = true;
            if (target is not null) Screens.Cover(this, target);
        }
        Look.SetIcon(_screen, _isCovering ? IconKind.ExitFullscreen : IconKind.Fullscreen);
        Wake();
    }

    private void Wake()
    {
        _bar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(90)));
        _bar.IsHitTestVisible = true;
        Cursor = null;
        _idle.Stop();
        if (_prompter.IsRunning) _idle.Start();
    }

    private void Sleep()
    {
        _idle.Stop();
        if (!_prompter.IsRunning || _bar.IsMouseOver || _bar.IsKeyboardFocusWithin)
            return;
        _bar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)));
        _bar.IsHitTestVisible = false;
        Cursor = Cursors.None;
    }

    private Point _mouse;

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        var at = e.GetPosition(this);
        if ((at - _mouse).Length > 2) Wake();
        _mouse = at;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.FocusedElement is TextBox)
            return;
        e.Handled = true;
        switch (e.Key == Key.System ? e.SystemKey : e.Key)
        {
            // The last two are what the remote controls for slides send.
            case Key.Space or Key.Enter or Key.OemPeriod or Key.B: Toggle(); break;
            case Key.Up: _pace.Value = _prompter.WordsPerMinute = Math.Min(320, _prompter.WordsPerMinute + 5); break;
            case Key.Down: _pace.Value = _prompter.WordsPerMinute = Math.Max(60, _prompter.WordsPerMinute - 5); break;
            case Key.Left or Key.PageUp: _prompter.GoToPart(-1); break;
            case Key.Right or Key.PageDown: _prompter.GoToPart(1); break;
            case Key.OemPlus or Key.Add: _size.Value = Settings.TeleprompterSize = _prompter.TextSize += 4; break;
            case Key.OemMinus or Key.Subtract: _size.Value = Settings.TeleprompterSize = _prompter.TextSize -= 4; break;
            case Key.Home: _prompter.GoToStart(); break;
            case Key.M: Mirror(!_prompter.IsMirrored); break;
            case Key.F11 or Key.F: ToggleCover(); break;
            case Key.Escape:
                if (_isCovering) ToggleCover();
                else Close();
                break;
            default: e.Handled = false; break;
        }
    }
}
