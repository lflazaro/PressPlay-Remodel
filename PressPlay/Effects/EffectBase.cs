using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PressPlay.Effects;

/// <summary>
/// Parameters of an effect on one timeline clip. The classes only hold settings; the pixels are
/// processed by the stateless code in <c>Rendering</c>, so preview and export can run in parallel.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(ColorCorrectionEffect), "color")]
[JsonDerivedType(typeof(ChromaKeyEffect), "chromaKey")]
[JsonDerivedType(typeof(IdentityMaskEffect), "identityMask")]
public abstract partial class EffectBase : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled = true;

    [JsonIgnore]
    public abstract string DisplayName { get; }

    /// <summary>True when the effect is on and would change the picture.</summary>
    [JsonIgnore]
    public abstract bool IsActive { get; }

    public virtual EffectBase Clone() => (EffectBase)MemberwiseClone();
}
