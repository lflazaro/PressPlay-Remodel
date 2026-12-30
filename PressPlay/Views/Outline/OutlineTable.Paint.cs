using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Themes;

namespace PressPlay.Views.Outline;

public sealed partial class OutlineTable
{
    private enum Ink { Plain, Strong, Figure, StrongFigure, Mark, Head }

    private static readonly Typeface Normal = new(Palette.Body, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Heavy = new(Palette.Body, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), Fat = new(Palette.Body, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush Even = Palette.Make("#303237"), Odd = Palette.Make("#2A2C30"), Rule = Palette.Make("#1A1B1E"), RuleLight = Palette.Make("#12FFFFFF"), Worked = Palette.Make("#979DA9"), Off = Palette.Make("#7C818C");
    private static readonly Brush ChosenTone = Bevel.Down("#6E9C52FF", "#4A7F3BDD"), ChosenAsleep = Bevel.Down("#409FA6B4", "#2A9FA6B4");
    private static readonly Brush BlockBody = Bevel.Down(("#D59A52", 0), ("#B97A33", 0.5), ("#A66A26", 0.5), ("#B07430", 1)), TotalBody = Bevel.Down(("#B5652C", 0), ("#97501E", 0.5), ("#853F12", 0.5), ("#8E4718", 1));
    private static readonly Brush Light = Palette.Make("#46FFFFFF"), Glow = Palette.Make("#1EFFFFFF");
    private static readonly Pen Frame = MakePen(Palette.AccentLight, 2), FrameAsleep = MakePen(Palette.TextFaint, 1);
    private static readonly Color OffColor = ((SolidColorBrush)Palette.Make("#6A6F78")).Color;
    private static readonly Dictionary<Color, Brush> Tints = new();

    private readonly Dictionary<(string, Ink, Brush, int, bool), FormattedText> _texts = new();
    private double _dpi;

    private static Pen MakePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private FormattedText Words(string text, Ink ink, Brush brush, double width = 4000, bool isStruck = false)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (dpi != _dpi || _texts.Count > 3000)
        {
            _texts.Clear();
            _dpi = dpi;
        }
        var key = (text, ink, brush, (int)width, isStruck);
        if (_texts.TryGetValue(key, out var made))
            return made;
        var (face, size) = ink switch { Ink.Strong => (Heavy, 12), Ink.StrongFigure => (Heavy, 12), Ink.Mark => (Fat, 10), Ink.Head => (Heavy, 10.5), _ => (Normal, 12.0) };
        made = new FormattedText(text.ReplaceLineEndings(" "), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, null, TextFormattingMode.Display, dpi) { MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (isStruck) made.SetTextDecorations(TextDecorations.Strikethrough);
        return _texts[key] = made;
    }

    private enum Side { Left, Center, Right }

    /// <summary>Writes in a cell.</summary>
    /// <param name="isCut">With the shadow of what is engraved in metal.</param>
    private void Write(DrawingContext c, string text, Rect cell, Ink ink, Brush brush, Side side = Side.Left, bool isCut = false, bool isStruck = false, double margin = 7)
    {
        double width = cell.Width - 2 * margin;
        if (text.Length == 0 || width < 4)
            return;
        var words = Words(text, ink, brush, width, isStruck);
        double x = side switch { Side.Left => cell.X + margin, Side.Right => cell.Right - margin - words.Width, _ => cell.X + (cell.Width - words.Width) / 2 };
        var at = new Point(Math.Round(x), Math.Round(cell.Y + (cell.Height - words.Height) / 2));
        if (isCut) c.DrawText(Words(text, ink, Palette.TextShadow, width, isStruck), new Point(at.X, at.Y - 1));
        c.DrawText(words, at);
    }

    private static Side SideOf(OutlineColumn column) => column.IsFigure ? Side.Right : column.Field is OutlineField.Number or OutlineField.Kind ? Side.Center : Side.Left;

    private static Brush TintOf(Color color)
    {
        if (!Tints.TryGetValue(color, out var brush))
        {
            var tint = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B));
            tint.Freeze();
            Tints[color] = brush = tint;
        }
        return brush;
    }

    // ── The headings ────────────────────────────────────────────────────────

    private void PaintHead(DrawingContext c, Size size)
    {
        double px = Bevel.Pixel(_head);
        Bevel.Strip(c, new Rect(size), default, Bevel.Header, px);
        Across(c, size, column =>
        {
            var cell = new Rect(LeftOf(column), 0, column.Actual, size.Height - px);
            // A lamp needs no name.
            if (column.Actual > 30 || column.Field == OutlineField.Number)
                Write(c, NameOf(column).ToUpperInvariant(), cell, Ink.Head, Palette.Text, SideOf(column), isCut: true, margin: column.Field is OutlineField.Number or OutlineField.Kind ? 2 : 7);
            Bevel.Groove(c, new Point(Math.Round(cell.Right) - px, 3), size.Height - 7, true, px);
        });
    }

