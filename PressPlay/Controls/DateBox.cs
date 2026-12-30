using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PressPlay.Icons;
using PressPlay.Themes;

namespace PressPlay.Controls;

/// <summary>A date with its time, written by hand or chosen from a month.</summary>
public sealed class DateBox : Border
{
    private readonly TextBox _text = new();
    private readonly Popup _popup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, VerticalOffset = 3 };
    private DateTime? _value;
    private DateTime _month;

    /// <summary>Time used when only the day is given.</summary>
    public TimeSpan UsualTime { get; set; } = new(21, 0, 0);

    public event Action? Changed;

    public DateTime? Value
    {
        get => _value;
        set
        {
            _value = value;
            _text.Text = value is { } v ? v.ToString("ddd d MMM yyyy, H:mm", CultureInfo.CurrentCulture) : "";
        }
    }

    public DateBox()
    {
        var open = Ui.Button(null, ToggleCalendar, IconKind.Calendar, "SmallTool", "Choose the day");
        open.Margin = new Thickness(4, 0, 0, 0);
        Look.SetHint(_text, "No date");
        Child = Ui.Columns("*,Auto", _text, open);
        _popup.PlacementTarget = _text;
        _text.LostKeyboardFocus += (_, _) => Read();
        _text.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                Read();
        };
    }

    private void Set(DateTime? value)
    {
        bool isNew = value != _value;
        Value = value;
        if (isNew)
            Changed?.Invoke();
    }

    private void Read()
    {
        var text = _text.Text.Trim();
        if (_value is { } v && text == v.ToString("ddd d MMM yyyy, H:mm", CultureInfo.CurrentCulture))
            return;
        if (text.Length == 0)
            Set(null);
        else if (TryParse(text, UsualTime, out var date))
            Set(date);
        else
            Value = _value;
    }

    /// <summary>Understands dates as people write them, with or without the time or the year; also "today" and "tomorrow".</summary>
    public static bool TryParse(string text, TimeSpan usualTime, out DateTime date)
    {
        text = text.Trim();
        foreach (var (word, days) in new[] { ("today", 0), ("tomorrow", 1) })
            if (text.StartsWith(word, StringComparison.OrdinalIgnoreCase))
            {
                date = DateTime.Today.AddDays(days) + usualTime;
                var rest = text[word.Length..].Trim(' ', ',');
                if (rest.Length > 0 && TimeSpan.TryParse(rest, CultureInfo.CurrentCulture, out var time))
                    date = date.Date + time;
                return true;
            }
        if (!DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out date) && !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date))
            return false;
        if (date.TimeOfDay == TimeSpan.Zero && !text.Contains(':'))
            date += usualTime;
        return true;
    }

    private void ToggleCalendar()
    {
        var day = (_value ?? DateTime.Today).Date;
        _month = new DateTime(day.Year, day.Month, 1);
        ShowMonth();
        _popup.IsOpen = true;
    }

    private void ShowMonth()
    {
        var culture = CultureInfo.CurrentCulture.DateTimeFormat;
        var title = Ui.Text(_month.ToString("MMMM yyyy", CultureInfo.CurrentCulture), "Subtitle");
        (title.HorizontalAlignment, title.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        var days = new UniformGrid { Columns = 7, Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < 7; i++)
        {
            var name = Ui.Text(culture.ShortestDayNames[((int)culture.FirstDayOfWeek + i) % 7], "Small");
            name.HorizontalAlignment = HorizontalAlignment.Center;
            days.Children.Add(name);
        }
        var first = _month.AddDays(-(((int)_month.DayOfWeek - (int)culture.FirstDayOfWeek + 7) % 7));
        for (int i = 0; i < 42; i++)
        {
            var day = first.AddDays(i);
            var button = Ui.Button(day.Day.ToString(CultureInfo.CurrentCulture), () =>
            {
                _popup.IsOpen = false;
                Set(day + (_value?.TimeOfDay ?? UsualTime));
            }, style: "Quiet", tip: day.ToString("D", CultureInfo.CurrentCulture));
            (button.Width, button.Height, button.MinHeight, button.Padding, button.Margin) = (30, 26, 26, new Thickness(0), new Thickness(1));
            button.Opacity = day.Month == _month.Month ? 1 : 0.4;
            if (day == _value?.Date) Look.SetPlate(button, PlateKind.Accent);
            else if (day == DateTime.Today) Look.SetPlate(button, PlateKind.Button);
            days.Children.Add(button);
        }
        var none = Ui.Button("No date", () =>
        {
            _popup.IsOpen = false;
            Set(null);
        }, style: "Quiet");
        none.HorizontalAlignment = HorizontalAlignment.Left;
        _popup.Child = new Plate
        {
            Kind = PlateKind.Popup, CornerRadius = new CornerRadius(5), Padding = new Thickness(10),
            Child = Ui.Column(2, Ui.Columns("Auto,*,Auto", Ui.Button(null, () => Turn(-1), IconKind.ChevronLeft, "SmallTool", "Previous month"), title, Ui.Button(null, () => Turn(1), IconKind.ChevronRight, "SmallTool", "Next month")), days, none)
        };
    }

    private void Turn(int months)
    {
        _month = _month.AddMonths(months);
        ShowMonth();
    }
}
