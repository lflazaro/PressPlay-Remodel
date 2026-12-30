using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Commands;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Themes;
using PressPlay.Timeline;

namespace PressPlay.Views;

/// <summary>The two viewers, the story and the source, with the buttons to play them.</summary>
public partial class ViewerPane : UserControl
{
    private readonly EditorSession _session;
    private Point _pressed;
    private double _volumeBefore = 1;
    private bool _isUpdating;

    /// <summary>True while the source viewer is the one in front.</summary>
    public bool IsSourceActive => SourceTab.IsChecked == true;
    public PlaybackEngine Active => IsSourceActive ? _session.Source : _session.Programme;
    public ProgrammeSurface Programme => ProgrammeView;
    public event Action? ActiveChanged;

    public ViewerPane(EditorSession session, CommandSet commands)
    {
        _session = session;
        InitializeComponent();
        ProgrammeView.Attach(session);
        SourceView.Engine = session.Source;
        SourceView.Focusable = true;

        foreach (var (button, id) in new[]
                 {
                     (MarkInButton, "mark-in"), (MarkOutButton, "mark-out"), (PreviousButton, "cut-previous"), (NextButton, "cut-next"), (BackButton, "frame-back"), (ForwardButton, "frame-forward"),
                     (InsertButton, "insert"), (OverwriteButton, "overwrite"), (AppendButton, "append"), (GrabButton, "frame-grab"), (FullscreenButton, "fullscreen")
                 })
            commands.Bind(button, id);
        commands.Bind(LoopButton, "loop");
        PlayButton.ToolTip = commands["play"].Tip;
        PlayButton.Click += (_, _) => commands.Run("play");
        System.Windows.Automation.AutomationProperties.SetAutomationId(PlayButton, "play");
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, "Play");

        ProgrammeTab.Checked += (_, _) => Switch();
        SourceTab.Checked += (_, _) => Switch();
        QualityButton.Click += (_, _) => ShowQualityMenu();
        GuidesButton.Click += (_, _) => ShowGuidesMenu();
        SpeakerButton.Click += (_, _) =>
        {
            if (session.Settings.MonitorVolume > 0) (_volumeBefore, session.Settings.MonitorVolume) = (session.Settings.MonitorVolume, 0);
            else session.Settings.MonitorVolume = _volumeBefore;
        };
        VolumeSlider.ValueChanged += (_, e) =>
        {
            if (!_isUpdating) session.Settings.MonitorVolume = e.NewValue * e.NewValue;
        };

        Scrub.MarksChanged += (from, to, isFinal) =>
        {
            if (IsSourceActive && session.SourceClip is { } clip)
            {
                clip.MarkIn = from is { } a ? FrameRates.ToSeconds(a, session.Project.Fps) : null;
                clip.MarkOut = to is { } b ? FrameRates.ToSeconds(b, session.Project.Fps) : null;
            }
            else
                (session.Project.MarkIn, session.Project.MarkOut) = (from, to);
            session.Touch();
            Update();
        };

