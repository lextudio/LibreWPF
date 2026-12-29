using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Tells an X11 window manager that a window does not want the keyboard focus when it appears.</summary>
/// <remarks>
/// GLFW only leaves out its own request for the focus; a window manager still gives it to a new window, and the next keys then
/// miss the input method. A user time of zero is how the window managers' standard (EWMH) says "not on mapping". A click or a
/// request for activation still gives the window the focus.
/// </remarks>
internal static unsafe class X11FocusOnMap
{
    private const string X11Library = "libX11.so.6";
    private const int PropModeReplace = 0;
    private const nuint XaCardinal = 6;

    internal static void Decline(nint display, nuint window)
    {
        if (display == 0 || window == 0)
        {
            return;
        }

        nint userTime = 0;
        _ = XChangeProperty(display, window, XInternAtom(display, "_NET_WM_USER_TIME", onlyIfExists: 0), XaCardinal,
            format: 32, PropModeReplace, &userTime, elementCount: 1);
    }

    [DllImport(X11Library, CharSet = CharSet.Ansi)]
    private static extern nuint XInternAtom(nint display, string atomName, int onlyIfExists);

    [DllImport(X11Library)]
    private static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode,
        void* data, int elementCount);
}
