using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;
using Track = PressPlay.Models.Track;

namespace PressPlay.Timeline;

/// <summary>Name, buttons and volume of each track, next to its clips.</summary>
public sealed class TrackHeaders : Canvas
{
    private readonly EditorSession _session;
    private readonly TimelineViewport _view;
    private readonly List<TrackHeader> _headers = new();
    private readonly Button _add;

    /// <summary>Room under the last track for the button that adds another one.</summary>
    internal const double FootHeight = 32;

    public event Action<Track>? ContextRequested;

    /// <summary>The user wants another track. The argument is where to open the choices.</summary>
    public event Action<UIElement>? NewTrackRequested;
    public event Action? HeightsChanged;

    public TrackHeaders(EditorSession session, TimelineViewport view)
    {
        (_session, _view) = (session, view);
        ClipToBounds = true;
        Background = Palette.Bg0;
        _add = Ui.Button("Track", () => NewTrackRequested?.Invoke(_add!), IconKind.Plus, null, "New video or audio track");
        (_add.Height, _add.Focusable) = (22, false);
        AutomationProperties.SetName(_add, "New track");
        SetLeft(_add, 7);
        Children.Add(_add);
        session.Changed += Update;
        session.Opened += Update;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(session.ActiveTrack))
                Update();
        };
        view.Changed += Place;
        SizeChanged += (_, _) => Place();
        PreviewMouseWheel += (_, e) =>
        {
            view.Scroll(view.ScrollX, view.ScrollY - e.Delta * 0.5);
            e.Handled = true;
        };
    }

    public void Update()
    {
        var tracks = _session.Project.Tracks;
        if (!_headers.Select(h => h.Track).SequenceEqual(tracks))
        {
            Children.Clear();
            _headers.Clear();
            foreach (var track in tracks)
            {
                var header = new TrackHeader(track, _session);
                header.ContextRequested += () => ContextRequested?.Invoke(track);
                header.HeightChanged += () => HeightsChanged?.Invoke();
                _headers.Add(header);
                Children.Add(header);
            }
            Children.Add(_add);
        }
        foreach (var header in _headers)
            header.Update();
        Place();
    }

    private void Place()
    {
        double y = -_view.ScrollY;
        foreach (var header in _headers)
        {
            SetTop(header, y);
            header.Width = ActualWidth;
            header.Height = header.Track.Height;
            y += header.Track.Height + 1;
        }
        SetTop(_add, y + (FootHeight - _add.Height) / 2);
    }
}

/// <summary>Header of one track.</summary>
internal sealed class TrackHeader : Border
{
    private readonly EditorSession _session;
    private readonly TextBlock _name;
    private readonly Icon _icon;
    private readonly Border _stripe;
    private readonly ToggleButton _mute, _lock;
    private readonly ToggleButton? _solo;
    private readonly Slider? _volume;
    private readonly Grid _content = new();
    private readonly FrameworkElement _second;
    private TextBox? _editor;

    public Track Track { get; }
    public event Action? ContextRequested;
    public event Action? HeightChanged;

    public TrackHeader(Track track, EditorSession session)
    {
        (Track, _session) = (track, session);
        SnapsToDevicePixels = true;
        _stripe = new Border { Width = 5, Margin = new Thickness(0, 1, 0, 1), HorizontalAlignment = HorizontalAlignment.Left, BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(0, 0, 1, 0) };
        _icon = Ui.Icon(IconKind.Picture, 15);
        _name = Ui.Text("", margin: new Thickness(7, 0, 4, 0));
        _name.VerticalAlignment = VerticalAlignment.Center;
        _name.FontSize = 12;

        if (track.IsVideo)
        {
            _mute = Ui.Toggle(IconKind.Eye, "Hide", false, on =>
            {
                track.IsHidden = on;
                session.Commit(on ? "Hide track" : "Show track");
            });
            Look.SetCheckedIcon(_mute, IconKind.EyeOff);
        }
        else
        {
            _mute = Ui.Toggle(IconKind.Speaker, "Mute", false, on =>
            {
                track.IsMuted = on;
                session.Commit(on ? "Mute track" : "Unmute track");
            });
            Look.SetCheckedIcon(_mute, IconKind.SpeakerMuted);
            _solo = Ui.Toggle(IconKind.Solo, "Solo", false, on =>
            {
                track.IsSolo = on;
                session.Commit("Solo track");
            });
            Look.SetCheckedBrush(_solo, Palette.Warn);
            _volume = new Slider { Minimum = 0, Maximum = 1, Height = 18, Margin = new Thickness(26, 0, 10, 0), ToolTip = "Track volume (double-click: 0 dB)", Focusable = false };
            AutomationProperties.SetName(_volume, "Track volume");
            _volume.ValueChanged += (_, e) =>
            {
                if (_isUpdating)
                    return;
                double gain = TimelineSurface.HeightToVolume(e.NewValue);
                track.Volume = Math.Abs(e.NewValue - 0.5) < 0.02 ? 1 : gain;
                session.Touch();
            };
            _volume.PreviewMouseLeftButtonUp += (_, _) => session.Commit("Track volume");
            _volume.MouseDoubleClick += (_, _) =>
            {
                track.Volume = 1;
                session.Commit("Track volume");
            };
        }
        Look.SetCheckedBrush(_mute, Palette.Warn);
        _lock = Ui.Toggle(IconKind.LockOpen, "Lock", false, on =>
        {
            track.IsLocked = on;
            session.Commit(on ? "Lock track" : "Unlock track");
        });
        Look.SetCheckedIcon(_lock, IconKind.Lock);
        Look.SetCheckedBrush(_lock, Palette.Warn);

        foreach (var button in new[] { _mute, _solo, _lock })
            if (button is not null) button.Focusable = false;

        var first = Ui.Columns("Auto,*,Auto", _icon.With(i => i.Margin = new Thickness(10, 0, 0, 0)), _name, Ui.Row(_solo, _mute, _lock).With(r =>
        {
            foreach (FrameworkElement b in r.Children) b.Margin = default;
            r.Margin = new Thickness(0, 0, 4, 0);
        }));
        first.Height = 30;
        _second = (FrameworkElement?)_volume ?? Ui.Text(track.Type == TimelineTrackType.Caption ? "Subtitles" : "", "Small", margin: new Thickness(32, 0, 8, 0));

        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_second, 1);
        Grid.SetRowSpan(_stripe, 3);
        _content.Children.Add(first);
        _content.Children.Add(_second);
        _content.Children.Add(_stripe);

