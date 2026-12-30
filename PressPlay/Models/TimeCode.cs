using System.Globalization;

namespace PressPlay.Models;

/// <summary>
/// Frame rates as broadcasters mean them: 29.97 is really 30000/1001. Every conversion between frames
/// and seconds goes through here so long programmes don't drift.
/// </summary>
public static class FrameRates
{
    public static readonly double[] Common = { 23.976, 24, 25, 29.97, 30, 50, 59.94, 60 };

    private static readonly (int Num, int Den)[] Ntsc =
    {
        (24000, 1001), (30000, 1001), (48000, 1001), (60000, 1001), (120000, 1001)
    };

    public static (int Num, int Den) ToRational(double fps)
    {
        if (!double.IsFinite(fps) || fps <= 0)
            return (25, 1);

        foreach (var r in Ntsc)
            if (Math.Abs(fps - (double)r.Num / r.Den) < 0.01)
                return r;

        var rounded = Math.Round(fps);
        if (rounded >= 1 && Math.Abs(fps - rounded) < 0.005)
            return ((int)rounded, 1);

        return ((int)Math.Round(fps * 1000), 1000);
    }

    /// <summary>The exact value behind a rounded one, e.g. 29.97 → 29.97002997…</summary>
    public static double Exact(double fps)
    {
        var (num, den) = ToRational(fps);
        return (double)num / den;
    }

    public static string ToFfmpeg(double fps)
    {
        var (num, den) = ToRational(fps);
        return den == 1 ? num.ToString(CultureInfo.InvariantCulture) : $"{num}/{den}";
    }

    public static string ToLabel(double fps) => $"{Math.Round(fps, 3).ToString("0.###", CultureInfo.InvariantCulture)} fps";

    public static double ToSeconds(double frames, double fps) => frames / Exact(fps);

    public static int ToFrames(double seconds, double fps) => (int)Math.Round(seconds * Exact(fps), MidpointRounding.AwayFromZero);

    /// <summary>Number of frames needed to cover a duration completely.</summary>
    public static int ToFramesCeiling(double seconds, double fps) => (int)Math.Ceiling(seconds * Exact(fps) - 1e-6);
}

/// <summary>A frame count with its rate, and its HH:MM:SS:FF notation.</summary>
public readonly record struct TimeCode(int TotalFrames, double FPS) : IComparable<TimeCode>
{
    public double TotalSeconds => FrameRates.ToSeconds(TotalFrames, FPS);

    public static TimeCode FromSeconds(double seconds, double fps) => new(FrameRates.ToFrames(seconds, fps), fps);
    public static TimeCode FromTimeSpan(TimeSpan time, double fps) => FromSeconds(time.TotalSeconds, fps);

    public int CompareTo(TimeCode other) => TotalSeconds.CompareTo(other.TotalSeconds);
    public override string ToString() => Format(TotalFrames, FPS);

    private static bool IsDropFrame(int nominal, double fps) => nominal is 30 or 60 && Math.Abs(fps - nominal) > 0.005;

    /// <summary>
    /// HH:MM:SS:FF. 29.97 and 59.94 use drop-frame counting (HH:MM:SS;FF) so the figure matches the wall clock.
    /// </summary>
    public static string Format(int frames, double fps)
    {
        var sign = frames < 0 ? "-" : "";
        long f = Math.Abs((long)frames);
        int nominal = Math.Max(1, (int)Math.Round(fps));
        bool drop = IsDropFrame(nominal, fps);

        if (drop)
        {
            int dropped = nominal == 60 ? 4 : 2;
            long perTenMinutes = nominal * 600L - dropped * 9;
            long perMinute = nominal * 60L - dropped;
            long tens = f / perTenMinutes, rest = f % perTenMinutes;
            f += dropped * 9 * tens;
            if (rest >= dropped)
                f += dropped * ((rest - dropped) / perMinute);
        }

        long ff = f % nominal, s = f / nominal;
        return $"{sign}{s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}{(drop ? ';' : ':')}{ff:00}";
    }

    /// <summary>M:SS, for running orders and labels.</summary>
    public static string FormatShort(double seconds)
    {
        var sign = seconds < -0.5 ? "-" : "";
        var total = (long)Math.Round(Math.Abs(seconds), MidpointRounding.AwayFromZero);
        return total >= 3600
            ? $"{sign}{total / 3600}:{total / 60 % 60:00}:{total % 60:00}"
            : $"{sign}{total / 60}:{total % 60:00}";
    }

    /// <summary>Reads a length: 1:30, 90, 90 s, 1.5 min. Empty or "free" is zero.</summary>
    public static bool TryParseLength(string? text, out double seconds)
    {
        seconds = 0;
        text = (text ?? "").Trim().ToLowerInvariant();
        if (text is "" or "free" or "-")
            return true;
        if (text.Contains(':'))
        {
            var parts = text.Split(':');
            if (parts.Length > 3)
                return false;
            foreach (var part in parts)
            {
                if (!int.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                    return false;
                seconds = seconds * 60 + value;
            }
            return true;
        }
        bool isMinutes = text.TrimEnd('s', '.').EndsWith("min") || text.EndsWith('m') || text.EndsWith('\'');
        var number = text.TrimEnd('m', 'i', 'n', 's', 'e', 'c', '.', '\'', '"', ' ').Replace(',', '.');
        if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || !double.IsFinite(seconds) || seconds < 0)
            return false;
        if (isMinutes) seconds *= 60;
        return true;
    }

    /// <summary>
    /// Reads what people actually type: 01:02:03:04, 2:15, 12.5s, or plain digits as on an edit
    /// controller (1015 means ten seconds and fifteen frames).
    /// </summary>
    public static bool TryParse(string? text, double fps, out int frames)
    {
        frames = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();
        bool negative = text.StartsWith('-');
        text = text.TrimStart('-', '+').Trim();
        if (text.Length == 0)
            return false;

        int nominal = Math.Max(1, (int)Math.Round(fps));
        long result;

        if (text.EndsWith('s') || text.EndsWith('S') || (text.Contains('.') && !text.Contains(':')) || (text.Contains(',') && !text.Contains(':')))
        {
            var number = text.TrimEnd('s', 'S', ' ').Replace(',', '.');
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) || seconds > 360000)
                return false;
            result = FrameRates.ToFrames(seconds, fps);
        }
        else
        {
            int h = 0, m = 0, s = 0, f = 0;
            if (text.Contains(':') || text.Contains(';'))
            {
                var parts = text.Split(':', ';');
                var values = new int[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                    if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                        return false;

                switch (values.Length)
                {
                    case 2: (m, s) = (values[0], values[1]); break;
                    case 3: (h, m, s) = (values[0], values[1], values[2]); break;
                    case 4: (h, m, s, f) = (values[0], values[1], values[2], values[3]); break;
                    default: return false;
                }
            }
            else
            {
                if (text.Length > 8 || !text.All(char.IsAsciiDigit))
                    return false;
                var digits = text.PadLeft(8, '0');
                h = int.Parse(digits[..2], CultureInfo.InvariantCulture);
                m = int.Parse(digits[2..4], CultureInfo.InvariantCulture);
                s = int.Parse(digits[4..6], CultureInfo.InvariantCulture);
                f = int.Parse(digits[6..], CultureInfo.InvariantCulture);
            }

            long minutes = h * 60L + m;
            result = (minutes * 60 + s) * nominal + f;
            if (IsDropFrame(nominal, fps))
                result -= (nominal == 60 ? 4 : 2) * (minutes - minutes / 10);
        }

        if (result > int.MaxValue)
            return false;

        frames = (int)(negative ? -result : result);
        return true;
    }
}
