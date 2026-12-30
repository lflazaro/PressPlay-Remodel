namespace PressPlay.Commands;

/// <summary>A control that uses keys which elsewhere are shortcuts. While it has the keyboard, those are its own.</summary>
public interface IOwnKeys
{
    bool Owns(Shortcut key);
}