        var handle = new Thumb { Height = 6, VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.SizeNS, Opacity = 0, Focusable = false };
        Grid.SetRowSpan(handle, 3);
        handle.DragDelta += (_, e) =>
        {
            track.Height = Math.Clamp(track.Height + e.VerticalChange, Track.MinHeight, Track.MaxHeight);
            HeightChanged?.Invoke();
        };
        _content.Children.Add(handle);
        Child = _content;
        Update();
    }

    private bool _isUpdating, _isActive;
    private static readonly Brush Face = Bevel.Down("#5B5F67", "#484B51"), Lit = Bevel.Down("#868C98", "#666B75");

    protected override void OnRender(DrawingContext c)
    {
        double px = Bevel.Pixel(this);
        Bevel.Strip(c, new Rect(RenderSize), default, _isActive ? Lit : Face, px);
        c.DrawRectangle(Palette.LineStrong, null, new Rect(ActualWidth - px, 0, px, ActualHeight));
    }

    public void Update()
    {
        _isUpdating = true;
        bool isActive = _session.ActiveTrack == Track;
        if (_isActive != isActive)
        {
            _isActive = isActive;
            InvalidateVisual();
        }
        _stripe.Background = Bevel.Of((Track.Type == TimelineTrackType.Caption ? Palette.Captions : Palette.Of(Track.Role)).Color).Body;
        _icon.Kind = RundownNames.IconOf(Track.Type == TimelineTrackType.Caption ? TrackRole.Captions : Track.Role);
        _icon.Foreground = isActive ? Palette.Text : Palette.TextSoft;
        _name.Text = Track.Name;
        _name.Foreground = isActive ? Palette.Text : Palette.TextSoft;
        _name.ToolTip = $"{Track.Name}\nDouble-click to rename";
        _mute.IsChecked = Track.IsVideo ? Track.IsHidden : Track.IsMuted;
        if (Track.Type == TimelineTrackType.Caption) _mute.Visibility = Visibility.Collapsed;
        if (_solo is not null) _solo.IsChecked = Track.IsSolo;
        _lock.IsChecked = Track.IsLocked;
        if (_volume is { IsMouseCaptureWithin: false }) _volume.Value = TimelineSurface.VolumeToHeight(Track.Volume);
        _second.Visibility = Track.Height >= 50 ? Visibility.Visible : Visibility.Collapsed;
        _isUpdating = false;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _session.ActiveTrack = Track;
        if (e.ClickCount == 2)
            Rename();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        _session.ActiveTrack = Track;
        ContextRequested?.Invoke();
        e.Handled = true;
    }

    public void Rename()
    {
        if (_editor is not null)
            return;
        _editor = new TextBox { Text = Track.Name, Margin = new Thickness(28, 3, 6, 0), Height = 24, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(_editor, "Track name");
        bool isCancelled = false;
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape))
                return;
            isCancelled = e.Key == Key.Escape;
            e.Handled = true;
            End();
        };
        _editor.LostKeyboardFocus += (_, _) => End();
        _content.Children.Add(_editor);
        _editor.Focus();
        _editor.SelectAll();

        void End()
        {
            if (_editor is not { } editor)
                return;
            _editor = null;
            _content.Children.Remove(editor);
            if (isCancelled || editor.Text.Trim().Length == 0 || editor.Text.Trim() == Track.Name)
                return;
            Track.Name = editor.Text.Trim();
            _session.Commit("Rename track");
        }
    }
}
