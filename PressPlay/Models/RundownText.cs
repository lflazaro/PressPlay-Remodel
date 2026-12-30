using System.Text;
using System.Text.RegularExpressions;

namespace PressPlay.Models;

/// <summary>
/// Turns a script written elsewhere into the parts of an outline, and back. Each paragraph is a part; what it
/// is comes from the usual marks of the trade in English and Spanish: VO, SOT, STAND-UP, NAT, OFF, TOTAL…
/// </summary>
public static partial class RundownText
{
    private static readonly (SegmentKind Kind, string[] Marks)[] Marks =
    {
        (SegmentKind.Intro, new[] { "INTRO", "ANCHOR", "LEAD", "PRESENTER", "PRESENTADOR", "PRESENTADORA", "PASO", "ENTRADA", "ENT" }),
        (SegmentKind.VoiceOver, new[] { "VO", "V.O.", "V/O", "VOICE", "VOICE-OVER", "VOICEOVER", "VOICE OVER", "NARRATION", "TRACK", "OFF", "LOC", "LOCUCIÓN", "LOCUCION", "VOZ EN OFF", "VOSOT", "COLA", "COLAS", "COL" }),
        (SegmentKind.Soundbite, new[] { "SOT", "SOUNDBITE", "BITE", "SYNC", "INTERVIEW", "TOTAL", "CORTE", "DECLARACIÓN", "DECLARACION", "DECLARACIONES", "ENTREVISTA" }),
        (SegmentKind.StandUp, new[] { "STAND-UP", "STANDUP", "STAND UP", "PTC", "PIECE TO CAMERA", "ENTRADILLA", "MEDIANILLA" }),
        (SegmentKind.NaturalSound, new[] { "NAT", "NATS", "NATSOT", "NAT SOUND", "NATURAL SOUND", "NATURAL", "AMBIENTE", "SONIDO AMBIENTE" }),
        (SegmentKind.Live, new[] { "LIVE", "DIRECTO", "DTO", "CONEXIÓN", "CONEXION" }),
        (SegmentKind.Graphic, new[] { "GFX", "GRAPHIC", "GRAPHICS", "GRÁFICO", "GRAFICO", "INFOGRAFÍA", "INFOGRAFIA" }),
        (SegmentKind.Closing, new[] { "CLOSING", "SIGN-OFF", "SIGNOFF", "SIGN OFF", "TAG", "OUTRO", "CIERRE", "DESPEDIDA" }),
        (SegmentKind.Studio, new[] { "STUDIO", "SET", "PLATÓ", "PLATO", "ESTUDIO" }),
        (SegmentKind.Tape, new[] { "VTR", "VT", "PKG", "PACKAGE", "TAPE", "V+C", "VTR+COL", "PIEZA", "VÍDEO", "VIDEO" })
    };

    /// <summary>The kind that a mark stands for, or null.</summary>
    public static SegmentKind? KindOf(string mark)
    {
        mark = mark.Trim().ToUpperInvariant();
        foreach (var (kind, marks) in Marks)
            if (marks.Contains(mark) || RundownNames.NameOf(kind).ToUpperInvariant() == mark)
                return kind;
        return null;
    }

