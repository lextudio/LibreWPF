using System.Numerics;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Moves a window with the pointer while the button is held in another window of the program.</summary>
/// <remarks>
/// Win32's move by the caption (WM_NCLBUTTONDOWN) of a window that has just been torn off another one, as docking
/// libraries do. The window manager's move would take the pointer from the window with the press, which would then
/// never hear of the release that ends the drag. On X11 the program can place its windows itself, and the window with
/// the press keeps hearing where the pointer goes.
/// </remarks>
internal static class X11WindowFollower
{
    private static WeakReference<IWindow>? s_pressed;
    private static (IWindow Window, Vector2 Grip)? s_follower;

    internal static void NotePress(object eventSource)
    {
        if (OperatingSystem.IsLinux() && eventSource is IWindow { Native.X11: not null } view)
        {
            s_pressed = new(view);
        }
    }

    internal static bool TryFollow(IView view)
    {
        if (view is not IWindow window || s_pressed?.TryGetTarget(out IWindow? pressed) != true || ReferenceEquals(pressed, window) ||
            !X11PointerButtons.IsHeld(pressed!, Silk.NET.Input.MouseButton.Left) ||
            !X11PointerButtons.TryGetPointer(window, out Vector2 pointer))
        {
            return false;
        }

        s_follower = (window, pointer - new Vector2(window.Position.X, window.Position.Y));
        return true;
    }

    /// <summary>The window with the press saw the pointer move.</summary>
    internal static void OnPointerMoved(object eventSource, Vector2 position)
    {
        if (s_follower is not { } follower || s_pressed?.TryGetTarget(out IWindow? pressed) != true ||
            !ReferenceEquals(pressed, eventSource))
        {
            return;
        }

        // The release may have gone elsewhere, as to a window manager that took the pointer.
        if (!X11PointerButtons.IsHeld(pressed!, Silk.NET.Input.MouseButton.Left))
        {
            s_follower = null;
            return;
        }

        Vector2 origin = new Vector2(pressed.Position.X, pressed.Position.Y) + position - follower.Grip;
        var target = new Vector2D<int>((int)MathF.Round(origin.X), (int)MathF.Round(origin.Y));
        if (follower.Window.Position != target)
        {
            follower.Window.Position = target;
        }
    }

    internal static void OnReleased(object eventSource)
    {
        if (s_pressed?.TryGetTarget(out IWindow? pressed) == true && ReferenceEquals(pressed, eventSource))
        {
            s_follower = null;
            s_pressed = null;
        }
    }
}
