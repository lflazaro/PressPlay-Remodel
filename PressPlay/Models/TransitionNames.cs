using PressPlay.Icons;

namespace PressPlay.Models;

/// <summary>What the transitions are called and when to use them.</summary>
public static class TransitionNames
{
    public static string NameOf(TransitionKind kind) => kind switch
    {
        TransitionKind.Dissolve => "Dissolve",
        TransitionKind.WhiteFlash => "White flash",
        TransitionKind.DipToBlack => "Through black",
        TransitionKind.Wipe => "Wipe",
        _ => "Push"
    };

    public static string HelpOf(TransitionKind kind) => kind switch
    {
        TransitionKind.Dissolve => "Time passing",
        TransitionKind.WhiteFlash => "Cut inside a statement",
        TransitionKind.DipToBlack => "Change of subject",
        TransitionKind.Wipe => "Lighter pieces",
        _ => "Lighter pieces"
    };
}
