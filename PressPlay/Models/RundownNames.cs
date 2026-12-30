using PressPlay.Icons;

namespace PressPlay.Models;

/// <summary>What the rows of the outline, their states and the markers are called on screen.</summary>
public static class RundownNames
{
    public static string NameOf(SegmentKind kind) => kind switch
    {
        SegmentKind.Intro => "Intro",
        SegmentKind.VoiceOver => "Voice-over",
        SegmentKind.Soundbite => "Soundbite",
        SegmentKind.StandUp => "Stand-up",
        SegmentKind.NaturalSound => "Natural sound",
        SegmentKind.Live => "Live",
        SegmentKind.Graphic => "Graphic",
        SegmentKind.Studio => "Studio",
        SegmentKind.Tape => "VTR",
        SegmentKind.Block => "Block",
        _ => "Closing"
    };

    /// <summary>The mark of each kind in a script or an outline.</summary>
    public static string CodeOf(SegmentKind kind) => kind switch
    {
        SegmentKind.Intro => "INTRO",
        SegmentKind.VoiceOver => "VO",
        SegmentKind.Soundbite => "SOT",
        SegmentKind.StandUp => "STAND-UP",
        SegmentKind.NaturalSound => "NAT",
        SegmentKind.Live => "LIVE",
        SegmentKind.Graphic => "GFX",
        SegmentKind.Studio => "STUDIO",
        SegmentKind.Tape => "VTR",
        SegmentKind.Block => "BLOCK",
        _ => "TAG"
    };

    /// <summary>The order in which they are offered: what a package has, and then what a programme has.</summary>
    public static readonly IReadOnlyList<SegmentKind> Kinds = new[]
    {
        SegmentKind.Intro, SegmentKind.VoiceOver, SegmentKind.Soundbite, SegmentKind.StandUp, SegmentKind.NaturalSound, SegmentKind.Graphic, SegmentKind.Closing, SegmentKind.Studio, SegmentKind.Tape, SegmentKind.Live
    };

    /// <summary>What a row is called: its title, or else what it is.</summary>
    public static string TitleOf(RundownSegment part) => part.Title.Trim() is { Length: > 0 } title ? title : NameOf(part.Kind);

    public static IconKind IconOf(SegmentKind kind) => kind switch
    {
        SegmentKind.Intro => IconKind.GoToStart,
        SegmentKind.VoiceOver => IconKind.Voice,
        SegmentKind.Soundbite => IconKind.Soundbite,
        SegmentKind.StandUp => IconKind.Person,
        SegmentKind.NaturalSound => IconKind.Ambience,
        SegmentKind.Live => IconKind.Antenna,
        SegmentKind.Graphic => IconKind.Graphics,
        SegmentKind.Studio => IconKind.Television,
        SegmentKind.Tape => IconKind.Film,
        SegmentKind.Block => IconKind.BulletList,
        _ => IconKind.GoToEnd
    };

    /// <summary>What each kind is, for whoever is starting out.</summary>
    public static string HelpOf(SegmentKind kind) => kind switch
    {
        SegmentKind.Intro => "Read by the presenter; not counted",
        SegmentKind.VoiceOver => "Narration over pictures",
        SegmentKind.Soundbite => "Somebody speaking",
        SegmentKind.StandUp => "The reporter on camera",
        SegmentKind.NaturalSound => "Pictures with their own sound",
        SegmentKind.Live => "Connection with the scene",
        SegmentKind.Graphic => "Data, maps, documents",
        SegmentKind.Studio => "The presenter on set",
        SegmentKind.Tape => "A finished piece",
        SegmentKind.Block => "Heading with a subtotal",
        _ => "Last words and sign-off"
    };

    public static string NameOf(SegmentStatus status) => status switch
    {
        SegmentStatus.ToDo => "To do",
        SegmentStatus.Recorded => "Recorded",
        SegmentStatus.Edited => "Edited",
        _ => "Approved"
    };

    public static string NameOf(MarkerKind kind) => kind switch
    {
        MarkerKind.Soundbite => "Good soundbite",
        MarkerKind.FactCheck => "To verify",
        MarkerKind.Chapter => "Chapter",
        _ => "Note"
    };

    public static IconKind IconOf(MarkerKind kind) => kind switch
    {
        MarkerKind.Soundbite => IconKind.Soundbite,
        MarkerKind.FactCheck => IconKind.Search,
        MarkerKind.Chapter => IconKind.BulletList,
        _ => IconKind.Marker
    };

    public static string NameOf(RightsStatus rights) => rights switch
    {
        RightsStatus.Own => "Own material",
        RightsStatus.Cleared => "Cleared",
        RightsStatus.Pending => "Permission pending",
        RightsStatus.Embargoed => "Embargoed",
        RightsStatus.Restricted => "Can't be used",
        _ => "Not checked"
    };

    public static string NameOf(TrackRole role) => role switch
    {
        TrackRole.Picture => "Pictures",
        TrackRole.Graphics => "Graphics",
        TrackRole.Voice => "Voice-over",
        TrackRole.Sync => "Interviews",
        TrackRole.Ambience => "Natural sound",
        TrackRole.Music => "Music",
        _ => "Captions"
    };

    public static IconKind IconOf(TrackRole role) => role switch
    {
        TrackRole.Picture => IconKind.Picture,
        TrackRole.Graphics => IconKind.Graphics,
        TrackRole.Voice => IconKind.Voice,
        TrackRole.Sync => IconKind.Soundbite,
        TrackRole.Ambience => IconKind.Ambience,
        TrackRole.Music => IconKind.Music,
        _ => IconKind.Captions
    };
}
