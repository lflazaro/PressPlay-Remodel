using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>The story on the whole screen, to look at it with the producer. Every shortcut still works.</summary>
public sealed class FullscreenWindow : ChromeWindow
{
    private readonly EditorSession _session;
    private readonly CommandSet _commands;
    private readonly ViewerSurface _surface;
    private readonly Border _bar;
    private readonly TextBlock _time = Ui.Text("", "Figures");
    private readonly Slider _position = new() { Minimum = 0, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private Point _mouse;
    private bool _isFilling;

    public FullscreenWindow(EditorSession session, CommandSet commands)
    {
        (_session, _commands) = (session, commands);
        (Title, WindowStyle, ResizeMode, Background, Width, Height, WindowStartupLocation) = ("PressPlay", WindowStyle.None, ResizeMode.NoResize, System.Windows.Media.Brushes.Black, 1280, 720, WindowStartupLocation.CenterOwner);
        Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Window'><Grid Background='{TemplateBinding Background}'><AdornerDecorator><ContentPresenter /></AdornerDecorator></Grid></ControlTemplate>");
        _surface = new ViewerSurface { Padding = 0, Aspect = session.Project.AspectRatio, Engine = session.Programme };
        var play = commands.Bind(new Button { Style = Ui.Style("Play"), Width = 40, Height = 40, Focusable = false }, "play");
        var leave = Ui.Button(null, Close, IconKind.ExitFullscreen, "Tool", "Exit full screen  (Esc)");
        leave.Focusable = false;
        _time.VerticalAlignment = VerticalAlignment.Center;
        _position.ValueChanged += (_, e) =>
        {
            if (!_isFilling) session.Programme.Seek((int)e.NewValue, scrub: true);
        };
        _bar = new Plate
        {
            Kind = PlateKind.Popup, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 8), Margin = new Thickness(0, 0, 0, 34),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Width = 620, Child = Ui.Columns("Auto,*,Auto,Auto", play, _position.Margin(10, 0, 14, 0), _time, leave.Margin(10, 0, 0, 0))
        };
        Content = new Grid { Children = { _surface, _bar } };

        session.Programme.PropertyChanged += Follow;
        session.Changed += Resize;
        _idle.Tick += (_, _) => Hide(true);
        Loaded += (_, _) =>
        {
            Focus();
            ShowTime();
            Hide(false);
        };
        Closed += (_, _) =>
        {
            _idle.Stop();
            session.Programme.PropertyChanged -= Follow;
            session.Changed -= Resize;
            _surface.Engine = null;
        };
    }

    /// <summary>The monitor to cover. Another one if there is, so the editing stays in sight.</summary>
    public Screen? Target { get; init; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (Target is { } screen) Screens.Cover(this, screen);
    }

    private void Resize() => _surface.Aspect = _session.Project.AspectRatio;

    private void Follow(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(_session.Programme.Position) or nameof(_session.Programme.IsPlaying))
            Dispatcher.BeginInvoke(ShowTime, DispatcherPriority.Background);
    }

    private void ShowTime()
    {
        var (at, whole) = (_session.Programme.Position, _session.Project.DurationFrames);
        _time.Text = $"{TimeCode.FormatShort(FrameRates.ToSeconds(at, _session.Project.Fps))} / {TimeCode.FormatShort(_session.Project.DurationSeconds)}";
        _isFilling = true;
        (_position.Maximum, _position.Value) = (Math.Max(1, whole), at);
        _isFilling = false;
    }

    private void Hide(bool isHidden)
    {
        if (isHidden && _bar.IsMouseOver)
            return;
        _bar.BeginAnimation(OpacityProperty, new DoubleAnimation(isHidden ? 0 : 1, TimeSpan.FromMilliseconds(isHidden ? 260 : 90)));
        _bar.IsHitTestVisible = !isHidden;
        Cursor = isHidden ? Cursors.None : null;
        _idle.Stop();
        if (!isHidden) _idle.Start();
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        // Windows also reports moves when the cursor hides.
        var at = e.GetPosition(this);
        if ((at - _mouse).Length > 2) Hide(false);
        _mouse = at;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_bar.IsMouseOver)
            return;
        if (e.ClickCount == 2) Close();
        else _commands.Run("play");
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled)
            return;
        if (e.Key is Key.Escape or Key.F11)
        {
            e.Handled = true;
            Close();
        }
        else if (_commands.Handle(e))
            e.Handled = true;
    }
}