        foreach (var engine in new[] { session.Programme, session.Source })
            engine.PropertyChanged += (_, e) =>
            {
                if (engine != Active)
                    return;
                if (e.PropertyName == nameof(PlaybackEngine.Position)) ShowTime();
                else if (e.PropertyName is nameof(PlaybackEngine.IsPlaying) or nameof(PlaybackEngine.Rate)) Update();
            };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.OnAir))
            {
                AirText.Text = session.OnAir ?? "";
                AirText.FontSize = session.OnAir?.Length == 1 ? 34 : 16;
                AirBar.Visibility = session.OnAir is null ? Visibility.Collapsed : Visibility.Visible;
            }
            if (e.PropertyName != nameof(session.SourceClip))
                return;
            if (session.SourceClip is null)
                SourceView.Blank();
            else
                SourceTab.IsChecked = true;
            Update();
        };
        session.Changed += Update;
        session.Settings.PropertyChanged += (_, _) => Update();
        session.Opened += () => ProgrammeTab.IsChecked = true;
        session.SelectionChanged += () => Cancel();

        // Dragging the picture takes the chosen part to the timeline.
        SourceView.MouseLeftButtonDown += (_, e) =>
        {
            SourceView.Focus();
            _pressed = e.GetPosition(this);
            if (e.ClickCount == 2) commands.Run("play");
        };
        SourceView.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || session.SourceClip is not { } clip || (e.GetPosition(this) - _pressed).Length < 6)
                return;
            DragDrop.DoDragDrop(SourceView, new MediaDrag(new[] { clip }, clip.MarkIn, clip.MarkOut).ToData(), DragDropEffects.Copy);
        };
        MouseWheel += (_, e) =>
        {
            Active.Pause();
            Active.Seek(Math.Clamp(Active.Position - Math.Sign(e.Delta) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1), 0, Math.Max(0, Scrub.Length())), scrub: true);
        };

        Switch();
    }

    public void ShowStory() => ProgrammeTab.IsChecked = true;

    /// <summary>The story has been shown at another size elsewhere; back to this one.</summary>
    public void Refit() => ProgrammeView.Refit();

    private void Switch()
    {
        bool isSource = IsSourceActive;
        (isSource ? _session.Programme : _session.Source).Pause();
        ProgrammeView.Visibility = isSource ? Visibility.Collapsed : Visibility.Visible;
        SourceView.Visibility = isSource ? Visibility.Visible : Visibility.Collapsed;
        SourceActions.Visibility = SourceView.Visibility;
        ProgrammeActions.Visibility = ProgrammeView.Visibility;
        GuidesButton.Visibility = ProgrammeView.Visibility;
        Scrub.Engine = Active;
        Scrub.Length = () => isSource ? _session.SourceClip is null ? 0 : _session.Source.Timeline?.Duration ?? 0 : _session.Project.DurationFrames;
        Scrub.Marks = () => !isSource ? (_session.Project.MarkIn, _session.Project.MarkOut)
            : _session.SourceClip is { } clip ? (Frame(clip.MarkIn), Frame(clip.MarkOut)) : (null, null);
        Active.Refresh();
        Update();
        ActiveChanged?.Invoke();
    }

    private int? Frame(double? seconds) => seconds is { } s ? FrameRates.ToFrames(s, _session.Project.Fps) : null;

    private void Update()
    {
        var project = _session.Project;
        var clip = _session.SourceClip;
        bool isSource = IsSourceActive;
        SourceHint.Visibility = isSource && clip is null ? Visibility.Visible : Visibility.Collapsed;
        SourceView.Aspect = clip?.Info is { Width: > 0, Height: > 0 } info ? (double)info.Width / info.Height : project.AspectRatio;
        CaptionText.Text = !isSource ? "" : clip is null ? "" : clip.DisplayName + (clip.TechnicalSummary.Length > 0 ? "   ·   " + clip.TechnicalSummary : "");

        Look.SetIcon(PlayButton, Active.IsPlaying ? IconKind.Pause : IconKind.Play);
        RateText.Text = Active.IsPlaying && Active.Rate != 1 ? $"{Active.Rate:0.##}×" : "";
        QualityButton.Content = _session.Settings.PreviewQuality switch { PreviewQuality.Full => "Full", PreviewQuality.Half => "1/2", PreviewQuality.Quarter => "1/4", _ => "Auto" };
        Look.SetIcon(SpeakerButton, _session.Settings.MonitorVolume > 0 ? IconKind.Speaker : IconKind.SpeakerMuted);
        _isUpdating = true;
        VolumeSlider.Value = Math.Sqrt(_session.Settings.MonitorVolume);
        _isUpdating = false;

        var (markIn, markOut) = Scrub.Marks();
        int length = Scrub.Length();
        LengthText.Text = markIn is null && markOut is null ? length > 0 && isSource ? $"of {TimeCode.FormatShort(FrameRates.ToSeconds(length, project.Fps))}" : ""
            : $"{TimeCode.FormatShort(FrameRates.ToSeconds((markOut ?? length) - (markIn ?? 0), project.Fps))} chosen";
        ShowTime();
        Scrub.InvalidateVisual();
    }

    private void ShowTime() => TimeText.Text = TimeCode.Format(Active.Position, _session.Project.Fps);

    private Action? _pickCancelled;

    /// <summary>Asks the user to click on a colour of the picture.</summary>
    public void PickColor(string message, Action<Color, Point> chosen, Action? cancelled = null)
    {
        Cancel();
        ShowStory();
        _pickCancelled = cancelled;
        PickText.Text = message + "  ·  Esc to cancel";
        PickBar.Visibility = Visibility.Visible;
        ProgrammeView.PickColor((color, at) =>
        {
            PickBar.Visibility = Visibility.Collapsed;
            _pickCancelled = null;
            chosen(color, at);
        });
    }

    /// <summary>True if there was something to cancel.</summary>
    public bool Cancel()
    {
        if (!ProgrammeView.IsPicking)
            return false;
        ProgrammeView.CancelPicking();
        PickBar.Visibility = Visibility.Collapsed;
        var cancelled = _pickCancelled;
        _pickCancelled = null;
        cancelled?.Invoke();
        return true;
    }

    // ── Menus ───────────────────────────────────────────────────────────────

    private void ShowQualityMenu()
    {
        var menu = new ContextMenu { PlacementTarget = QualityButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (quality, name) in new[] { (PreviewQuality.Automatic, "Automatic"), (PreviewQuality.Full, "Full"), (PreviewQuality.Half, "Half"), (PreviewQuality.Quarter, "A quarter") })
            menu.Items.Add(Option(name, _session.Settings.PreviewQuality == quality, () => _session.Settings.PreviewQuality = quality));
        menu.Items.Add(new Separator());
        menu.Items.Add(Option("Use proxies", _session.Settings.UseProxies, () => _session.Settings.UseProxies = !_session.Settings.UseProxies));
        menu.IsOpen = true;
    }

    private void ShowGuidesMenu()
    {
        var settings = _session.Settings;
        var menu = new ContextMenu { PlacementTarget = GuidesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Option("Safe areas", settings.ShowSafeAreas, () => settings.ShowSafeAreas = !settings.ShowSafeAreas));
        menu.Items.Add(new Separator());
        foreach (var (shape, name) in new[] { ("", "No guide"), ("9:16", "Vertical 9:16"), ("4:5", "Portrait 4:5"), ("1:1", "Square 1:1") })
            menu.Items.Add(Option(name, settings.GuideShape == shape, () => settings.GuideShape = shape));
        menu.IsOpen = true;
    }

    private static MenuItem Option(string name, bool isOn, Action choose)
    {
        var item = new MenuItem { Header = name, IsChecked = isOn };
        item.Click += (_, _) => choose();
        return item;
    }
}
