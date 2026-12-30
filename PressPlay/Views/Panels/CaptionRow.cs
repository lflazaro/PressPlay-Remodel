using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using PressPlay.Captions;
using PressPlay.Controls;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Panels;

/// <summary>One caption in the list. The list reuses the rows that scroll out of view.</summary>
public sealed class CaptionRow : Border
{
    private readonly TextBlock _time = Ui.Text("", "Figures", Palette.TextFaint), _warning = Ui.Text("", "Small", Palette.Warn, wraps: true);
    private readonly TextBox _text = new() { TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Background = Palette.Clear, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2), MinHeight = 24 };
    private CaptionTrackItem? _item;
    private CaptionsPanel? _panel;
    private bool _isFilling;

    public CaptionRow()
    {
        _time.Margin = new Thickness(0, 4, 0, 0);
        _time.FontSize = 11.5;
        _warning.Margin = new Thickness(6, 0, 4, 3);
        AutomationProperties.SetName(_text, "Text of the caption");
        var remove = Ui.Button(null, () => { if (_item is not null) Panel?.Remove(_item); }, IconKind.Close, "SmallTool", "Remove");
        remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Focusable = false;
        remove.Visibility = Visibility.Hidden;
        Background = Palette.Clear;
        Child = Ui.Columns("44,*,Auto", _time, Ui.Column(0, _text, _warning), remove);
        MouseEnter += (_, _) => remove.Visibility = Visibility.Visible;
        MouseLeave += (_, _) => remove.Visibility = Visibility.Hidden;

        DataContextChanged += (_, _) => Take(DataContext as CaptionTrackItem);
        Unloaded += (_, _) => Take(null);
        Loaded += (_, _) => Take(DataContext as CaptionTrackItem);
        _time.Cursor = Cursors.Hand;
        _time.MouseLeftButtonDown += (_, _) => { if (_item is not null) Panel?.GoToCaption(_item); };
        _text.GotKeyboardFocus += (_, _) => { if (_item is not null) Panel?.Started(_item); };
        _text.LostKeyboardFocus += (_, _) => Panel?.Stopped();
        _text.TextChanged += (_, _) =>
        {
            if (_isFilling || _item is null)
                return;
            _item.Text = _text.Text.ReplaceLineEndings("\n");
            Panel?.Typed();
        };
        _text.PreviewKeyDown += OnKey;
    }

    private CaptionsPanel? Panel => _panel ??= Ui.ParentOf<CaptionsPanel>(this);

    private void Take(CaptionTrackItem? item)
    {
        if (_item is not null) _item.PropertyChanged -= Follow;
        _item = item;
        if (item is null)
            return;
        item.PropertyChanged += Follow;
        Fill();
    }

    private void Follow(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CaptionTrackItem.Text) or nameof(TrackItemBase.Position) or nameof(TrackItemBase.Length))
            Fill();
    }

    private void Fill()
    {
        if (_item is null)
            return;
        double fps = Panel?.Fps ?? 25;
        _isFilling = true;
        if (_text.Text.ReplaceLineEndings("\n") != _item.Text) _text.Text = _item.Text;
        _isFilling = false;
        _time.Text = TimeCode.FormatShort(FrameRates.ToSeconds(_item.Position, fps));
        var (words, isProblem) = CaptionRules.Describe(_item.Text, FrameRates.ToSeconds(_item.Length, fps));
        _warning.Text = words;
        _warning.Visibility = isProblem ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = null;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_item is null || Panel is null)
            return;
        bool isControl = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.Enter && isControl) Panel.Split(_item, _text.CaretIndex);
        else if (e.Key == Key.Space && isControl) Panel.Listen(_item);
        else if (e.Key == Key.Back && isControl && _text is { CaretIndex: 0, SelectionLength: 0 }) Panel.JoinWithPrevious(_item);
        else if (e.Key is Key.Down or Key.Up && isControl) Panel.FocusNext(_item, e.Key == Key.Down ? 1 : -1);
        else return;
        e.Handled = true;
    }

    public void FocusText()
    {
        _text.Focus();
        _text.CaretIndex = _text.Text.Length;
    }
}