    private string NameOf(OutlineColumn column) => column.Field switch
    {
        OutlineField.Planned when _isCompact => "Time",
        OutlineField.Start when IsClock => "On air",
        _ => column.Name
    };

    /// <summary>Paints what scrolls sideways and then, on their own ground, the columns that stay.</summary>
    private void Across(DrawingContext c, Size size, Action<OutlineColumn> paint)
    {
        if (_frozen > 0) c.PushClip(new RectangleGeometry(new Rect(_frozen, 0, Math.Max(0, size.Width - _frozen), size.Height)));
        foreach (var column in Seen.Where(s => !IsStill(s) && LeftOf(s) < size.Width && LeftOf(s) + s.Actual > _frozen)) paint(column);
        if (_frozen <= 0)
            return;
        c.Pop();
        foreach (var column in Seen.Where(IsStill)) paint(column);
    }

    // ── The sheet ───────────────────────────────────────────────────────────

    private void PaintBody(DrawingContext c, Size size)
    {
        double px = Bevel.Pixel(_body);
        c.DrawRectangle(Odd, null, new Rect(size));
        // The sheet goes on, empty, down to the end of the window.
        for (int i = Math.Max(0, (int)(_y / RowHeight)); i * RowHeight - _y < size.Height; i++)
        {
            double top = Math.Round(i * RowHeight - _y);
            var whole = new Rect(0, top, size.Width, RowHeight);
            if (i < _rows.Count)
                PaintRow(c, i, whole, size, px);
            else
            {
                if (i % 2 == 0) c.DrawRectangle(Even, null, whole);
                Across(c, size, column =>
                {
                    var cell = new Rect(LeftOf(column), top, column.Actual, RowHeight);
                    if (i == _rows.Count && column.Field == OutlineField.Number) PaintNumber(c, cell, "+", _isOnNew, px);
                    else PaintRules(c, cell, px);
                });
                if (i == _rows.Count)
                {
                    if (ColumnOf(OutlineField.Title) is { } title && !(_isOnNew && _body.IsKeyboardFocused)) Write(c, "New row", CellOf(i, title), Ink.Plain, Off);
                    if (_isOnNew) PaintFrame(c, i, px);
                }
            }
        }
        if (_frozen > 0 && _x > 0)
            c.DrawRectangle(EdgeShade, null, new Rect(_frozen, 0, 7, size.Height));
        c.DrawRectangle(TopShade, null, new Rect(0, 0, size.Width, 5));
        if (_drop >= 0)
        {
            double y = Math.Round(_drop * RowHeight - _y);
            c.DrawRectangle(Palette.LineStrong, null, new Rect(0, y - 2, size.Width, 4));
            c.DrawRectangle(Palette.AccentLight, null, new Rect(0, y - 1, size.Width, 2));
        }
    }

    private static readonly Brush TopShade = Bevel.Down("#80000000", "#00000000"), EdgeShade = MakeEdge();

    private static Brush MakeEdge()
    {
        var brush = new LinearGradientBrush(Color.FromArgb(120, 0, 0, 0), Colors.Transparent, 0);
        brush.Freeze();
        return brush;
    }

    private static void PaintRules(DrawingContext c, Rect cell, double px)
    {
        c.DrawRectangle(Rule, null, new Rect(Math.Round(cell.Right) - px, cell.Y, px, cell.Height));
        c.DrawRectangle(Rule, null, new Rect(cell.X, cell.Bottom - px, cell.Width, px));
        c.DrawRectangle(RuleLight, null, new Rect(cell.X, cell.Y, cell.Width, px));
    }

