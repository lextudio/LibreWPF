using System;
using System.Runtime.InteropServices;
using System.Text;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Tells an X11 window manager whether a window wants a dark or a light title bar, as GTK does. Some follow it.</summary>
internal static class X11ThemeVariant
{
    private const string X11Library = "libX11.so.6";

    /// <param name="isDark">Null takes the wish back.</param>
    internal static void Set(nint display, nint window, bool? isDark)
    {
        if (display == 0 || window == 0)
        {
            return;
        }

        try
        {
            nint property = XInternAtom(display, "_GTK_THEME_VARIANT", 0);
            if (isDark is { } dark)
            {
                byte[] value = Encoding.UTF8.GetBytes(dark ? "dark" : "light");
                XChangeProperty(display, window, property, XInternAtom(display, "UTF8_STRING", 0), 8, 0, value, value.Length);
            }
            else
            {
                XDeleteProperty(display, window, property);
            }

            XFlush(display);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // The title bar stays as it is.
        }
    }

    [DllImport(X11Library, CharSet = CharSet.Ansi)]
    private static extern nint XInternAtom(nint display, string name, int onlyIfExists);

    [DllImport(X11Library)]
    private static extern int XChangeProperty(
        nint display, nint window, nint property, nint type, int format, int mode, byte[] data, int elements);

    [DllImport(X11Library)]
    private static extern int XDeleteProperty(nint display, nint window, nint property);

    [DllImport(X11Library)]
    private static extern int XFlush(nint display);
}
