using System.Windows.Media;
using PressPlay.Models;

namespace PressPlay.Themes;

/// <summary>
/// The colours of the program: a console of grey metal with sunken screens, the glossy violet of the logo for what is
/// chosen or active, and the red of a camera's tally light only for what is being recorded. How they are put on the
/// plates, the buttons and the grooves is in <see cref="Bevel"/>.
/// </summary>
public static class Palette
{
    public static readonly SolidColorBrush Clear = Make("#00000000");

    // Surfaces, from the back to the front
    public static readonly SolidColorBrush Desk = Make("#141517");
    public static readonly SolidColorBrush Bg0 = Make("#1D1E21");
    public static readonly SolidColorBrush Bg1 = Make("#3E4045");
    public static readonly SolidColorBrush Bg2 = Make("#4A4D53");
    public static readonly SolidColorBrush Bg3 = Make("#5A5E65");
    public static readonly SolidColorBrush Bg4 = Make("#70757E");
    public static readonly SolidColorBrush Field = Make("#1F2023");
    public static readonly SolidColorBrush Popup = Make("#34363B");

    /// <summary>A cut in the metal, and the edge of something.</summary>
    public static readonly SolidColorBrush Line = Make("#28292D");
    public static readonly SolidColorBrush LineStrong = Make("#0F1012");

    /// <summary>The light on the far side of a cut.</summary>
    public static readonly SolidColorBrush Etch = Make("#1EFFFFFF");
    public static readonly SolidColorBrush TextShadow = Make("#A0000000");

    public static readonly SolidColorBrush Text = Make("#F3F4F6");
    public static readonly SolidColorBrush TextSoft = Make("#D3D6DC");
    public static readonly SolidColorBrush TextFaint = Make("#AEB2BB");
    public static readonly SolidColorBrush OnAccent = Make("#FFFFFF");

    public static readonly SolidColorBrush Accent = Make("#944AF2");
    public static readonly SolidColorBrush AccentHover = Make("#A968FF");
    public static readonly SolidColorBrush AccentDown = Make("#7733CF");
    public static readonly SolidColorBrush AccentTone = Make("#3A9C52FF");

    /// <summary>The accent on dark surfaces, for lines and icons that need to be read.</summary>
    public static readonly SolidColorBrush AccentLight = Make("#D2AEFF");

    /// <summary>Recording.</summary>
    public static readonly SolidColorBrush Tally = Make("#E5392C");
    public static readonly SolidColorBrush TallyTone = Make("#38E5392C");

    /// <summary>The figures of a tape deck.</summary>
    public static readonly SolidColorBrush Display = Make("#7DF3DC");
    public static readonly SolidColorBrush DisplayOff = Make("#157DF3DC");

    public static readonly SolidColorBrush Focus = Make("#C9A2FF");
    public static readonly SolidColorBrush Selection = Make("#FFFFFF");
    public static readonly SolidColorBrush Hover = Make("#1CFFFFFF");
    public static readonly SolidColorBrush Pressed = Make("#30000000");
    public static readonly SolidColorBrush Shade = Make("#8C0B0D11");

    public static readonly SolidColorBrush Good = Make("#5CD68F");
    public static readonly SolidColorBrush Warn = Make("#FFC24A");
    public static readonly SolidColorBrush Bad = Make("#FF8576");
    public static readonly SolidColorBrush Note = Make("#86BAFF");
    public static readonly SolidColorBrush GoodTone = Make("#265CD68F");
    public static readonly SolidColorBrush WarnTone = Make("#26FFC24A");
    public static readonly SolidColorBrush BadTone = Make("#26FF8576");
    public static readonly SolidColorBrush NoteTone = Make("#2686BAFF");

    // Tracks
    public static readonly SolidColorBrush Picture = Make("#4C8FD8");
    public static readonly SolidColorBrush Graphics = Make("#D9963A");
    public static readonly SolidColorBrush Voice = Make("#3FAE84");
    public static readonly SolidColorBrush Sync = Make("#45A5BD");
    public static readonly SolidColorBrush Ambience = Make("#86A650");
    public static readonly SolidColorBrush Music = Make("#C66A98");
    public static readonly SolidColorBrush Captions = Make("#8494B8");

    // Rows of the outline that aren't on any track
    public static readonly SolidColorBrush Studio = Make("#A88BD8");
    public static readonly SolidColorBrush Block = Make("#C07F35");

    public static SolidColorBrush Of(TrackRole role) => role switch
    {
        TrackRole.Picture => Picture,
        TrackRole.Graphics => Graphics,
        TrackRole.Voice => Voice,
        TrackRole.Sync => Sync,
        TrackRole.Ambience => Ambience,
        TrackRole.Music => Music,
        _ => Captions
    };

    public static SolidColorBrush Of(SegmentKind kind) => kind switch
    {
        SegmentKind.VoiceOver => Voice,
        SegmentKind.Soundbite => Sync,
        SegmentKind.StandUp or SegmentKind.Live => Picture,
        SegmentKind.NaturalSound => Ambience,
        SegmentKind.Graphic => Graphics,
        SegmentKind.Studio => Studio,
        SegmentKind.Tape => Captions,
        SegmentKind.Block => Block,
        _ => Music
    };

    /// <summary>The lamp of each state; one that is off for what hasn't been started.</summary>
    public static Color? Of(SegmentStatus status) => status switch
    {
        SegmentStatus.Recorded => Warn.Color,
        SegmentStatus.Edited => Note.Color,
        SegmentStatus.Approved => Good.Color,
        _ => null
    };

    public static SolidColorBrush Of(MarkerKind kind) => kind switch
    {
        MarkerKind.Soundbite => Good,
        MarkerKind.FactCheck => Warn,
        MarkerKind.Chapter => Note,
        _ => TextSoft
    };

    public static readonly FontFamily Body = new("Segoe UI, Tahoma");

    public static SolidColorBrush Make(string hex) => Make((Color)ColorConverter.ConvertFromString(hex));

    public static SolidColorBrush Make(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static Color Lighter(Color color, double amount) => Mix(color, Color.FromArgb(color.A, 255, 255, 255), amount);
    public static Color Darker(Color color, double amount) => Mix(color, Color.FromArgb(color.A, 0, 0, 0), amount);

    public static Color Mix(Color a, Color b, double amount) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * amount), (byte)(a.R + (b.R - a.R) * amount), (byte)(a.G + (b.G - a.G) * amount), (byte)(a.B + (b.B - a.B) * amount));
}
