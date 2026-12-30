using System.Runtime.InteropServices;
using System.Windows;

namespace PressPlay.Common;

/// <summary>The clipboard belongs to every program: for a moment another one may be holding it.</summary>
public static class TextClipboard
{
    public const string Busy = "Another program is using the clipboard. Try again.";

    public static bool HasText => Try(Clipboard.ContainsText, false);

    /// <summary>False if it can't be used now.</summary>
    public static bool Copy(string text) => Try(() =>
    {
        Clipboard.SetText(text);
        return true;
    }, false);

    public static string Read() => Try(Clipboard.GetText, "");

    private static T Try<T>(Func<T> use, T otherwise)
    {
        try
        {
            return use();
        }
        catch (ExternalException ex)
        {
            Log.Warn($"Clipboard: {ex.Message}");
            return otherwise;
        }
    }
}
