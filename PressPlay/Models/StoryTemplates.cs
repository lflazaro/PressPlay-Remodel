using PressPlay.Icons;

namespace PressPlay.Models;

/// <summary>Usual shape of a kind of piece, to start from something instead of from nothing.</summary>
public sealed record StoryTemplate(string Id, string Name, string Description, IconKind Icon, double TargetSeconds, IReadOnlyList<RundownSegment> Parts, bool IsVertical = false)
{
    public void ApplyTo(Project project)
    {
        project.Story.TargetSeconds = TargetSeconds;
        foreach (var part in Parts)
            project.Rundown.Add(part.Copy());
    }
}

public static class StoryTemplates
{
    private static RundownSegment Part(SegmentKind kind, string title, double seconds, string notes = "") => new() { Kind = kind, Title = title, PlannedSeconds = seconds, Notes = notes };

    public static readonly IReadOnlyList<StoryTemplate> All = new StoryTemplate[]
    {
        new("package", "News package", "Voice-over, soundbites, stand-up", IconKind.Television, 90, new[]
        {
            Part(SegmentKind.Intro, "Introduction", 15, "Read by the presenter"),
            Part(SegmentKind.VoiceOver, "The news", 18, "Strongest picture first"),
            Part(SegmentKind.Soundbite, "First statement", 12, "Who is affected"),
            Part(SegmentKind.VoiceOver, "Context", 20, "Why it matters"),
            Part(SegmentKind.Soundbite, "Second statement", 12, "The other side, or an expert"),
            Part(SegmentKind.StandUp, "Stand-up", 12, "What pictures can't show"),
            Part(SegmentKind.VoiceOver, "What happens now", 16, "Next step or date")
        }),
        new("vo", "Voice-over only", "Short read over pictures", IconKind.Voice, 35, new[]
        {
            Part(SegmentKind.NaturalSound, "Opening with its own sound", 3),
            Part(SegmentKind.VoiceOver, "Text", 28),
            Part(SegmentKind.NaturalSound, "Closing with its own sound", 4)
        }),
        new("social", "Vertical video", "Captioned, for social media", IconKind.Phone, 45, new[]
        {
            Part(SegmentKind.Graphic, "The news in one sentence", 4, "Readable without sound"),
            Part(SegmentKind.VoiceOver, "What has happened", 14),
            Part(SegmentKind.Soundbite, "Statement", 10),
            Part(SegmentKind.VoiceOver, "Why it matters", 12),
            Part(SegmentKind.Closing, "Closing", 5)
        }, IsVertical: true),
        new("interview", "Interview", "Questions and answers", IconKind.Soundbite, 180, new[]
        {
            Part(SegmentKind.VoiceOver, "Who it is", 15),
            Part(SegmentKind.Soundbite, "First question", 45),
            Part(SegmentKind.Soundbite, "Second question", 45),
            Part(SegmentKind.Soundbite, "Third question", 45),
            Part(SegmentKind.Closing, "Last answer", 30)
        }),
        new("explainer", "Explainer", "Data and graphics", IconKind.Figure, 120, new[]
        {
            Part(SegmentKind.VoiceOver, "The question", 12),
            Part(SegmentKind.Graphic, "Key figure", 10),
            Part(SegmentKind.VoiceOver, "How it works", 35),
            Part(SegmentKind.Soundbite, "Somebody who knows", 18),
            Part(SegmentKind.Graphic, "What we know and what we don't", 20),
            Part(SegmentKind.Closing, "Conclusion", 25)
        }),
        new("programme", "Programme", "Studio, VTRs and blocks", IconKind.BulletList, 1500, new[]
        {
            Part(SegmentKind.Block, "Opening", 0),
            Part(SegmentKind.Tape, "Opening titles", 30),
            Part(SegmentKind.Studio, "Welcome", 45),
            Part(SegmentKind.Tape, "Headlines", 70),
            Part(SegmentKind.Block, "Reports", 0),
            Part(SegmentKind.Studio, "Link to the first report", 20),
            Part(SegmentKind.Tape, "First report", 360),
            Part(SegmentKind.Studio, "Link to the second report", 20),
            Part(SegmentKind.Tape, "Second report", 360),
            Part(SegmentKind.Block, "Guest", 0),
            Part(SegmentKind.Studio, "Interview", 520),
            Part(SegmentKind.Studio, "Goodbye", 45),
            Part(SegmentKind.Tape, "Closing titles", 30)
        }),
        new("blank", "Blank", "Empty tracks", IconKind.New, 0, Array.Empty<RundownSegment>())
    };
}

/// <summary>Picture sizes offered for a project.</summary>
public sealed record FrameSize(int Width, int Height, string Name)
{
    public static readonly IReadOnlyList<FrameSize> Common = new FrameSize[]
    {
        new(1920, 1080, "Full HD"),
        new(1280, 720, "HD, lighter"),
        new(3840, 2160, "4K"),
        new(1080, 1920, "Vertical"),
        new(1080, 1350, "Portrait"),
        new(1080, 1080, "Square")
    };

    public string Label => $"{Width} × {Height}   {Name}";
}
