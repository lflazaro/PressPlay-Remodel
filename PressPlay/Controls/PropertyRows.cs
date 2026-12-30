using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PressPlay.Editing;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>A numeric property: how to read it, how to write it and how to show it.</summary>
public sealed record NumberRow(string Name, Func<double> Get, Action<double> Set, double Minimum, double Maximum, double Usual)
{
    /// <summary>Name of the undo step.</summary>
    public string? Step { get; init; }
    public int Decimals { get; init; }
    public double Nudge { get; init; } = 1;
    public string Suffix { get; init; } = "";
    public string? Tip { get; init; }
    public bool IsLogarithmic { get; init; }
    public Func<double, string>? Format { get; init; }
    public Func<string, double?>? Parse { get; init; }
    public KeyRow? Keys { get; init; }

    /// <summary>For changes that rearrange the timeline: only done when the user lets go.</summary>
    public bool OnlyAtTheEnd { get; init; }
}

public enum KeyState { None, Animated, Here, Unavailable }

/// <summary>The keyframes of a property at the playhead.</summary>
public sealed record KeyRow(Func<KeyState> State, Action Toggle);

/// <summary>
/// Rows of a property panel. Each one changes the model while it is being dragged, makes one undo step at the
/// end, and knows how to read its value again when something else has changed it.
/// </summary>
public sealed class PropertyRows(IEdits session)
{
    private const string LabelWidth = "88";
    private readonly List<Action> _refreshers = new();

    /// <summary>The rows are being filled in, so their events don't come from the user.</summary>
    public bool IsRefreshing { get; private set; }

    public void Clear() => _refreshers.Clear();

    /// <summary>Something to do each time the values may have changed. It also runs now.</summary>
    public void Follow(Action action)
    {
        _refreshers.Add(action);
        Run(action);
    }

    public void Refresh()
    {
        foreach (var action in _refreshers.ToArray())
            Run(action);
    }

    private void Run(Action action)
    {
        bool before = IsRefreshing;
        IsRefreshing = true;
        try { action(); }
        finally { IsRefreshing = before; }
    }

    private void Change(Action change)
    {
        if (IsRefreshing)
            return;
        change();
        session.Touch();
    }

    private void Commit(string name)
    {
        if (!IsRefreshing)
            session.Commit(name);
    }

    private static TextBlock Label(string name, string? tip = null)
    {
        var label = Ui.Text(name, "Label");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.ToolTip = tip;
        label.Background = Palette.Clear;
        return label;
    }

    // ── Numbers ─────────────────────────────────────────────────────────────

