using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PressPlay.Controls;

/// <summary>A monitor, in pixels.</summary>
public sealed record Screen(int Left, int Top, int Width, int Height, bool IsPrimary);

/// <summary>Puts windows over a whole monitor, whatever its scale is.</summary>
public static class Screens
{
    public static IReadOnlyList<Screen> All()
    {
        var list = new List<Screen>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Area _, IntPtr _) =>
        {
            var info = new Info { Size = Marshal.SizeOf<Info>() };
            if (GetMonitorInfo(monitor, ref info))
                list.Add(new Screen(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top, (info.Flags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>The monitor where a window is.</summary>
    public static Screen? Of(Window window)
    {
        var info = new Info { Size = Marshal.SizeOf<Info>() };
        return GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(window).Handle, 2), ref info)
            ? new Screen(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top, (info.Flags & 1) != 0) : null;
    }

    /// <summary>The one after the monitor of a window, or the same one if there are no more.</summary>
    public static Screen? Other(Window window) => Of(window) is { } here ? All().FirstOrDefault(s => (s.Left, s.Top) != (here.Left, here.Top)) ?? here : null;

    /// <summary>Covers a monitor completely, also the task bar.</summary>
    public static void Cover(Window window, Screen screen)
    {
        var handle = new WindowInteropHelper(window).Handle;
        // Twice: moving to a monitor with another scale makes Windows change the size in between.
        for (int i = 0; i < 2; i++)
            SetWindowPos(handle, IntPtr.Zero, screen.Left, screen.Top, screen.Width, screen.Height, 0x0004 | 0x0010 | 0x0020);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Area { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public int Size; public Area Monitor, Work; public int Flags; }

    private delegate bool EachMonitor(IntPtr monitor, IntPtr context, ref Area area, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr context, IntPtr clip, EachMonitor each, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref Info info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, int flags);
}
