using System.Runtime.InteropServices;
using Silk.NET.Windowing;
using SilkInput = Silk.NET.Input;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Which mouse buttons the X server holds down, whatever GLFW says.</summary>
/// <remarks>
/// GLFW reports every held button as released when its window loses the focus. That is what happens when a program
/// shows a window while the user still holds the button, such as a pane torn off by a docking library, and the drag
/// would end there. The X server still sends the real release to the window that holds the pointer grab.
/// A closed window has the number 0; to ask the X server for that one ends the process.
/// </remarks>
internal static class X11PointerButtons
{
    private const string X11Library = "libX11.so.6";
    private static bool s_unavailable;

    internal static bool IsHeld(object eventSource, SilkInput.MouseButton button)
    {
        if (s_unavailable || !OperatingSystem.IsLinux() || eventSource is not IView { Native.X11: { } x11 } ||
            x11.Display == IntPtr.Zero || x11.Window == 0)
        {
            return false;
        }

        uint mask = button switch
        {
            SilkInput.MouseButton.Left => 1u << 8,
            SilkInput.MouseButton.Middle => 1u << 9,
            SilkInput.MouseButton.Right => 1u << 10,
            _ => 0,
        };
        if (mask == 0)
        {
            return false;
        }

        try
        {
            return XQueryPointer(x11.Display, (UIntPtr)x11.Window, out _, out _, out _, out _, out _, out _, out uint state) != 0 &&
                (state & mask) != 0;
        }
        catch (DllNotFoundException)
        {
            s_unavailable = true;
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            s_unavailable = true;
            return false;
        }
    }

    /// <summary>The pointer on the screen, as the X server knows it.</summary>
    internal static bool TryGetPointer(object window, out System.Numerics.Vector2 pointer)
    {
        pointer = default;
        if (s_unavailable || !OperatingSystem.IsLinux() || window is not IView { Native.X11: { } x11 } ||
            x11.Display == IntPtr.Zero || x11.Window == 0)
        {
            return false;
        }

        try
        {
            if (XQueryPointer(x11.Display, (UIntPtr)x11.Window, out _, out _, out int x, out int y, out _, out _, out _) == 0)
            {
                return false;
            }

            pointer = new(x, y);
            return true;
        }
        catch (DllNotFoundException)
        {
            s_unavailable = true;
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            s_unavailable = true;
            return false;
        }
    }

    [DllImport(X11Library)]
    private static extern int XQueryPointer(
        IntPtr display,
        UIntPtr window,
        out UIntPtr rootReturn,
        out UIntPtr childReturn,
        out int rootXReturn,
        out int rootYReturn,
        out int windowXReturn,
        out int windowYReturn,
        out uint maskReturn);
}
