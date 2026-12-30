using System.Text.Json.Serialization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Effects;

/// <summary>Makes a studio background transparent and cleans its reflection off the presenter.</summary>
public sealed partial class ChromaKeyEffect : EffectBase
{
    /// <summary>Paint and fabric sold as "chroma green".</summary>
    public static readonly Color DefaultKey = Color.FromRgb(0, 177, 64);

    [ObservableProperty]
    private Color _keyColor = DefaultKey;

    /// <summary>0 … 1. How far a colour may be from the key and still count as background.</summary>
    [ObservableProperty]
    private double _tolerance = 0.5;

    /// <summary>0 … 1. Width of the transition between background and subject.</summary>
    [ObservableProperty]
    private double _softness = 0.5;

    /// <summary>0 … 1. Removes the colour cast the background leaves on skin, hair and clothes.</summary>
    [ObservableProperty]
    private double _spillSuppression = 0.8;

    /// <summary>0 … 1. Eats into the subject's edge to hide a coloured outline.</summary>
    [ObservableProperty]
    private double _edgeShrink = 0.1;

    /// <summary>Shows the matte in black and white while adjusting. Never reaches the export.</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _showMatte;

    /// <summary>Left aside for a moment, while the user takes the background colour from the picture.</summary>
    [JsonIgnore]
    public bool IsSuspended { get; set; }

    [JsonIgnore]
    public override string DisplayName => "Chroma key";

    [JsonIgnore]
    public override bool IsActive => IsEnabled && !IsSuspended;
}
