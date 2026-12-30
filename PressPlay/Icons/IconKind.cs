namespace PressPlay.Icons;

/// <summary>Every icon of the program. The drawings are in <see cref="IconLibrary"/>.</summary>
public enum IconKind
{
    None,

    // Playing
    Play, Pause, Stop, Record, StepBack, StepForward, PreviousCut, NextCut, GoToStart, GoToEnd, Loop,
    MarkIn, MarkOut, ClearMarks, Fullscreen, ExitFullscreen, Speaker, SpeakerMuted, SafeAreas, FrameGrab,

    // Panels
    Media, Rundown, Graphics, Captions, Voice, Looks, Marker, Preflight,

    // Editing
    Select, Razor, Magnet, Link, Unlink, RippleDelete, CloseGaps, ZoomIn, ZoomOut, ZoomFit, Insert, Overwrite,
    Lift, Extract, TrimStart, TrimEnd, Freeze, Speed, DetachAudio, Transition, Duplicate, Split, Follow,

    // Tracks
    Eye, EyeOff, Lock, LockOpen, Solo, Music, Ambience, Soundbite, Picture,

    // Files and general actions
    New, Open, Save, SaveAs, Export, Import, Folder, Package, Settings, Help, Info, Warning, Error, Done, Check,
    Close, Minimize, Maximize, Restore, Menu, ChevronDown, ChevronUp, ChevronLeft, ChevronRight, Plus, Minus, More,
    Search, Filter, Trash, Copy, Paste, Cut, Edit, Undo, Redo, Refresh, Reset, Grip, Keyboard, Report, History, Print, Table,

    // Picture
    Eyedropper, Palette, Crop, Move, Rotate, Flip, Text, Image, Video, Audio, Wand, Target, Pixelate, ChromaKey,
    Compare, Keyframe, KeyframeAdd, KeyframePrevious, KeyframeNext, Sun, Droplet,

    // Drawing titles
    AlignLeft, AlignCenter, AlignRight, AlignTop, AlignMiddle, AlignBottom, SpreadAcross, SpreadDown, BringForward, SendBackward,
    Bold, Italic, TextLeft, TextCenter, TextRight, Rectangle, Ellipse, Line,

    // The outline
    RowAdd, RowBlock, RowUp, RowDown, Columns, Float, Outline,

    // Journalism
    Clock, Calendar, Person, Shield, Rights, Embargo, Location, Quote, Figure, BulletList, Ticker, Headline, Tag,
    Title, Credits, Logo, SourceCredit, LowerThird, Teleprompter, Camera, Verify, Fingerprint,

    // Deliveries
    Television, Globe, Phone, SquareFrame, Antenna, Archive, Chat, Chip, Film
}