    public FrameworkElement Number(NumberRow row)
    {
        var step = row.Step ?? row.Name;
        var slider = new ValueSlider { Minimum = row.Minimum, Maximum = row.Maximum, Usual = row.Usual };
        if (row.IsLogarithmic)
            (slider.ToScale, slider.FromScale) = (Math.Log, Math.Exp);
        var box = new NumberBox { Minimum = row.Minimum, Maximum = row.Maximum, Decimals = row.Decimals, Step = row.Nudge, Format = row.Format, Parse = row.Parse, Suffix = row.Suffix, Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetName(box, row.Name);
        box.ToolTip = "Drag or click to edit";
        double pending = double.NaN;

        void Set(double value)
        {
            if (row.OnlyAtTheEnd) pending = value;
            else Change(() => row.Set(value));
        }

        void Finish()
        {
            if (row.OnlyAtTheEnd)
            {
                if (double.IsNaN(pending))
                    return;
                row.Set(pending);
                pending = double.NaN;
                session.CommitEdit(step);
            }
            else
                Commit(step);
        }

        slider.Changing += v =>
        {
            v = Math.Round(v, row.Decimals);
            box.Value = v;
            Set(v);
        };
        slider.Committed += Finish;
        box.Changing += v =>
        {
            slider.Value = v;
            Set(v);
        };
        box.Committed += Finish;
        Follow(() =>
        {
            if (!double.IsNaN(pending))
                return;
            double value = row.Get();
            slider.Value = value;
            // Rounding keeps the box quiet when the value comes back a hair different.
            box.Value = Math.Round(value, row.Decimals + 2);
        });

        string usual = row.Format?.Invoke(row.Usual) ?? row.Usual.ToString("N" + row.Decimals) + row.Suffix;
        var label = Label(row.Name, (row.Tip is null ? "" : row.Tip + "\n") + $"Double-click to go back to {usual}");
        label.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2)
                return;
            Set(row.Usual);
            Finish();
        };
        if (row.Keys is not { } keys)
            return Ui.Columns($"{LabelWidth},*,66", label, slider, box);
        var key = new KeyButton(keys);
        Follow(key.InvalidateVisual);
        return Ui.Columns($"{LabelWidth},*,66,22", label, slider, box, key);
    }

    // ── Choices ─────────────────────────────────────────────────────────────

    public FrameworkElement Choice<T>(string name, IEnumerable<T> values, Func<T, string> nameOf, Func<T> get, Action<T> set, string? step = null, string? tip = null)
    {
        var box = Ui.Choice(values, get(), nameOf, value =>
        {
            if (IsRefreshing)
                return;
            set(value);
            session.CommitEdit(step ?? name);
        });
        AutomationProperties.SetName(box, name);
        box.ToolTip = tip;
        Follow(() =>
        {
            var value = get();
            box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value));
        });
        return Ui.Columns($"{LabelWidth},*", Label(name, tip), box);
    }

    /// <summary>A few options side by side, all in view.</summary>
    public FrameworkElement Segments<T>(string name, IReadOnlyList<(T Value, string Name, IconKind Icon, string Tip)> options, Func<T> get, Action<T> set, string? step = null)
    {
        var bar = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        var group = Guid.NewGuid().ToString("N");
        foreach (var (value, text, icon, tip) in options)
        {
            var button = new RadioButton { Style = Ui.Style("Segment"), GroupName = group, Content = text.Length > 0 ? text : null, ToolTip = tip.Length > 0 ? tip : null, Padding = new Thickness(4, 2, 4, 2) };
            Look.SetIcon(button, icon);
            AutomationProperties.SetName(button, text.Length > 0 ? text : tip);
            button.Click += (_, _) =>
            {
                set(value);
                session.CommitEdit(step ?? name);
            };
            Follow(() => button.IsChecked = Equals(get(), value));
            bar.Children.Add(button);
        }
        var frame = new Border { Style = Ui.Style("SegmentBar"), Child = bar };
        return name.Length == 0 ? frame : Ui.Columns($"{LabelWidth},*", Label(name), frame);
    }

    public FrameworkElement Switch(string name, Func<bool> get, Action<bool> set, string? step = null, string? tip = null)
    {
        var box = Ui.Check(name, get(), value =>
        {
            set(value);
            session.CommitEdit(step ?? name);
        }, tip);
        Follow(() => box.IsChecked = get());
        return box;
    }

    // ── Text ────────────────────────────────────────────────────────────────

    /// <summary>A text field with its label above. Typing makes one undo step per pause.</summary>
    public TextBox Text(Func<string> get, Action<string> set, string step, string? hint = null, bool isParagraph = false)
    {
        var box = Ui.Field(get(), _ => { }, hint, isParagraph, step);
        box.TextChanged += (_, _) =>
        {
            if (IsRefreshing || box.Text == get())
                return;
            set(box.Text);
            session.CommitSoon(step);
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            session.FinishTyping();
            // What an undo changed while the cursor was here.
            Run(() => box.Text = get());
        };
        Follow(() =>
        {
            var value = get();
            // Never under the user's fingers: it would throw the cursor to the start.
            if (box.Text != value && !box.IsKeyboardFocusWithin)
                box.Text = value;
        });
        return box;
    }

    public FrameworkElement Labelled(string name, FrameworkElement control, bool isAbove = false)
    {
        if (AutomationProperties.GetName(control).Length == 0)
            AutomationProperties.SetName(control, name);
        return isAbove ? Ui.Column(3, Ui.Text(name, "Label"), control) : Ui.Columns($"{LabelWidth},*", Label(name), control);
    }

    // ── Colours ─────────────────────────────────────────────────────────────

    /// <param name="get">The colour in use; null when it follows <paramref name="standard"/>.</param>
    public FrameworkElement Colour(string name, Func<Color?> get, Action<Color?> set, Func<Color> standard, string standardName, IReadOnlyList<Color>? suggestions = null, Action? pick = null, bool hasOpacity = false)
    {
        var button = new ColorButton { Suggestions = suggestions ?? Array.Empty<Color>(), HasOpacity = hasOpacity };
        AutomationProperties.SetName(button, name);
        button.Changing += c => Change(() => set(c));
        button.Committed += () => Commit(name);
        if (pick is not null)
            button.PickRequested += pick;
        var reset = Ui.Button(null, () =>
        {
            set(null);
            session.Commit(name);
        }, IconKind.Reset, "SmallTool", $"Back to {standardName}");
        var state = Ui.Text("", "Small", margin: new Thickness(8, 0, 0, 0));
        state.VerticalAlignment = VerticalAlignment.Center;
        Follow(() =>
        {
            var own = get();
            button.Color = own ?? standard();
            state.Text = own is null ? standardName : "";
            reset.Visibility = own is null ? Visibility.Collapsed : Visibility.Visible;
        });
        return Ui.Columns($"{LabelWidth},Auto,*,Auto", Label(name), button, state, reset);
    }
}

/// <summary>The diamond next to a property that can change over time.</summary>
public sealed class KeyButton : FrameworkElement
{
    private readonly KeyRow _row;

    public KeyButton(KeyRow row)
    {
        _row = row;
        Width = 22;
        Height = 24;
        Cursor = Cursors.Hand;
        ToolTipService.SetInitialShowDelay(this, 450);
    }

    protected override void OnRender(DrawingContext c)
    {
        var state = _row.State();
        ToolTip = state switch
        {
            KeyState.Here => "Remove keyframe",
            KeyState.Animated => "Add keyframe",
            KeyState.Unavailable => "Playhead is outside the clip",
            _ => "Animate from here"
        };
        c.DrawRectangle(Palette.Clear, null, new Rect(RenderSize));
        double x = Math.Round(ActualWidth / 2) + 0.5, y = Math.Round(ActualHeight / 2) + 0.5, r = 5;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(x, y - r), true, true);
            g.PolyLineTo(new[] { new Point(x + r, y), new Point(x, y + r), new Point(x - r, y) }, true, false);
        }
        shape.Freeze();
        var brush = state switch { KeyState.Here or KeyState.Animated => Palette.AccentLight, _ => IsMouseOver ? Palette.Text : Palette.TextFaint };
        c.PushOpacity(state == KeyState.Unavailable ? 0.35 : 1);
        c.DrawGeometry(state == KeyState.Here ? brush : Palette.Clear, new Pen(brush, 1.3), shape);
        c.Pop();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsMouseOverProperty)
            InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_row.State() != KeyState.Unavailable)
            _row.Toggle();
        InvalidateVisual();
    }
}
