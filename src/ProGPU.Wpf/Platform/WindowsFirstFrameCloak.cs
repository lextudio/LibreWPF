using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Keeps a window that is shown for the first time off the screen until it has a picture: Windows paints it white, and the
/// first frame of a program can take a second or two. The window is shown and can be active all the same.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsFirstFrameCloak
{
    private const int DwmwaCloak = 13;

    // A window that never draws must not stay invisible.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(5);

    private readonly Timer _timer;
    private nint _window;

    private WindowsFirstFrameCloak(nint window)
    {
        _window = window;
        _timer = new Timer(static state => ((WindowsFirstFrameCloak)state!).Remove(), this, s_limit, Timeout.InfiniteTimeSpan);
    }

    internal static WindowsFirstFrameCloak? TryCreate(nint window) =>
        window != 0 && Set(window, cloak: true) ? new WindowsFirstFrameCloak(window) : null;

    internal bool IsActive => Volatile.Read(ref _window) != 0;

    /// <summary>Shows the window. Any thread, any number of times.</summary>
    internal void Remove()
    {
        nint window = Interlocked.Exchange(ref _window, 0);
        if (window != 0)
        {
            Set(window, cloak: false);
            _timer.Dispose();
        }
    }

    private static bool Set(nint window, bool cloak)
    {
        int value = cloak ? 1 : 0;
        return DwmSetWindowAttribute(window, DwmwaCloak, ref value, sizeof(int)) >= 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
