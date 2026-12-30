using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PressPlay.Commands;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Effects;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Playback;
using PressPlay.Themes;

namespace PressPlay.Views;

/// <summary>
/// The properties of whatever is selected: a clip, a graphic, a caption or a file of the media panel. With
/// nothing selected, those of the story.
/// </summary>
public sealed partial class Inspector : UserControl
{
    // Sections and tabs stay as the user left them while the program is open.
    private static readonly Dictionary<string, bool> OpenSections = new();
    private static string _tab = "frame";

    private readonly EditorSession _session;
    private readonly CommandSet _commands;
    private readonly ViewerPane _viewer;
    private readonly PropertyRows _rows;
    private readonly ContentControl _head = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private ProjectClip? _clip;
    private TextBox? _mainText;
    private string _shown = "";
    private bool _isWaiting;

    private Project Project => _session.Project;
    private double Fps => Project.Fps;

    public Inspector(EditorSession session, CommandSet commands, ViewerPane viewer)
    {
        (_session, _commands, _viewer) = (session, commands, viewer);
        _rows = new PropertyRows(session);
        AutomationProperties.SetName(this, "Properties");
        var panel = new DockPanel();
        DockPanel.SetDock(_head, Dock.Top);
        panel.Children.Add(_head);
        panel.Children.Add(_scroll);
        Content = panel;

        session.Changed += Update;
        session.Programme.PropertyChanged += (_, e) =>
        {
            // The values of animated properties move with the playhead.
            if (e.PropertyName != nameof(PlaybackEngine.Position) || _isWaiting || session.Primary is not (TrackItem or GraphicTrackItem or AudioTrackItem))
                return;
            _isWaiting = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _isWaiting = false;
                _rows.Refresh();
            });
        };
        Update();
    }

    /// <summary>Shows what is selected on the timeline or, if there is nothing, a file.</summary>
    public void Show(ProjectClip? clip)
    {
        _clip = clip;
        Update();
    }

    /// <summary>Puts the cursor in the main text, to start writing.</summary>
    public void FocusText()
    {
        Update();
        if (_mainText is not { } box)
            return;
        box.BringIntoView();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            box.Focus();
            box.SelectAll();
        });
    }

    private void Update()
    {
        if (_clip is not null && !Project.Clips.Contains(_clip))
            _clip = null;
        // Only a different thing makes a different panel: rebuilding would take the focus away from the user.
        var key = KeyOf();
        if (key == _shown)
        {
            _rows.Refresh();
            return;
        }
        _shown = key;
        _rows.Clear();
        _mainText = null;
        StopPlacing();
        _scroll.ScrollToTop();
        _scroll.Content = _session.Primary switch
        {
            TrackItem item => ForPicture(item),
            AudioTrackItem item => ForSound(item),
            GraphicTrackItem item => ForGraphic(item),
            CaptionTrackItem item => ForCaption(item),
            _ => _clip is { } clip ? ForFile(clip) : ForStory()
        };
    }

    private string KeyOf()
    {
        static int Id(object o) => RuntimeHelpers.GetHashCode(o);
        if (_session.Primary is not { } item)
            return _clip is { } clip ? $"file {Id(clip)} {clip.Status} {clip.Rights == RightsStatus.Embargoed}" : $"story {Id(Project)}";
        var more = item switch
        {
            TrackItem t => $"{_tab} {t.Speed == 0} {t.Effects.OfType<IdentityMaskEffect>().Count()} {Project.ClipOf(t)?.Status}",
            GraphicTrackItem g => g.Kind.ToString(),
            _ => ""
        };
        return $"{Id(item)} {_session.Selection.Count} {more}";
    }

    // ── Pieces ──────────────────────────────────────────────────────────────

    private void Head(IconKind icon, Brush brush, Func<string> title, Func<string> detail, params UIElement?[] actions)
    {
        var name = Ui.Text("", "PanelTitle");
        var line = Ui.Text("", "Small");
        _rows.Follow(() =>
        {
            name.Text = title();
            name.ToolTip = name.Text;
            line.Text = detail();
        });
        var buttons = Ui.Row(actions);
        buttons.VerticalAlignment = VerticalAlignment.Center;
        _head.Content = new Plate { Kind = PlateKind.Header, CornerRadius = new CornerRadius(3, 3, 0, 0), Padding = new Thickness(11, 5, 7, 7), Child = Ui.Columns("Auto,*,Auto", Ui.Icon(icon, 22, brush, new Thickness(0, 1, 10, 0)), Ui.Column(0, name, line), buttons) };
    }

    private static StackPanel Page(params UIElement?[] children)
    {
        // The sections go from edge to edge; what is loose between them has its margins.
        foreach (var child in children.OfType<FrameworkElement>())
            if (child is not Expander && !(child is Panel panel && panel.Children.OfType<Expander>().Any()))
                child.Margin = new Thickness(12 + child.Margin.Left, child.Margin.Top + 10, 12 + child.Margin.Right, child.Margin.Bottom + 10);
        return Ui.Column(0, children);
    }

    private UIElement Section(string title, bool isOpen, UIElement? action, params UIElement?[] rows)
    {
        var words = Ui.Text(title, "Subtitle");
        words.VerticalAlignment = VerticalAlignment.Center;
        var section = new Expander { Header = action is null ? words : Ui.Columns("*,Auto", words, action), Content = Ui.Column(8, rows).Margin(12, 10, 12, 14), IsExpanded = OpenSections.GetValueOrDefault(title, isOpen) };
        AutomationProperties.SetName(section, title);
        section.Expanded += (_, _) => OpenSections[title] = true;
        section.Collapsed += (_, _) => OpenSections[title] = false;
        return section;
    }

    private UIElement Tabs(params (string Id, string Name, IconKind Icon)[] tabs)
    {
        var bar = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach (var (id, name, icon) in tabs)
        {
            var button = new RadioButton { Style = Ui.Style("Segment"), GroupName = "InspectorTabs", Content = name, IsChecked = _tab == id };
            Look.SetIcon(button, icon);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) =>
            {
                _tab = id;
                Update();
            };
            bar.Children.Add(button);
        }
        return new Border { Style = Ui.Style("SegmentBar"), Child = bar };
    }

    /// <summary>A button for a command that is also in the menus.</summary>
    private Button Command(string id, string? text = null, string? style = null)
    {
        var command = _commands[id];
        var button = Ui.Button(text, () => _commands.Run(command), command.Icon, style, command.Tip);
        AutomationProperties.SetName(button, command.Name);
        _rows.Follow(() => button.IsEnabled = command.CanRun);
        return button;
    }

    private static TextBlock Remark(string text) => Ui.Text(text, "Small", wraps: true);

    /// <summary>The selected things of the same kind as the one shown: a change reaches all of them.</summary>
    private IEnumerable<T> Chosen<T>() => _session.Selection.OfType<T>();

    private void Each<T>(Action<T> change)
    {
        foreach (var item in Chosen<T>().ToList())
            change(item);
    }

    private string TimesOf(TrackItemBase item) =>
        _session.Selection.Count > 1 && _session.Selection.Count > Project.WithLinked(item).Count() ? $"{_session.Selection.Count} clips selected"
            : $"{TimeCode.FormatShort(FrameRates.ToSeconds(item.Position, Fps))}, {FrameRates.ToSeconds(item.Length, Fps):0.0} s";

    private UIElement EnabledSwitch(TrackItemBase item)
    {
        var eye = Ui.Toggle(IconKind.EyeOff, "Enable clip", item.IsEnabled, isOn =>
        {
            Each<TrackItemBase>(i => i.IsEnabled = isOn);
            _session.Commit(isOn ? "Enable clip" : "Disable clip");
        });
        Look.SetCheckedIcon(eye, IconKind.Eye);
        _rows.Follow(() => eye.IsChecked = item.IsEnabled);
        return eye;
    }

    // ── Values that change over time ────────────────────────────────────────

    private KeyRow KeysOf(TrackItemBase item, params string[] properties) => new(() =>
    {
        if (!item.Contains(_session.Programme.Position))
            return KeyState.Unavailable;
        var visual = (IVisualItem)item;
        int frame = (int)Math.Round(_session.SourceFrameOf(item));
        if (properties.Any(p => visual.Keyframes.TryGetValue(p, out var curve) && curve.At(frame) is not null))
            return KeyState.Here;
        return properties.Any(visual.IsAnimated) ? KeyState.Animated : KeyState.None;
    }, () => ToggleKeys(item, properties));

    private void ToggleKeys(TrackItemBase shown, string[] properties)
    {
        bool remove = KeysOf(shown, properties).State() == KeyState.Here;
        Each<TrackItemBase>(item =>
        {
            if (item is not IVisualItem visual || !item.Contains(_session.Programme.Position))
                return;
            double source = _session.SourceFrameOf(item);
            foreach (var property in properties)
            {
                double value = visual.Evaluate(property, source);
                if (!visual.Keyframes.TryGetValue(property, out var curve))
                    visual.Keyframes[property] = curve = new KeyframeCurve();
                if (!remove)
                    curve.Set((int)Math.Round(source), value);
                else if (curve.At((int)Math.Round(source)) is { } key)
                    curve.Remove(key);
                if (curve.Count > 0)
                    continue;
                // The last one leaves the value where it was.
                visual.Keyframes.Remove(property);
                visual.Set(property, value);
            }
        });
        _session.Commit(remove ? "Remove keyframe" : "Add keyframe");
    }

    private double Now(TrackItemBase item, string property) => ((IVisualItem)item).Evaluate(property, _session.SourceFrameOf(item));

    private void SetNow(TrackItemBase item, string property, double value) => ((IVisualItem)item).SetAt(property, value, (int)Math.Round(_session.SourceFrameOf(item)));

    /// <summary>Place, size, angle and opacity: the same rows for pictures and for graphics.</summary>
    private IEnumerable<UIElement> PlaceRows(TrackItemBase item)
    {
        const string x = nameof(IVisualItem.TranslateX), y = nameof(IVisualItem.TranslateY), sx = nameof(IVisualItem.ScaleX), sy = nameof(IVisualItem.ScaleY);
        yield return _rows.Number(new NumberRow("Scale", () => Now(item, sx) * 100, v => Each<IVisualItem>(i =>
        {
            var one = (TrackItemBase)i;
            double before = Now(one, sx), proportion = Math.Abs(before) < 0.001 ? 1 : Now(one, sy) / before;
            SetNow(one, sx, v / 100);
            SetNow(one, sy, v / 100 * proportion);
        }), 10, 400, 100) { Suffix = " %", IsLogarithmic = true, Keys = KeysOf(item, sx, sy) });
        yield return _rows.Number(new NumberRow("Position X", () => Now(item, x), v => Each<IVisualItem>(i => SetNow((TrackItemBase)i, x, v)), -Project.Width, Project.Width, 0) { Step = "Move", Nudge = 2, Suffix = " px", Keys = KeysOf(item, x) });
        yield return _rows.Number(new NumberRow("Position Y", () => Now(item, y), v => Each<IVisualItem>(i => SetNow((TrackItemBase)i, y, v)), -Project.Height, Project.Height, 0) { Step = "Move", Nudge = 2, Suffix = " px", Keys = KeysOf(item, y) });
        yield return _rows.Number(new NumberRow("Rotation", () => Now(item, nameof(IVisualItem.Rotation)), v => Each<IVisualItem>(i => SetNow((TrackItemBase)i, nameof(IVisualItem.Rotation), v)), -180, 180, 0) { Suffix = "°", Decimals = 1, Nudge = 0.5, Keys = KeysOf(item, nameof(IVisualItem.Rotation)) });
        yield return _rows.Number(new NumberRow("Opacity", () => Now(item, nameof(IVisualItem.Opacity)) * 100, v => Each<IVisualItem>(i => SetNow((TrackItemBase)i, nameof(IVisualItem.Opacity), v / 100)), 0, 100, 100) { Suffix = " %", Keys = KeysOf(item, nameof(IVisualItem.Opacity)) });
    }

    private void ResetPlace()
    {
        Each<IVisualItem>(i =>
        {
            foreach (var property in Animatable.Properties)
                i.Keyframes.Remove(property);
            (i.TranslateX, i.TranslateY, i.ScaleX, i.ScaleY, i.Rotation, i.Opacity) = (0, 0, 1, 1, 0, 1);
            if (i is TrackItem picture)
                (picture.FlipHorizontal, picture.BlendMode) = (false, BlendMode.Normal);
        });
        _session.Commit("Reset the frame");
    }

    /// <summary>How long a still, a graphic or a caption stays.</summary>
    private UIElement LengthRow(TrackItemBase item) =>
        _rows.Number(new NumberRow("Length", () => FrameRates.ToSeconds(item.Length, Fps), v => _session.SetLength(FrameRates.ToFrames(v, Fps)), 0.2, Math.Max(20, Math.Ceiling(FrameRates.ToSeconds(item.Length, Fps) * 1.5)), Usual(item))
        { Decimals = 1, Nudge = 0.1, Suffix = " s", OnlyAtTheEnd = true });

    private double Usual(TrackItemBase item) => item is GraphicTrackItem ? _session.Settings.GraphicSeconds : _session.Settings.StillSeconds;
}
