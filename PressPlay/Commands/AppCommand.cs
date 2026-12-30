using System.Windows.Input;
using PressPlay.Icons;

namespace PressPlay.Commands;

/// <summary>A key with its modifiers, as in Ctrl+S.</summary>
public readonly record struct Shortcut(Key Key, ModifierKeys Modifiers = ModifierKeys.None)
{
    /// <summary>Keys that write something and must not act as shortcuts while there is a text box in use.</summary>
    public bool IsTyping => !Modifiers.HasFlag(ModifierKeys.Control) && !Modifiers.HasFlag(ModifierKeys.Alt) && Key is not (>= Key.F1 and <= Key.F24);

    /// <summary>Shortcuts that text boxes already understand in their own way.</summary>
    public bool IsEditing => Modifiers == ModifierKeys.Control && Key is Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.A or Key.Left or Key.Right or Key.Home or Key.End or Key.Back or Key.Delete;

    public override string ToString()
    {
        var text = "";
        if (Modifiers.HasFlag(ModifierKeys.Control)) text += "Ctrl+";
        if (Modifiers.HasFlag(ModifierKeys.Alt)) text += "Alt+";
        if (Modifiers.HasFlag(ModifierKeys.Shift)) text += "Shift+";
        return text + Key switch
        {
            Key.OemComma => ",", Key.OemPeriod => ".", Key.OemPlus or Key.Add => "+", Key.OemMinus or Key.Subtract => "−",
            Key.Left => "←", Key.Right => "→", Key.Up => "↑", Key.Down => "↓",
            Key.Delete => "Del", Key.Space => "Space", Key.Escape => "Esc", Key.Return => "Enter",
            >= Key.D0 and <= Key.D9 => (Key - Key.D0).ToString(),
            _ => Key.ToString()
        };
    }
}

/// <summary>Something the user can do, wherever it is offered: a menu, a button, a key.</summary>
public sealed class AppCommand
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Group { get; init; }
    public required Action Run { get; init; }
    public Func<bool>? Can { get; init; }

    /// <summary>For commands that switch something on and off.</summary>
    public Func<bool>? IsOn { get; init; }

    public IconKind Icon { get; init; }
    public IReadOnlyList<Shortcut> Keys { get; init; } = Array.Empty<Shortcut>();

    /// <summary>One sentence about what it is for, if the name isn't enough.</summary>
    public string Help { get; init; } = "";

    /// <summary>Holding the key repeats it.</summary>
    public bool CanRepeat { get; init; }

    public bool CanRun => Can?.Invoke() ?? true;
    public string KeyText => Keys.Count > 0 ? Keys[0].ToString() : "";

    /// <summary>Name, key and explanation, for the tooltip of a button.</summary>
    public string Tip => Name + (Keys.Count > 0 ? $"  ({KeyText})" : "") + (Help.Length > 0 ? "\n" + Help : "");
}
