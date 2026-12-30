namespace PressPlay.Models;

/// <summary>What the ways of mixing a picture with the one underneath are called.</summary>
public static class BlendNames
{
    public static string NameOf(BlendMode mode) => mode switch
    {
        BlendMode.ColorDodge => "Colour dodge",
        BlendMode.ColorBurn => "Colour burn",
        BlendMode.HardLight => "Hard light",
        BlendMode.SoftLight => "Soft light",
        BlendMode.Additive => "Add",
        _ => mode.ToString()
    };
}
