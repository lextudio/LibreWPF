using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The displays as AppKit knows them, and the only source of them on macOS. GLFW lists only displays that are awake, so
/// behind a locked screen it has none at all, although windows still have their place on the desktop.
/// </summary>
internal static partial class MacScreens
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";

    /// <summary>A rectangle in AppKit's desktop: the origin is the primary screen's bottom left, and Y goes up.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct ScreenRect(double X, double Y, double Width, double Height);

    internal readonly record struct Screen(string? Name, ScreenRect Frame, ScreenRect VisibleFrame, double Scale);

    /// <summary>Empty when AppKit has no screens, or on another platform.</summary>
    internal static IReadOnlyList<WpfMonitorInfo> GetMonitors()
    {
        if (!OperatingSystem.IsMacOS())
            return [];

        nint pool = AutoreleasePoolPush();
        try
        {
            nint screenClass = GetClass("NSScreen");
            nint screens = screenClass == 0 ? 0 : Send(screenClass, Selector("screens"));
            var found = new List<Screen>();
            nuint count = screens == 0 ? 0 : SendUnsigned(screens, Selector("count"));
            for (nuint i = 0; i < count; i++)
            {
                nint screen = SendIndex(screens, Selector("objectAtIndex:"), i);
                found.Add(new(GetName(screen), GetRect(screen, "frame"), GetRect(screen, "visibleFrame"),
                    SendDouble(screen, Selector("backingScaleFactor"))));
            }
            return ToMonitors(found);
        }
        finally
        {
            AutoreleasePoolPop(pool);
        }
    }

    /// <summary>The primary display and its backing scale.</summary>
    internal static bool TryGetPrimaryScale(out nint display, out float scale)
    {
        IReadOnlyList<WpfMonitorInfo> monitors = GetMonitors();
        display = monitors.Count == 0 ? 0 : (nint)CGMainDisplayID();
        scale = monitors.Count == 0 ? 0 : (float)monitors[0].DpiScale;
        return display != 0;
    }

    /// <summary>The same screens in the desktop WPF windows use: the origin is the primary screen's top left, and Y goes down.</summary>
    internal static IReadOnlyList<WpfMonitorInfo> ToMonitors(IReadOnlyList<Screen> screens)
    {
        var monitors = new List<WpfMonitorInfo>(screens.Count);
        foreach (Screen screen in screens)
        {
            // The first screen is the primary one, whichever has the focus.
            double top = screens[0].Frame.Height;
            ScreenRect frame = screen.Frame, visible = screen.VisibleFrame;
            if (!(frame.Width > 0 && frame.Height > 0))
                continue;
            if (!(visible.Width > 0 && visible.Height > 0))
                visible = frame;
            monitors.Add(new WpfMonitorInfo(screen.Name ?? $"Display {monitors.Count + 1}",
                Round(frame.X), Round(top - frame.Y - frame.Height), Round(frame.Width), Round(frame.Height),
                screen.Scale is > 0 and <= 8 ? screen.Scale : 1, IsPrimary: monitors.Count == 0)
            {
                WorkAreaX = Round(visible.X),
                WorkAreaY = Round(top - visible.Y - visible.Height),
                WorkAreaWidth = Round(visible.Width),
                WorkAreaHeight = Round(visible.Height),
                UsesLogicalCoordinates = true,
            });
        }
        return monitors;

        static int Round(double value) => checked((int)Math.Round(value));
    }

    private static string? GetName(nint screen)
    {
        nint name = Send(screen, Selector("localizedName"));
        return name == 0 ? null : Marshal.PtrToStringUTF8(Send(name, Selector("UTF8String")));
    }

    private static ScreenRect GetRect(nint screen, string selector)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return SendRect(screen, Selector(selector));
        SendRectIntel(out ScreenRect rect, screen, Selector(selector));
        return rect;
    }

    [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static partial uint CGMainDisplayID();
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_autoreleasePoolPush")]
    private static partial nint AutoreleasePoolPush();
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_autoreleasePoolPop")]
    private static partial void AutoreleasePoolPop(nint pool);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Selector(string name);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendIndex(nint receiver, nint selector, nuint index);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nuint SendUnsigned(nint receiver, nint selector);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial double SendDouble(nint receiver, nint selector);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial ScreenRect SendRect(nint receiver, nint selector);
    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend_stret")]
    private static partial void SendRectIntel(out ScreenRect result, nint receiver, nint selector);
}
