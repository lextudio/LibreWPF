using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Windows does not move or size a minimized window, and a maximized one would lose its place on the whole screen; what counts
/// is the rectangle that the window gets back when it is restored. WPF changes that one too (Window.UpdateHwndRestoreBounds).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRestoreBounds
{
    private const uint MonitorDefaultToNearest = 2;
    private const int ShowMinimizedNoActivate = 7;
    private const int ShowMaximized = 3;
    private const long ExtendedStyleToolWindow = 0x80;
    private const int ExtendedStyleIndex = -20;

    /// <summary>False if the window is neither minimized nor maximized. The values are those of the outer rectangle, in pixels of the screen.</summary>
    internal static bool TrySet(nint window, (int Left, int Top)? position, (int Width, int Height)? size)
    {
        bool isMinimized = IsIconic(window);
        if (!isMinimized && !IsZoomed(window))
        {
            return false;
        }

        var placement = new Placement { Length = (uint)Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(window, ref placement))
        {
            return false;
        }

        // The placement counts from the work area of the monitor, except for tool windows.
        (int X, int Y) origin = default;
        if ((GetWindowLongPtrW(window, ExtendedStyleIndex) & ExtendedStyleToolWindow) == 0)
        {
            Rect target = Change(placement.Normal, position, size, default);
            var monitor = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(MonitorFromRect(ref target, MonitorDefaultToNearest), ref monitor))
            {
                origin = (monitor.Work.Left - monitor.Monitor.Left, monitor.Work.Top - monitor.Monitor.Top);
            }
        }

        placement.Normal = Change(placement.Normal, position, size, origin);
        // Any other command would show a window that is still hidden.
        placement.ShowCommand = !IsWindowVisible(window) ? 0 : isMinimized ? ShowMinimizedNoActivate : ShowMaximized;
        return SetWindowPlacement(window, ref placement);
    }

    internal static Rect Change(Rect normal, (int Left, int Top)? position, (int Width, int Height)? size, (int X, int Y) origin)
    {
        int left = position is { } p ? p.Left - origin.X : normal.Left;
        int top = position is { } q ? q.Top - origin.Y : normal.Top;
        (int width, int height) = size ?? (normal.Right - normal.Left, normal.Bottom - normal.Top);
        return new Rect(left, top, left + width, top + height);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Rect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public uint Length;
        public uint Flags;
        public int ShowCommand;
        public int MinimizedX;
        public int MinimizedY;
        public int MaximizedX;
        public int MaximizedY;
        public Rect Normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(nint window, ref Placement placement);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint window, ref Placement placement);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref Rect rect, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern nint GetWindowLongPtrW(nint window, int index);
}
