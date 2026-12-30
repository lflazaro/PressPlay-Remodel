using System.Text.Json.Serialization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Effects;

/// <summary>Primary correction: enough to match two cameras or rescue a dark phone clip.</summary>
public sealed partial class ColorCorrectionEffect : EffectBase
{
    /// <summary>-100 … 100, added to every channel (in 8-bit steps).</summary>
    [ObservableProperty]
    private double _brightness;

    /// <summary>0 … 3 around mid grey.</summary>
    [ObservableProperty]
    private double _contrast = 1;

    /// <summary>0.1 … 5. Above 1 darkens the mid tones, below 1 lifts them.</summary>
    [ObservableProperty]
    private double _gamma = 1;

    /// <summary>0 (black and white) … 3.</summary>
    [ObservableProperty]
    private double _saturation = 1;

    /// <summary>-100 (cooler) … 100 (warmer).</summary>
    [ObservableProperty]
    private double _temperature;

    /// <summary>-100 (greener) … 100 (more magenta), for fluorescent light.</summary>
    [ObservableProperty]
    private double _tint;

    /// <summary>Colour multiplied over the picture. The more saturated it is, the stronger the effect.</summary>
    [ObservableProperty]
    private Color _tintColor = Colors.White;

    [JsonIgnore]
    public override string DisplayName => "Color";

    [JsonIgnore]
    public override bool IsActive => IsEnabled && !IsNeutral;

    [JsonIgnore]
    public bool IsNeutral =>
        Math.Abs(Brightness) < 0.01 && Math.Abs(Contrast - 1) < 0.001 && Math.Abs(Gamma - 1) < 0.001 &&
        Math.Abs(Saturation - 1) < 0.001 && Math.Abs(Temperature) < 0.01 && Math.Abs(Tint) < 0.01 &&
        TintStrength < 0.001;

    /// <summary>HSL saturation of the tint colour, which doubles as its strength.</summary>
    [JsonIgnore]
    public double TintStrength
    {
        get
        {
            double max = Math.Max(TintColor.R, Math.Max(TintColor.G, TintColor.B)) / 255.0;
            double min = Math.Min(TintColor.R, Math.Min(TintColor.G, TintColor.B)) / 255.0;
            if (max - min < 1e-6)
                return 0;
            double lightness = (max + min) / 2;
            return lightness <= 0.5 ? (max - min) / (max + min) : (max - min) / (2 - max - min);
        }
    }

    public void Reset()
    {
        Brightness = 0;
        Contrast = 1;
        Gamma = 1;
        Saturation = 1;
        Temperature = 0;
        Tint = 0;
        TintColor = Colors.White;
    }
}
