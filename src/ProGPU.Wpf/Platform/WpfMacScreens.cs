using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Reads macOS screen geometry through AppKit, in the top-left desktop coordinates GLFW monitors use.</summary>
internal static partial class WpfMacScreens
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct CGRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    /// <summary>
    /// AppKit frames have their origin at the bottom-left of the primary screen; the desktop
    /// coordinates of the monitor list have it at the top-left of the primary screen.
    /// </summary>
    internal static (double X, double Y) ToDesktopCenter(CGRect frame, double primaryScreenHeight) =>
        (frame.X + frame.Width / 2d, primaryScreenHeight - (frame.Y + frame.Height) + frame.Height / 2d);

    /// <summary>The center of <c>NSScreen.main</c>: the screen with keyboard focus, else the menu bar screen.</summary>
    internal static bool TryGetMainScreenCenter(out double x, out double y)
    {
        x = y = 0;
        if (!OperatingSystem.IsMacOS() ||
            !NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _))
        {
            return false;
        }

        nint screenClass = GetClass("NSScreen");
        if (screenClass == 0)
        {
            return false;
        }

        nint main = SendObject(screenClass, Selector("mainScreen"));
        nint screens = SendObject(screenClass, Selector("screens"));
        if (main == 0 || screens == 0 || SendLong(screens, Selector("count")) == 0)
        {
            return false;
        }

        nint primary = SendObjectLong(screens, Selector("objectAtIndex:"), 0);
        CGRect mainFrame = SendRect(main, Selector("frame"));
        CGRect primaryFrame = SendRect(primary, Selector("frame"));
        if (!double.IsFinite(mainFrame.Width) || mainFrame.Width <= 0 || primaryFrame.Height <= 0)
        {
            return false;
        }

        (x, y) = ToDesktopCenter(mainFrame, primaryFrame.Height);
        return true;
    }

    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";

    private static nint Selector(string name) => RegisterName(name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint RegisterName(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObjectLong(nint receiver, nint selector, long value);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial long SendLong(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial CGRect SendRect(nint receiver, nint selector);
}