    private void PaintRow(DrawingContext c, int index, Rect whole, Size size, double px)
    {
        var (part, line) = (_rows[index].Part, _rows[index].Line);
        bool isChosen = _chosen.Contains(part.Id), isAwake = _body.IsKeyboardFocused || _editing is not null;
        if (part.IsBlock)
        {
            c.DrawRectangle(BlockBody, null, whole);
            c.DrawRectangle(Light, null, new Rect(0, whole.Y, whole.Width, px));
            c.DrawRectangle(Rule, null, new Rect(0, whole.Bottom - px, whole.Width, px));
        }
        else
        {
            c.DrawRectangle(index % 2 == 0 ? Even : Odd, null, whole);
            if (!part.IsFloated) c.DrawRectangle(TintOf(Palette.Of(part.Kind).Color), null, whole);
        }
        if (isChosen)
        {
            // Violet over amber would be neither.
            if (part.IsBlock) c.DrawRectangle(Glow, null, whole);
            else if (_isCompact) c.DrawRectangle(isAwake ? Bevel.Chosen.Body : ChosenAsleep, null, whole);
            else c.DrawRectangle(isAwake ? ChosenTone : ChosenAsleep, null, whole);
        }
        if (_over == index)
            c.DrawRectangle(ChosenTone, null, whole);

        Across(c, size, column =>
        {
            var cell = new Rect(LeftOf(column), whole.Y, column.Actual, RowHeight);
            if (column.Field == OutlineField.Number)
            {
                PaintNumber(c, cell, part.IsBlock ? "" : line.Number.ToString(), isChosen, px);
                if (part.IsBlock) PaintArrow(c, new Point(cell.X + cell.Width / 2, cell.Y + RowHeight / 2), _folded.Contains(part.Id));
                else if (part.Id == _playing) PaintPlaying(c, cell);
                return;
            }
            if (!part.IsBlock) PaintRules(c, cell, px);
            PaintCell(c, _rows[index], column, cell, isChosen && isAwake, px);
        });
        if (index == _index && !_isOnNew) PaintFrame(c, index, px);
    }

    /// <summary>The number of the row, on the metal of the edge.</summary>
    private void PaintNumber(DrawingContext c, Rect cell, string number, bool isChosen, double px)
    {
        c.DrawRectangle(isChosen ? Bevel.Chosen.Body : Bevel.Section, null, cell);
        c.DrawRectangle(Light, null, new Rect(cell.X, cell.Y, cell.Width, px));
        c.DrawRectangle(Rule, null, new Rect(cell.X, cell.Bottom - px, cell.Width, px));
        c.DrawRectangle(Rule, null, new Rect(Math.Round(cell.Right) - px, cell.Y, px, cell.Height));
        Write(c, number, cell, Ink.Figure, number == "+" ? Palette.TextFaint : Palette.Text, Side.Center, isCut: true, margin: 1);
    }

    /// <summary>The row whose part is on the viewer.</summary>
    private static void PaintPlaying(DrawingContext c, Rect cell)
    {
        double x = cell.X + 3, y = cell.Y + cell.Height / 2;
        var arrow = new StreamGeometry();
        using (var g = arrow.Open())
        {
            g.BeginFigure(new Point(x, y - 4), true, true);
            g.PolyLineTo(new Point[] { new(x + 6, y), new(x, y + 4) }, false, false);
        }
        arrow.Freeze();
        c.DrawGeometry(Palette.Display, null, arrow);
    }

    private static void PaintArrow(DrawingContext c, Point center, bool isFolded)
    {
        var arrow = new StreamGeometry();
        using (var g = arrow.Open())
        {
            g.BeginFigure(isFolded ? new Point(center.X - 2.5, center.Y - 5) : new Point(center.X - 5, center.Y - 2.5), true, true);
            g.PolyLineTo(isFolded ? new Point[] { new(center.X + 3.5, center.Y), new(center.X - 2.5, center.Y + 5) } : new Point[] { new(center.X + 5, center.Y - 2.5), new(center.X, center.Y + 3.5) }, false, false);
        }
        arrow.Freeze();
        c.DrawGeometry(Palette.Text, null, arrow);
    }

    private void PaintFrame(DrawingContext c, int index, double px)
    {
        bool isAwake = _body.IsKeyboardFocused;
        if (_isCompact)
        {
            if (isAwake) c.DrawRectangle(null, FrameAsleep, Bevel.Inset(new Rect(0, Math.Round(index * RowHeight - _y), _body.ActualWidth, RowHeight - px), 0.5));
            return;
        }
        if (ColumnOf(_field) is not { } column || _editing is not null)
            return;
        var cell = CellOf(index, column);
        if (!IsStill(column) && _frozen > 0 && cell.X < _frozen - 1)
            return;
        c.DrawRectangle(null, isAwake ? Frame : FrameAsleep, Bevel.Inset(new Rect(cell.X, Math.Round(cell.Y), cell.Width - px, cell.Height - px), isAwake ? 1 : 0.5));
    }