    [GeneratedRegex(@"^\s*(?:BLOCK|BLOQUE|Block|Bloque)(?:\s*\d{1,3}|\s+[IVX]{1,4})?\s*(?:[:.\-–—]\s*(?<name>[^\n]{0,80}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex BlockHeading();

    /// <summary>The name of the block that a line announces, which can be empty; null if it isn't the heading of a block.</summary>
    public static string? BlockOf(string line) => BlockHeading().Match(line) is { Success: true } match ? match.Groups["name"].Value.Trim() : null;

    /// <summary>
    /// A mark, with or without a name in brackets or after it, at the start: "SOT (Rosa Iglesias, fishmonger): …".
    /// A dash only comes before a name if there is a space between them: STAND-UP is one word.
    /// </summary>
    [GeneratedRegex(@"^\s*[\[(]?\s*(?<mark>[\p{L}][\p{L}./+ -]{0,18}?)\s*(?:(?:[(,]|\s[-–])\s*(?<who>[^):\]\n]{2,60})\)?)?\s*[\])]?\s*(?::|$)\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    /// <summary>It says what its parts are, so it is a script and not just something to read.</summary>
    public static bool HasMarks(string text) => text.ReplaceLineEndings("\n").Split('\n').Any(line => BlockOf(line) is not null || Read(line).Kind is not null);

    public static List<RundownSegment> Parse(string text)
    {
        var parts = new List<RundownSegment>();
        RundownSegment? waiting = null;
        foreach (var paragraph in ParagraphsOf(text))
        {
            if (BlockOf(paragraph) is { } name)
            {
                parts.Add(new RundownSegment { Kind = SegmentKind.Block, Title = name });
                waiting = null;
                continue;
            }
            var (kind, who, rest) = Read(paragraph);
            if (kind is null && waiting is not null)
            {
                // The mark was alone in its line and this is its text.
                waiting.Script = Clean(rest);
                waiting = null;
                continue;
            }
            var part = new RundownSegment { Kind = kind ?? (IsQuote(rest) ? SegmentKind.Soundbite : SegmentKind.VoiceOver), Speaker = who, Script = Clean(rest) };
            parts.Add(part);
            waiting = part.Script.Length == 0 ? part : null;
        }
        foreach (var part in parts.Where(p => !p.IsBlock))
            part.Title = TitleOf(part);
        return parts;
    }

    private static IEnumerable<string> ParagraphsOf(string text)
    {
        var current = new StringBuilder();
        bool isBlock = false;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            bool isBlank = line.Trim().Length == 0;
            // A line that begins with a mark starts a part even without a blank line before.
            if ((isBlank || isBlock || BlockOf(line) is not null || Read(line).Kind is not null) && current.Length > 0)
            {
                yield return current.ToString();
                current.Clear();
            }
            if (isBlank)
                continue;
            if (current.Length > 0) current.Append('\n');
            current.Append(line.Trim());
            isBlock = BlockOf(line) is not null;
        }
        if (current.Length > 0)
            yield return current.ToString();
    }

    private static (SegmentKind? Kind, string Speaker, string Text) Read(string paragraph)
    {
        var first = paragraph.Split('\n')[0];
        var match = Heading().Match(first);
        if (match.Success)
        {
            var mark = match.Groups["mark"].Value.Trim().ToUpperInvariant();
            foreach (var (kind, marks) in Marks)
                if (marks.Contains(mark))
                    return (kind, match.Groups["who"].Value.Trim(), paragraph[match.Length..]);
        }
        return (null, "", paragraph);
    }

    /// <summary>Somebody's words and nothing else. In “We leave,” says Rosa… it is the reporter who speaks.</summary>
    private static bool IsQuote(string text)
    {
        var words = text.Trim().TrimEnd('.');
        if (words.Length < 3 || words[0] is not ('"' or '“' or '«'))
            return false;
        int end = words.IndexOfAny(new[] { '"', '”', '»' }, 1);
        return end < 0 || end == words.Length - 1;
    }

    private static string Clean(string text) => string.Join('\n', text.Split('\n').Select(l => l.Trim())).Trim();

    /// <summary>A short name for a part, taken from who speaks or from its first words.</summary>
    public static string TitleOf(RundownSegment part)
    {
        if (part.Speaker.Length > 0)
            return part.Speaker.Split(',')[0].Trim();
        var words = part.Script.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return RundownNames.NameOf(part.Kind);
        var title = new StringBuilder();
        foreach (var word in words)
        {
            if (title.Length + word.Length > 28)
                break;
            if (title.Length > 0) title.Append(' ');
            title.Append(word);
        }
        return title.ToString().Trim(',', '.', ';', ':', '"', '“', '”', '«', '»') + (words.Length > title.ToString().Split(' ').Length ? "…" : "");
    }

    /// <summary>The whole script as plain text, to send it to somebody or read it aloud.</summary>
    public static string Write(Project project)
    {
        var text = new StringBuilder();
        int block = 0;
        foreach (var part in project.Rundown.Where(p => !p.IsFloated))
        {
            if (part.IsBlock)
            {
                text.Append($"BLOCK {++block}").AppendLine(part.Title.Trim().Length > 0 ? $": {part.Title.Trim()}" : "").AppendLine();
                continue;
            }
            text.Append(RundownNames.NameOf(part.Kind).ToUpperInvariant());
            if (part.Speaker.Length > 0) text.Append(" (").Append(part.Speaker).Append(')');
            text.Append(':').AppendLine();
            text.AppendLine(part.Script.Length > 0 ? part.Script : part.Title);
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }
}
