namespace PressPlay.Captions;

/// <summary>The usual limits for captions that can be read without effort.</summary>
public static class CaptionRules
{
    /// <summary>Characters per second an adult reads comfortably.</summary>
    public const double ComfortableSpeed = 17, FastestSpeed = 20;
    public const int LineLength = 42, Lines = 2;
    public const double ShortestSeconds = 1, LongestSeconds = 7;

    public static double SpeedOf(string text, double seconds) => seconds <= 0 ? 0 : LengthOf(text) / seconds;

    /// <summary>What it should stay on screen to be read without hurry.</summary>
    public static double SecondsFor(string text) => Math.Clamp(LengthOf(text) / ComfortableSpeed, ShortestSeconds, LongestSeconds);

    private static int LengthOf(string text) => text.ReplaceLineEndings(" ").Trim().Length;

    /// <summary>One line about how it reads, and whether something should be done about it.</summary>
    public static (string Text, bool IsProblem) Describe(string text, double seconds)
    {
        int length = LengthOf(text);
        if (length == 0)
            return ("Nothing written yet", false);
        double speed = SpeedOf(text, seconds);
        if (speed > FastestSpeed)
            return ($"{speed:0} characters/s: too fast (needs {length / ComfortableSpeed:0.0} s)", true);
        if (length > LineLength * Lines)
            return ($"{length} characters: more than two lines", true);
        if (seconds < ShortestSeconds)
            return ("Less than a second: it will flash by.", true);
        return ($"{length} characters, {speed:0}/s", false);
    }

    /// <summary>Breaks a text in two lines of similar length, at a space.</summary>
    public static string Balance(string text)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length <= LineLength)
            return text;
        int middle = text.Length / 2, best = -1;
        for (int i = 0; i < text.Length; i++)
            if (text[i] == ' ' && (best < 0 || Score(i) < Score(best)))
                best = i;
        return best < 0 ? text : text[..best] + "\n" + text[(best + 1)..];

        // After a comma or a full stop reads better than in the middle of a phrase.
        double Score(int at) => Math.Abs(at - middle) - (at > 0 && text[at - 1] is ',' or '.' or ';' or ':' or '?' or '!' ? 7 : 0);
    }

    /// <summary>Cuts a long text into captions of at most two lines, preferring the ends of sentences.</summary>
    public static List<string> Divide(string text)
    {
        var result = new List<string>();
        foreach (var sentence in SentencesOf(text))
        {
            var words = sentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            // Equal pieces: nobody wants the last word of a sentence alone on the screen.
            int total = words.Sum(w => w.Length + 1), pieces = Math.Max(1, (int)Math.Ceiling(total / (LineLength * Lines * 0.92)));
            double share = (double)total / pieces;
            var line = new System.Text.StringBuilder();
            int used = 0, made = 1;
            foreach (var word in words)
            {
                if (line.Length > 0 && (used + word.Length / 2.0 > share * made && made < pieces || line.Length + word.Length + 1 > LineLength * Lines))
                {
                    result.Add(Balance(line.ToString()));
                    line.Clear();
                    made++;
                }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
                used += word.Length + 1;
            }
            if (line.Length == 0)
                continue;
            // Two very short sentences fit together.
            if (result.Count > 0 && result[^1].Length + line.Length < LineLength)
                result[^1] = result[^1].Replace('\n', ' ') + " " + line;
            else
                result.Add(Balance(line.ToString()));
        }
        return result;
    }

    private static IEnumerable<string> SentencesOf(string text)
    {
        int from = 0;
        for (int i = 0; i < text.Length; i++)
        {
            bool isEnd = text[i] is '\n' || text[i] is '.' or '?' or '!' or '…' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]) || text[i + 1] is '”' or '"' or '»');
            if (!isEnd)
                continue;
            int to = i + 1;
            while (to < text.Length && text[to] is '”' or '"' or '»' or '.' or '!' or '?') to++;
            if (text[from..to].Trim() is { Length: > 0 } sentence)
                yield return sentence;
            from = to;
            i = to - 1;
        }
        if (text[from..].Trim() is { Length: > 0 } rest)
            yield return rest;
    }
}
