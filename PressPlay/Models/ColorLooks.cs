using System.Windows.Media;
using PressPlay.Effects;

namespace PressPlay.Models;

/// <summary>A treatment of colour that can be applied with one click.</summary>
public sealed record ColorLook(string Name, string Description, Action<ColorCorrectionEffect> Set)
{
    /// <summary>
    /// Looks for news, which means sober ones: they mend a difficult shot or tell apart what isn't of today, and
    /// none of them changes what the picture says.
    /// </summary>
    public static readonly IReadOnlyList<ColorLook> All = new ColorLook[]
    {
        new("As recorded", "No correction", _ => { }),
        new("Clean", "Mild contrast and colour", e => (e.Contrast, e.Saturation, e.Gamma) = (1.1, 1.1, 0.96)),
        new("Backlit", "Faces in front of a window", e => (e.Gamma, e.Contrast, e.Brightness, e.Saturation) = (0.68, 1.06, -3, 1.06)),
        new("Harsh sun", "Overexposed shots", e => (e.Gamma, e.Brightness, e.Contrast) = (1.35, -8, 0.95)),
        new("Fluorescent", "Removes office green", e => (e.Tint, e.Temperature, e.Contrast) = (24, 8, 1.05)),
        new("Street lamp", "Removes night orange", e => (e.Temperature, e.Contrast, e.Gamma) = (-38, 1.06, 0.9)),
        new("Warm", "Afternoon light", e => (e.Temperature, e.Contrast, e.Saturation) = (22, 1.05, 1.05)),
        new("Cold", "Early morning", e => (e.Temperature, e.Contrast, e.Saturation) = (-22, 1.08, 0.9)),
        new("Sober", "Less colour", e => (e.Saturation, e.Contrast) = (0.55, 1.12)),
        new("Black and white", "Archive", e => (e.Saturation, e.Contrast) = (0, 1.14)),
        new("Old film", "Reconstructions", e => (e.Saturation, e.Contrast, e.Brightness, e.TintColor) = (0.12, 0.92, 4, Color.FromRgb(0xF0, 0xD9, 0xAC)))
    };

    /// <summary>Gives a clip this look in the place of the colour it had.</summary>
    public void ApplyTo(TrackItem item)
    {
        if (item.Effect<ColorCorrectionEffect>() is { } old)
            item.Effects.Remove(old);
        var effect = new ColorCorrectionEffect();
        Set(effect);
        if (!effect.IsNeutral)
            item.Effects.Add(effect);
    }

    /// <summary>True if the clip has exactly this look.</summary>
    public bool IsOn(TrackItem item)
    {
        var wanted = new ColorCorrectionEffect();
        Set(wanted);
        var has = item.Effect<ColorCorrectionEffect>() ?? new ColorCorrectionEffect();
        bool Same(double a, double b) => Math.Abs(a - b) < 0.005;
        return has.IsEnabled && Same(has.Brightness, wanted.Brightness) && Same(has.Contrast, wanted.Contrast) && Same(has.Saturation, wanted.Saturation) && Same(has.Gamma, wanted.Gamma)
            && Same(has.Temperature, wanted.Temperature) && Same(has.Tint, wanted.Tint) && has.TintColor == wanted.TintColor;
    }
}
