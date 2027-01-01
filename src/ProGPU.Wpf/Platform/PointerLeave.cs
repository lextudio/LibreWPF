using System;
using System.Collections.Generic;
using Silk.NET.GLFW;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Holds back that the pointer left a window until the native events that came together are handled, and for as long as the
/// pointer is in another window of the program. The order of the two reports does not matter: Windows tells the new window
/// first. That other window may be a tooltip, which WPF does not count as a place of the pointer: the window under it is left
/// only when the tooltip is. X11 also reports a leave and an enter for a grab that moved nothing.
/// </summary>
internal static class PointerLeave
{
    [ThreadStatic]
    private static object? s_inside;
    [ThreadStatic]
    private static Action? s_move;
    [ThreadStatic]
    private static Dictionary<object, Action>? s_left;

    /// <param name="window">The window that the pointer left.</param>
    /// <param name="deliver">Tells WPF.</param>
    internal static void Left(object window, Action deliver)
    {
        if (ReferenceEquals(s_inside, window))
        {
            s_inside = null;
            s_move = null;
        }

        (s_left ??= new(ReferenceEqualityComparer.Instance))[window] = deliver;
    }

    /// <summary>The pointer entered a window of this program.</summary>
    /// <param name="window">The window.</param>
    /// <param name="deliverMove">Tells WPF the place, unless another event does: GLFW keeps back a move to the place that it
    /// reported last for this window.</param>
    internal static void Entered(object window, Action deliverMove)
    {
        Inside(window);
        s_move = deliverMove;
    }

    /// <summary>An event tells the place of the pointer in a window of this program.</summary>
    internal static void Inside(object window)
    {
        s_inside = window;
        s_move = null;
        s_left?.Remove(window);
    }

    /// <summary>
    /// The window is going. Where the pointer is now, the next native event tells; until then nothing counts as left, or a
    /// tooltip that closes under the pointer would be opened again.
    /// </summary>
    internal static void Forget(object window)
    {
        s_left?.Remove(window);
        if (!ReferenceEquals(s_inside, window)) return;
        s_inside = null;
        s_move = null;
        s_left?.Clear();
    }

    /// <summary>Called after each batch of native events.</summary>
    internal static void Flush()
    {
        if (s_inside != null)
        {
            Action? move = s_move;
            s_move = null;
            move?.Invoke();
        }
        else if (s_left is { Count: > 0 } left)
        {
            s_left = null;
            foreach (Action deliver in left.Values) deliver();
        }
    }
}
/// <summary>Silk.NET does not pass on that the pointer entered or left a GLFW window.</summary>
internal sealed unsafe class GlfwPointerCrossing : IDisposable
{
    private readonly Func<GlfwCallbacks.CursorEnterCallback?, GlfwCallbacks.CursorEnterCallback?> _setCallback;
    private readonly Action<bool> _crossed;
    private readonly GlfwCallbacks.CursorEnterCallback _callback;
    private readonly GlfwCallbacks.CursorEnterCallback? _previous;
    private bool _attached = true;

    internal GlfwPointerCrossing(nint window, Action<bool> crossed)
        : this(callback => GlfwProvider.GLFW.Value.SetCursorEnterCallback((WindowHandle*)window, callback!), crossed)
    {
    }

    internal GlfwPointerCrossing(Func<GlfwCallbacks.CursorEnterCallback?, GlfwCallbacks.CursorEnterCallback?> setCallback,
        Action<bool> crossed)
    {
        _setCallback = setCallback;
        _crossed = crossed;
        _callback = OnCrossed;
        _previous = setCallback(_callback);
    }

    private void OnCrossed(WindowHandle* window, bool entered)
    {
        _previous?.Invoke(window, entered);
        if (_attached) _crossed(entered);
    }

    /// <summary>For a native window that is gone already.</summary>
    internal void Abandon() => _attached = false;

    public void Dispose()
    {
        if (!_attached) return;
        Abandon();
        GlfwCallbacks.CursorEnterCallback? displaced = _setCallback(_previous);
        if (displaced != _callback) _setCallback(displaced);
    }
}
