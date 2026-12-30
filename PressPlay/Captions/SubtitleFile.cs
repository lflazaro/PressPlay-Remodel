using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using PressPlay.Models;

namespace PressPlay.Captions;

/// <summary>One subtitle in seconds.</summary>
public readonly record struct Subtitle(double Start, double End, string Text);

/// <summary>Reads and writes SubRip (.srt) and WebVTT (.vtt).</summary>
public static partial class SubtitleFile
{
    public const string DialogFilter = "Subtitles (*.srt;*.vtt)|*.srt;*.vtt|SubRip (*.srt)|*.srt|WebVTT (*.vtt)|*.vtt|All files|*.*";

    [GeneratedRegex(@"^\s*(?:(\d+):)?(\d{1,2}):(\d{1,2})[,.](\d{1,3})\s*-->\s*(?:(\d+):)?(\d{1,2}):(\d{1,2})[,.](\d{1,3})")]
    private static partial Regex TimeLine();

    [GeneratedRegex(@"</?[a-zA-Z][^>]*>|\{\\[^}]*\}")]
    private static partial Regex Markup();

    public static List<Subtitle> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Parse(Decode(bytes));
    }

    /// <summary>Old subtitle files come in the Windows code page rather than in UTF-8.</summary>
    internal static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && (bytes[0], bytes[1]) is (0xFF, 0xFE))
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && (bytes[0], bytes[1]) is (0xFE, 0xFF))
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    public static List<Subtitle> Parse(string text)
    {
        var result = new List<Subtitle>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var match = TimeLine().Match(lines[i]);
            if (!match.Success)
                continue;

            static double Seconds(Match m, int first)
            {
                double Number(int g) => m.Groups[g].Success ? double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
                return Number(first) * 3600 + Number(first + 1) * 60 + Number(first + 2) + double.Parse("0." + m.Groups[first + 3].Value.PadLeft(3, '0'), CultureInfo.InvariantCulture);
            }

            double start = Seconds(match, 1), end = Seconds(match, 5);
            var body = new List<string>();
            while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0 && !TimeLine().IsMatch(lines[i + 1]))
                body.Add(lines[++i].Trim());

            var clean = WebUtility.HtmlDecode(Markup().Replace(string.Join("\n", body), "")).Trim();
            if (clean.Length > 0 && end > start)
                result.Add(new Subtitle(start, end, clean));
        }
        return result.OrderBy(s => s.Start).ToList();
    }

    public static string ToSrt(IEnumerable<Subtitle> subtitles)
    {
        var text = new StringBuilder();
        int number = 1;
        foreach (var s in subtitles)
            text.Append(number++).Append("\r\n").Append(Time(s.Start, ',')).Append(" --> ").Append(Time(s.End, ',')).Append("\r\n")
                .Append(s.Text.ReplaceLineEndings("\r\n")).Append("\r\n\r\n");
        return text.ToString();
    }

    public static string ToVtt(IEnumerable<Subtitle> subtitles)
    {
        var text = new StringBuilder("WEBVTT\r\n\r\n");
        foreach (var s in subtitles)
            text.Append(Time(s.Start, '.')).Append(" --> ").Append(Time(s.End, '.')).Append("\r\n")
                .Append(s.Text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").ReplaceLineEndings("\r\n")).Append("\r\n\r\n");
        return text.ToString();
    }

    private static string Time(double seconds, char mark)
    {
        long ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
        return string.Create(CultureInfo.InvariantCulture, $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}{mark}{ms % 1000:000}");
    }

    public static void Write(string path, IEnumerable<Subtitle> subtitles)
    {
        var text = Path.GetExtension(path).Equals(".vtt", StringComparison.OrdinalIgnoreCase) ? ToVtt(subtitles) : ToSrt(subtitles);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>The captions of a project, counted from a given frame.</summary>
    public static List<Subtitle> From(Project project, int from = 0, int to = int.MaxValue) =>
        project.Tracks.Where(t => t.Type == TimelineTrackType.Caption && !t.IsHidden).SelectMany(t => t.Items).OfType<CaptionTrackItem>()
            .Where(c => c.IsEnabled && c.Text.Trim().Length > 0 && c.Overlaps(from, to)).OrderBy(c => c.Position)
            .Select(c => new Subtitle(FrameRates.ToSeconds(Math.Max(c.Position, from) - from, project.Fps), FrameRates.ToSeconds(Math.Min(c.EndPosition, to) - from, project.Fps), c.Text.Trim()))
            .ToList();
}