    private void PaintCell(DrawingContext c, Row row, OutlineColumn column, Rect cell, bool isLit, double px)
    {
        var (part, line) = (row.Part, row.Line);
        var (text, isOwn) = row.Cell(column.Field);
        if (part.IsBlock)
        {
            switch (column.Field)
            {
                case OutlineField.Kind: Write(c, text, cell, Ink.Mark, Brushes.White, Side.Center, isCut: true, margin: 3); break;
                case OutlineField.Title: Write(c, text, cell, Ink.Strong, Brushes.White, isCut: true); break;
                case OutlineField.Planned when _isCompact: Write(c, line.Seconds > 0 ? TimeCode.FormatShort(line.Seconds) : "", cell, Ink.StrongFigure, Brushes.White, Side.Right, isCut: true); break;
                case OutlineField.Start: Write(c, StartOf(line), cell, Ink.Figure, Brushes.White, Side.Right, isCut: true); break;
                case OutlineField.Planned or OutlineField.Actual: Write(c, text, cell, Ink.StrongFigure, Brushes.White, Side.Right, isCut: true); break;
                default: Write(c, text, cell, Ink.Plain, Brushes.White, isCut: true); break;
            }
            return;
        }

        bool isOut = part.IsFloated;
        Brush own = isOut ? Off : isLit ? Palette.Text : Palette.TextSoft, worked = isOut ? Off : isLit ? Palette.TextSoft : Worked;
        switch (column.Field)
        {
            case OutlineField.Kind:
                var chip = new Rect(Math.Round(cell.X) + 4, Math.Round(cell.Y) + 4, Math.Max(8, Math.Round(cell.Width) - 9), RowHeight - 8);
                Bevel.Raised(c, chip, new CornerRadius(3), Bevel.Of(isOut ? OffColor : Palette.Of(part.Kind).Color), px, isEtched: false);
                Write(c, text, new Rect(chip.X, chip.Y - px, chip.Width, chip.Height), Ink.Mark, Brushes.White, Side.Center, isCut: true, margin: 2);
                break;
            case OutlineField.Title:
                bool hasTitle = text.Trim().Length > 0, hasScript = part.Script.Trim().Length > 0 && cell.Width > 90;
                Write(c, hasTitle ? text : RundownNames.NameOf(part.Kind), hasScript ? new Rect(cell.X, cell.Y, cell.Width - 16, cell.Height) : cell, Ink.Strong, isOut ? Off : hasTitle ? Palette.Text : worked, isStruck: isOut);
                if (hasScript)
                {
                    c.PushTransform(new TranslateTransform(Math.Round(cell.Right) - 19, Math.Round(cell.Y) + 7));
                    IconLibrary.Draw(c, IconKind.TextLeft, 12, worked, hasRelief: false);
                    c.Pop();
                }
                break;
            case OutlineField.Planned when _isCompact:
                Write(c, line.Seconds > 0 ? TimeCode.FormatShort(line.Seconds) : "", cell, Ink.Figure, line.IsLong && !isLit ? Palette.Warn : part.IsPlaced ? own : worked, Side.Right);
                break;
            case OutlineField.Planned: Write(c, text, cell, Ink.Figure, isOwn ? own : worked, Side.Right); break;
            case OutlineField.Actual: Write(c, text, cell, line.IsLong ? Ink.StrongFigure : Ink.Figure, line.IsLong ? Palette.Warn : own, Side.Right); break;
            case OutlineField.Start: Write(c, StartOf(line), cell, Ink.Figure, worked, Side.Right); break;
            case OutlineField.Status:
                bool isNarrow = cell.Width < 50;
                Bevel.Lamp(c, new Point(Math.Round(cell.X + (isNarrow ? cell.Width / 2 : 13)), Math.Round(cell.Y + RowHeight / 2)), 4.5, isOut ? null : Palette.Of(part.Status), px);
                if (!isNarrow) Write(c, isOut ? "Floated" : text, new Rect(cell.X + 17, cell.Y, cell.Width - 17, cell.Height), Ink.Plain, part.Status == SegmentStatus.ToDo ? worked : own);
                break;
            default: Write(c, text, cell, Ink.Plain, isOwn ? own : worked); break;
        }
    }

    // ── The total ───────────────────────────────────────────────────────────

    private void PaintFoot(DrawingContext c, Size size)
    {
        double px = Bevel.Pixel(this);
        c.DrawRectangle(TotalBody, null, new Rect(size));
        c.DrawRectangle(Rule, null, new Rect(0, 0, size.Width, px));
        c.DrawRectangle(Light, null, new Rect(0, px, size.Width, px));
        Across(c, size, column =>
        {
            var cell = new Rect(LeftOf(column), px, column.Actual, size.Height - px);
            var text = column.Field switch
            {
                OutlineField.Title => "Total",
                OutlineField.Planned => TimeCode.FormatShort(_times.Planned),
                OutlineField.Actual => _times.Placed > 0 ? TimeCode.FormatShort(_times.Placed) : "",
                OutlineField.Start => IsClock ? ClockOf(_times.Lines.Where(l => !l.Part.IsFloated && !l.Part.IsBlock).Sum(l => l.Seconds)) : TimeCode.FormatShort(_times.Expected),
                _ => ""
            };
            Write(c, text, cell, column.Field == OutlineField.Title ? Ink.Strong : Ink.StrongFigure, Brushes.White, SideOf(column), isCut: true);
        });
    }
}
