using System.Runtime.InteropServices;

namespace PressPlay.Common;

/// <summary>Keeps the computer from sleeping while something long is being done. The screen may still turn off.</summary>
internal static partial class Awake
{
    private static int _users;

    /// <summary>Both this and the disposal have to come from the same thread, the one of the windows.</summary>
    public static IDisposable Keep()
    {
        if (_users++ == 0) SetThreadExecutionState(0x80000001);
        return new Release();
    }

    private sealed class Release : IDisposable
    {
        private bool _isDone;

        public void Dispose()
        {
            if (_isDone)
                return;
            _isDone = true;
            if (--_users == 0) SetThreadExecutionState(0x80000000);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
