namespace PressPlay.Audio;

/// <summary>Volumes are kept as a factor and shown in decibels.</summary>
public static class Decibels
{
    /// <summary>Below this there is nothing to hear and it is written as silence.</summary>
    public const double Silence = -60;

    public static double ToGain(double decibels) => decibels <= Silence ? 0 : Math.Pow(10, decibels / 20);
    public static double FromGain(double gain) => gain <= 0.001 ? Silence : 20 * Math.Log10(gain);

    public static string Format(double decibels) => decibels <= Silence ? "−∞ dB" : Math.Abs(decibels) < 0.05 ? "0 dB" : $"{(decibels > 0 ? "+" : "−")}{Math.Abs(decibels):0.0} dB";

    /// <summary>The loudness of a programme, which is always below zero.</summary>
    public static string Lufs(double loudness) => $"{(loudness < 0 ? "−" : "")}{Math.Abs(loudness):0.0} LUFS";

    public static double? Parse(string text)
    {
        text = text.Replace("dB", "", StringComparison.OrdinalIgnoreCase).Replace('−', '-').Replace(',', '.').Trim();
        if (text.Contains('∞') || text is "-inf" or "off")
            return Silence;
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
    }
}
