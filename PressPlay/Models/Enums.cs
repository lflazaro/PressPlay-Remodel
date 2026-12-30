namespace PressPlay.Models;

public enum TimelineTrackType
{
    Video,
    Audio,
    Caption
}

public enum TrackItemType
{
    Video,
    Audio,
    Image,
    Graphic,
    Caption
}

/// <summary>
/// What a track is for. Besides naming it, the role drives automatic ducking:
/// voice-over sits above clip sound, and clip sound sits above music and ambience.
/// </summary>
public enum TrackRole
{
    /// <summary>Pictures and the sound recorded with them (interviews, stand-ups, natural sound).</summary>
    Picture,
    Graphics,
    /// <summary>Reporter's voice-over.</summary>
    Voice,
    /// <summary>Detached interview or location sound.</summary>
    Sync,
    Ambience,
    Music,
    Captions
}

/// <summary>Colour a clip fades from or to. Black fades reveal whatever is underneath.</summary>
public enum FadeColor
{
    Black,
    White
}

/// <summary>What happens where two clips overlap on the same track.</summary>
public enum TransitionKind
{
    Dissolve,
    /// <summary>White flash, the classic way to show a cut inside an interview.</summary>
    WhiteFlash,
    DipToBlack,
    Wipe,
    Push
}

/// <summary>How a picture is placed in the frame before the clip's own position and scale.</summary>
public enum FitMode
{
    /// <summary>Whole picture visible, black bars if the shape differs.</summary>
    Fit,
    /// <summary>Whole picture visible over a blurred copy of itself. Made for vertical phone video.</summary>
    FitBlur,
    /// <summary>Frame covered, edges cropped.</summary>
    Fill,
    /// <summary>Distorted to the frame. Kept for projects made with older versions.</summary>
    Stretch
}

public enum BlendMode
{
    Normal,
    Multiply,
    Screen,
    Overlay,
    Darken,
    Lighten,
    ColorDodge,
    ColorBurn,
    HardLight,
    SoftLight,
    Difference,
    Exclusion,
    Additive
}

public enum KeyframeInterpolation
{
    Linear,
    /// <summary>Slow in and slow out.</summary>
    Smooth,
    /// <summary>Keeps the value until the next keyframe.</summary>
    Hold
}

public enum TimelineTool
{
    Select,
    Razor
}

/// <summary>Which recorded channels are heard. Interviews often have the good microphone on one side only.</summary>
public enum ChannelMode
{
    Stereo,
    /// <summary>Left channel on both sides.</summary>
    Left,
    /// <summary>Right channel on both sides.</summary>
    Right,
    /// <summary>Both channels mixed on both sides.</summary>
    Mono
}

/// <summary>Whether the footage may be broadcast.</summary>
public enum RightsStatus
{
    Unknown,
    Own,
    Cleared,
    Pending,
    Embargoed,
    Restricted
}

public enum MarkerKind
{
    Note,
    Soundbite,
    /// <summary>A claim that has to be verified. The pre-air check fails until it is resolved.</summary>
    FactCheck,
    Chapter
}

/// <summary>What a row of the step outline (escaleta) is, in the jargon of the newsroom.</summary>
public enum SegmentKind
{
    Intro,
    VoiceOver,
    Soundbite,
    StandUp,
    NaturalSound,
    Live,
    Graphic,
    Closing,

    /// <summary>The presenter on set, in the outline of a whole programme.</summary>
    Studio,

    /// <summary>A finished piece, in the outline of a whole programme.</summary>
    Tape,

    /// <summary>Not a part but the heading of those that follow it, with their total.</summary>
    Block
}

public enum SegmentStatus
{
    ToDo,
    Recorded,
    Edited,
    Approved
}
