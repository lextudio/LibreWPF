using System;
using System.Numerics;
using NWayland;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgToplevelDragV1;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>A window that the program moves along with the pointer, as docking libraries do.</summary>
/// <remarks>
/// Wayland has no request to place a window, and does not say where the pointer is while it is over another one. A drag
/// and drop does both: the compositor carries the window, and tells each window of this application where the pointer
/// is in it. WPF sees neither: it gets the moves and the release of the mouse button that it waits for.
/// </remarks>
internal sealed class WaylandWindowDrag
{
    internal const string DataType = "application/x-librewpf-window";
    // How far outside a window the pointer is put when it left for a place nobody reports.
    private const float Outside = 50;

    private readonly WaylandConnection _connection;
    private readonly WaylandWindow _window;
    private readonly Vector2 _windowOrigin;
    private readonly Vector2 _grip;
    private readonly WlDataSource _source;
    private readonly XdgToplevelDragV1? _toplevelDrag;
    private WaylandWindow? _over;
    private bool _isReleased;

    private WaylandWindowDrag(
        WaylandConnection connection,
        WaylandWindow window,
        Vector2 windowOrigin,
        Vector2 grip,
        WlDataSource source,
        XdgToplevelDragV1? toplevelDrag)
    {
        _connection = connection;
        _window = window;
        _windowOrigin = windowOrigin;
        _grip = grip;
        _source = source;
        _toplevelDrag = toplevelDrag;
    }

    /// <param name="window">What moves.</param>
    /// <param name="pressed">The window with the button press, often the one that moves.</param>
    /// <param name="windowOrigin">Where the window was taken to be before it moved.</param>
    /// <param name="grip">The place of the pointer in the window that moves.</param>
    internal static WaylandWindowDrag Start(
        WaylandConnection connection,
        WlDataDeviceManager manager,
        WlDataDevice device,
        WaylandWindow window,
        WaylandWindow pressed,
        uint serial,
        Vector2 windowOrigin,
        Vector2 grip)
    {
        var listener = new SourceListener();
        WlDataSource source = manager.CreateDataSource(listener);
        source.Offer(DataType);
        source.SetActions(WlDataDeviceManager.DndActionEnum.Move);
        XdgToplevelDragV1? toplevelDrag = connection.ToplevelDrags?.GetXdgToplevelDrag(source, null!);
        var drag = new WaylandWindowDrag(connection, window, windowOrigin, grip, source, toplevelDrag);
        listener.Drag = drag;
        device.StartDrag(source, pressed.Surface!, null!, serial);
        toplevelDrag?.Attach(window.Toplevel!, (int)grip.X, (int)grip.Y);
        connection.Flush();
        return drag;
    }

    internal void Entered(WaylandWindow? window, double x, double y)
    {
        _over = window;
        Moved(x, y);
    }

    internal void Moved(double x, double y)
    {
        if (_over == null || _isReleased)
        {
            return;
        }

        Vector2 pointer = OriginOf(_over) + new Vector2((float)x, (float)y);
        if (_toplevelDrag != null)
        {
            // The compositor carries the window: it is where the pointer is, as far as anybody can tell.
            Vector2 origin = pointer - _grip;
            _window.Follow(new((int)MathF.Round(origin.X), (int)MathF.Round(origin.Y)));
        }

        _connection.Input.MoveDuringWindowDrag(pointer);
    }

    internal void Left()
    {
        if (_over is not { } left)
        {
            return;
        }

        _over = null;
        _connection.Post(() =>
        {
            // Often it has only gone to the next window.
            if (_over == null && !_isReleased)
            {
                _connection.Input.MoveDuringWindowDrag(PlaceOutside(
                    _connection.Input.PointerOnScreen, OriginOf(left), new Vector2(left.Size.X, left.Size.Y)));
            }
        });
    }

    /// <summary>The button came up.</summary>
    internal void Release()
    {
        if (!_isReleased)
        {
            _isReleased = true;
            _connection.Input.EndWindowDrag();
        }
    }

    internal static Vector2 PlaceOutside(Vector2 pointer, Vector2 origin, Vector2 size)
    {
        Vector2 before = pointer - origin;
        Vector2 after = origin + size - pointer;
        float nearest = Math.Min(Math.Min(before.X, before.Y), Math.Min(after.X, after.Y));
        return nearest == before.X ? pointer with { X = origin.X - Outside }
            : nearest == before.Y ? pointer with { Y = origin.Y - Outside }
            : nearest == after.X ? pointer with { X = origin.X + size.X + Outside }
            : pointer with { Y = origin.Y + size.Y + Outside };
    }

    // Where the compositor cannot carry the window, it is still where it was, whatever place the program gave it.
    private Vector2 OriginOf(WaylandWindow window) =>
        ReferenceEquals(window, _window) && _toplevelDrag == null
            ? _windowOrigin
            : new Vector2(window.Position.X, window.Position.Y);

    private void Ended()
    {
        Release();
        _toplevelDrag?.Destroy();
        _source.Destroy();
        _connection.Data!.ForgetWindowDrag(this);
        _connection.Flush();
    }

    private sealed class SourceListener : WlDataSource.Listener
    {
        internal WaylandWindowDrag? Drag { get; set; }

        protected override void Send(WlDataSource eventSender, string mimeType, WaylandFd fd) => fd.Dispose();

        protected override void DndDropPerformed(WlDataSource eventSender) => Drag?.Release();

        protected override void DndFinished(WlDataSource eventSender) => Drag?.Ended();

        // Also when it was dropped where nobody takes it, which is the usual end of moving a window.
        protected override void Cancelled(WlDataSource eventSender) => Drag?.Ended();
    }
}
