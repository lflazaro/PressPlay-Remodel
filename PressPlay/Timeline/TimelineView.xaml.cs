using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Timeline;

/// <summary>The whole lower part of the window: tools, ruler, track headers, clips and meters.</summary>
public partial class TimelineView : UserControl
{
    private readonly EditorSession _session;
    private readonly CommandSet _commands;
    private bool _isUpdating;

    public TimelineViewport Viewport { get; } = new();
    public TimelineSurface Surface { get; }
    public TimelineRuler Ruler { get; }
    public TrackHeaders Headers { get; }

    /// <summary>What the mouse is on and what can be done with it.</summary>
    public event Action<string>? HelpChanged;

    public TimelineView(EditorSession session, CommandSet commands)
    {
        (_session, _commands) = (session, commands);
        InitializeComponent();
        Surface = new TimelineSurface(session, Viewport);
        Ruler = new TimelineRuler(session, Viewport);
        Headers = new TrackHeaders(session, Viewport);
        SurfaceHost.Content = Surface;
        RulerHost.Content = Ruler;
        HeadersHost.Child = Headers;
        Meter.Engine = () => session.Source.IsPlaying ? session.Source : session.Programme;
        foreach (var engine in new[] { session.Programme, session.Source })
            engine.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(engine.IsPlaying) && engine.IsPlaying) Meter.Wake();
            };

        foreach (var id in new[] { "undo", "redo", null, "split", "trim-start", "trim-end", "ripple-delete", null, "transition", "freeze", "marker", null, "snapping", "follow" })
        {
            if (id is null)
            {
                EditButtons.Children.Add(new Groove { IsVertical = true, Height = 22, Margin = new Thickness(6, 0, 6, 0) });
                continue;
            }
            Control button = commands[id].IsOn is not null
                ? commands.Bind(new System.Windows.Controls.Primitives.ToggleButton { Style = Ui.Style("ToolToggle"), Focusable = false }, id)
                : commands.Bind(new Button { Style = Ui.Style("Tool"), Focusable = false }, id);
            EditButtons.Children.Add(button);
        }
        commands.Bind(ZoomInButton, "zoom-in");
        commands.Bind(ZoomOutButton, "zoom-out");
        commands.Bind(ZoomFitButton, "zoom-fit");
        SelectTool.ToolTip = commands["tool-select"].Tip;
        RazorTool.ToolTip = commands["tool-razor"].Tip;
        SelectTool.Checked += (_, _) => session.Tool = TimelineTool.Select;
        RazorTool.Checked += (_, _) => session.Tool = TimelineTool.Razor;

        Headers.HeightsChanged += () =>
        {
            Surface.UpdateContent();
            Surface.Redraw();
            Headers.Update();
        };
        Surface.HeightsChanged += Headers.Update;
        Surface.HelpChanged += text => HelpChanged?.Invoke(text);

        Viewport.Changed += UpdateBars;
        VerticalBar.Scroll += (_, e) => Viewport.Scroll(Viewport.ScrollX, e.NewValue);
        HorizontalBar.Scroll += (_, e) => Viewport.Scroll(e.NewValue, Viewport.ScrollY);
        ZoomSlider.ValueChanged += (_, e) =>
        {
            if (!_isUpdating)
                ZoomTo(Slowest * Math.Pow(TimelineViewport.MaxPixelsPerFrame / Slowest, e.NewValue));
        };

        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(session.Tool))
                return;
            (session.Tool == TimelineTool.Razor ? RazorTool : SelectTool).IsChecked = true;
            Surface.Redraw();
        };
        session.Programme.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.Programme.Position))
                ShowPosition();
        };
        session.Changed += ShowPosition;
        session.Opened += OnOpened;

        PositionGlass.MouseLeftButtonUp += (_, _) =>
        {
            if (PositionBox.Visibility != Visibility.Visible)
                EditPosition();
        };
        PositionBox.LostKeyboardFocus += (_, _) => EndPosition(false);
        PositionBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            e.Handled = true;
            EndPosition(e.Key == Key.Enter);
        };
        UpdateBars();
        // The session already has an empty project, and nobody announces that one.
        Headers.Update();
        ShowPosition();
    }

    private void OnOpened()
    {
        var project = _session.Project;
        Headers.Update();
        Surface.UpdateContent();
        Viewport.Zoom(project.PixelsPerSecond / FrameRates.Exact(project.Fps), 0);
        Viewport.Scroll(0, 0);
        if (project.DurationFrames > 0 && project.PixelsPerSecond <= 0)
            Fit();
        Viewport.Show(_session.Programme.Position);
        ShowPosition();
    }

    // ── Zoom ────────────────────────────────────────────────────────────────

    private double Slowest => Math.Max(0.004, Math.Min(0.2, Viewport.Width > 0 ? Viewport.Width / 2 / Math.Max(1, Viewport.Extent) : 0.05));

    /// <summary>Keeps the needle where it is if it can be seen, and otherwise the middle of the window.</summary>
    public void ZoomTo(double pixelsPerFrame)
    {
        double x = Viewport.X(_session.Programme.Position);
        Viewport.Zoom(pixelsPerFrame, x >= 0 && x <= Viewport.Width ? x : Viewport.Width / 2);
    }

    public void ZoomBy(double factor) => ZoomTo(Viewport.PixelsPerFrame * factor);
    public void Fit() => Viewport.Fit(0, Math.Max(_session.Project.DurationFrames, FrameRates.ToFrames(10, _session.Project.Fps)));

    /// <summary>Scrolls up or down as little as it takes to see a whole track; under the last one is the button for another.</summary>
    public void Reveal(Track track)
    {
        Surface.UpdateContent();
        var tracks = _session.Project.Tracks;
        double top = tracks.TakeWhile(t => t != track).Sum(t => t.Height + 1), bottom = top + track.Height + 1;
        Viewport.Scroll(Viewport.ScrollX, track == tracks[^1] ? Viewport.MaxScrollY : Math.Min(top, Math.Max(Viewport.ScrollY, bottom - Viewport.Height)));
    }

    public void FitSelection()
    {
        var items = _session.Selection;
        if (items.Count == 0) Fit();
        else Viewport.Fit(items.Min(i => i.Position), items.Max(i => i.EndPosition));
    }

    private void UpdateBars()
    {
        _isUpdating = true;
        (HorizontalBar.Maximum, HorizontalBar.ViewportSize, HorizontalBar.LargeChange, HorizontalBar.SmallChange) = (Viewport.MaxScrollX, Math.Max(1, Viewport.Width), Math.Max(1, Viewport.Width * 0.8), 60);
        HorizontalBar.Value = Viewport.ScrollX;
        (VerticalBar.Maximum, VerticalBar.ViewportSize, VerticalBar.LargeChange, VerticalBar.SmallChange) = (Viewport.MaxScrollY, Math.Max(1, Viewport.Height), Math.Max(1, Viewport.Height * 0.8), 24);
        VerticalBar.Value = Viewport.ScrollY;
        VerticalBar.Visibility = Viewport.MaxScrollY > 0 ? Visibility.Visible : Visibility.Hidden;
        ZoomSlider.Value = Math.Log(Math.Max(Viewport.PixelsPerFrame, Slowest) / Slowest) / Math.Log(TimelineViewport.MaxPixelsPerFrame / Slowest);
        _session.Project.PixelsPerSecond = Viewport.PixelsPerFrame * FrameRates.Exact(_session.Project.Fps);
        _isUpdating = false;
    }

    // ── Position ────────────────────────────────────────────────────────────

    private void ShowPosition()
    {
        var project = _session.Project;
        PositionText.Text = TimeCode.Format(_session.Programme.Position, project.Fps);
        double target = project.Story.TargetSeconds, length = project.DurationSeconds;
        DurationText.Text = target <= 0 ? $"of {TimeCode.FormatShort(length)}"
            : $"{TimeCode.FormatShort(length)} of {TimeCode.FormatShort(target)}" + (length > target + 0.5 ? $"  ·  {TimeCode.FormatShort(length - target)} over" : length > 0 && target - length >= 1 ? $"  ·  {TimeCode.FormatShort(target - length)} left" : "");
        DurationText.Foreground = target > 0 && length > target + 0.5 ? Palette.Bad : Palette.TextFaint;
    }

    private void EditPosition()
    {
        PositionBox.Text = PositionText.Text;
        PositionBox.Visibility = Visibility.Visible;
        PositionArea.Visibility = Visibility.Hidden;
        PositionBox.Focus();
        PositionBox.SelectAll();
    }

    private void EndPosition(bool accept)
    {
        if (PositionBox.Visibility != Visibility.Visible)
            return;
        var text = PositionBox.Text;
        PositionBox.Visibility = Visibility.Collapsed;
        PositionArea.Visibility = Visibility.Visible;
        if (!accept || !TimeCode.TryParse(text, _session.Project.Fps, out int frame))
            return;
        _session.Programme.Pause();
        _session.Programme.Seek(Math.Clamp(frame, 0, Math.Max(0, _session.Project.DurationFrames)));
        Viewport.Show(_session.Programme.Position);
        Surface.Focus();
    }
}
