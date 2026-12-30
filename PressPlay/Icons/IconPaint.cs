using System.Windows;
using System.Windows.Media;
using PressPlay.Themes;

namespace PressPlay.Icons;

/// <summary>
/// The material of the icons: lines and solid pieces of metal, and areas lacquered in the colour of the thing they
/// stand for, all with a thread of shadow under them.
/// </summary>
public static class IconPaint
{
    private static readonly Color Blue = C("#4E9BEA"), Sky = C("#4CC4E8"), Amber = C("#F2B036"), Orange = C("#F0843A"), Green = C("#58B957"), Red = C("#E2503F"), Violet = C("#9C5FF2"), Pink = C("#DC6CA6"), Brown = C("#B98A55"), Steel = C("#8A93A3");

    private static readonly Dictionary<IconKind, Color> Lacquer = new();

    static IconPaint()
    {
        void Set(Color color, params IconKind[] kinds)
        {
            foreach (var kind in kinds) Lacquer[kind] = color;
        }
        Set(Blue, IconKind.Media, IconKind.Film, IconKind.Picture, IconKind.Image, IconKind.Video, IconKind.Save, IconKind.SaveAs, IconKind.Info, IconKind.Help, IconKind.Television, IconKind.Globe, IconKind.Person, IconKind.Table, IconKind.Text, IconKind.Rectangle, IconKind.Ellipse,
            IconKind.AlignLeft, IconKind.AlignCenter, IconKind.AlignRight, IconKind.AlignTop, IconKind.AlignMiddle, IconKind.AlignBottom, IconKind.SpreadAcross, IconKind.SpreadDown, IconKind.Bold, IconKind.Calendar, IconKind.Insert, IconKind.FrameGrab);
        Set(Sky, IconKind.Freeze, IconKind.Captions, IconKind.Droplet, IconKind.SafeAreas, IconKind.Soundbite, IconKind.Chat, IconKind.Speed, IconKind.Phone, IconKind.Clock, IconKind.Search, IconKind.Compare);
        Set(Amber, IconKind.Rundown, IconKind.Open, IconKind.Folder, IconKind.Lock, IconKind.LockOpen, IconKind.Warning, IconKind.Rights, IconKind.Tag, IconKind.Sun, IconKind.Quote, IconKind.Solo, IconKind.Headline, IconKind.SourceCredit, IconKind.Edit, IconKind.New, IconKind.Duplicate, IconKind.Paste, IconKind.Keyframe, IconKind.KeyframeAdd);
        Set(Orange, IconKind.Graphics, IconKind.LowerThird, IconKind.Title, IconKind.Ticker, IconKind.Credits, IconKind.Figure, IconKind.BulletList, IconKind.Logo, IconKind.Overwrite, IconKind.Location, IconKind.Teleprompter);
        Set(Green, IconKind.Preflight, IconKind.Done, IconKind.ChromaKey, IconKind.Import, IconKind.Verify, IconKind.Shield, IconKind.Ambience, IconKind.Voice, IconKind.Audio, IconKind.Speaker, IconKind.Fingerprint, IconKind.Chip);
        Set(Red, IconKind.Marker, IconKind.Magnet, IconKind.Error, IconKind.Embargo, IconKind.SpeakerMuted, IconKind.Camera, IconKind.Target, IconKind.Antenna, IconKind.Export);
        Set(Violet, IconKind.Looks, IconKind.Transition, IconKind.Palette, IconKind.Wand, IconKind.Pixelate, IconKind.SquareFrame, IconKind.Crop);
        Set(Pink, IconKind.Music);
        Set(Amber, IconKind.RowBlock, IconKind.Outline);
        Set(Green, IconKind.RowAdd);
        Set(Blue, IconKind.RowUp, IconKind.RowDown, IconKind.Columns);
        Set(Brown, IconKind.Package, IconKind.Archive);
        Set(Steel, IconKind.Trash, IconKind.Settings, IconKind.Print, IconKind.Keyboard, IconKind.Copy, IconKind.Eye, IconKind.EyeOff, IconKind.Table, IconKind.Report, IconKind.History, IconKind.DetachAudio, IconKind.Razor, IconKind.Split, IconKind.TrimStart, IconKind.TrimEnd);
    }

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public sealed record Paint(Brush Metal, Brush Tone);

    private static readonly Dictionary<(Color, Color?, bool), Paint> Mixed = new();

    /// <summary>What an icon is painted with, depending on the colour of the text around it.</summary>
    /// <param name="tone">A colour for the areas other than the one of the icon.</param>
    public static Paint Of(IconKind kind, Color color, Color? tone = null)
    {
        // A state, such as an error or something that is on, is told by the colour of the whole icon.
        bool isNeutral = Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B)) < 24;
        Color? area = tone ?? (isNeutral && Lacquer.TryGetValue(kind, out var own) ? own : null);
        lock (Mixed)
        {
            if (Mixed.TryGetValue((color, area, isNeutral), out var paint))
                return paint;
            var metal = Gradient(Palette.Lighter(color, 0.5), Palette.Darker(color, 0.16));
            var fill = area is { } a ? Gradient(Palette.Lighter(a, 0.32), Palette.Darker(a, 0.24)) : Gradient(Fade(color, 0.5), Fade(color, 0.14));
            if (Mixed.Count > 300) Mixed.Clear();
            return Mixed[(color, area, isNeutral)] = new Paint(metal, fill);
        }
    }

    private static Color Fade(Color color, double opacity) => Color.FromArgb((byte)(color.A * opacity), color.R, color.G, color.B);

    /// <summary>From the top to the bottom of the grid, whatever the size of the piece.</summary>
    private static Brush Gradient(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 3), new Point(0, 21)) { MappingMode = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }
}
