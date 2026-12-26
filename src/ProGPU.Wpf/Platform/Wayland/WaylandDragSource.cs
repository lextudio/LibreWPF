using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NWayland;
using NWayland.Protocols.Wayland;
using LeXtudio.UI.Hosting;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>A WPF drag that left its window: the compositor carries it to whoever is under the pointer.</summary>
/// <remarks>
/// From the start of it the compositor, not the window, has the pointer: the button release ends the drag, and the
/// windows of this application hear of it as of any drag from outside (see <see cref="WaylandDataDevice"/>).
/// </remarks>
internal sealed class WaylandDragSource
{
    internal const string DataType = "application/x-librewpf-drag";
    private readonly WaylandConnection _connection;
    private readonly WlDataSource _source;
    private readonly Action<int> _completed;
    private WlDataDeviceManager.DndActionEnum _action;
    private bool _isReleased;
    private bool _isEnded;

    private WaylandDragSource(WaylandConnection connection, WlDataSource source, Action<int> completed)
    {
        _connection = connection;
        _source = source;
        _completed = completed;
    }

    internal static WaylandDragSource Start(
        WaylandConnection connection,
        WlDataDeviceManager manager,
        WlDataDevice device,
        WaylandWindow pressed,
        uint serial,
        ClipboardCopy copy,
        int allowedEffects,
        Action<int> completed)
    {
        var listener = new SourceListener(copy);
        WlDataSource source = manager.CreateDataSource(listener);
        // Data without any form for others can still go to another window of this application.
        source.Offer(DataType);
        foreach (string type in WaylandDataDevice.GetOfferedTypes(copy))
        {
            source.Offer(type);
        }

        source.SetActions(ToActions(allowedEffects));
        var drag = new WaylandDragSource(connection, source, completed);
        listener.Drag = drag;
        // Its own windows get it from here, those of Windows Forms too, instead of waiting for this application's answer.
        DragDropHost.Dragged = copy;
        device.StartDrag(source, pressed.Surface!, null!, serial);
        connection.Flush();
        return drag;
    }

    internal static WlDataDeviceManager.DndActionEnum ToActions(int effects)
    {
        var actions = WlDataDeviceManager.DndActionEnum.None;
        if ((effects & (int)WpfDragDropEffects.Copy) != 0)
        {
            actions |= WlDataDeviceManager.DndActionEnum.Copy;
        }

        if ((effects & (int)WpfDragDropEffects.Move) != 0)
        {
            actions |= WlDataDeviceManager.DndActionEnum.Move;
        }

        // Link has no counterpart, and an empty set refuses every target.
        return actions == WlDataDeviceManager.DndActionEnum.None ? WlDataDeviceManager.DndActionEnum.Copy : actions;
    }

    internal static int ToEffect(WlDataDeviceManager.DndActionEnum action) => action switch
    {
        WlDataDeviceManager.DndActionEnum.Copy => (int)WpfDragDropEffects.Copy,
        WlDataDeviceManager.DndActionEnum.Move => (int)WpfDragDropEffects.Move,
        _ => (int)WpfDragDropEffects.None,
    };

    /// <summary>The button came up: the compositor keeps the release, so WPF is told here.</summary>
    private void Release()
    {
        if (!_isReleased)
        {
            _isReleased = true;
            _connection.Input.EndWindowDrag();
        }
    }

    private void End(int effect)
    {
        if (_isEnded)
        {
            return;
        }

        _isEnded = true;
        Release();
        // Where GLFW ends a drag too early, its target may still ask for the data.
        Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(
            _ => _connection.PostFromAnyThread(_source.Destroy), TaskScheduler.Default);
        DragDropHost.Dragged = null;
        _connection.Data!.ForgetDragSource(this);
        _connection.Flush();
        _completed(effect);
    }

    private sealed class SourceListener(ClipboardCopy copy) : WlDataSource.Listener
    {
        internal WaylandDragSource? Drag { get; set; }

        protected override void Send(WlDataSource eventSender, string mimeType, WaylandFd fd)
        {
            WaylandDataDevice.Send(copy, mimeType, fd);
        }

        protected override void Action(WlDataSource eventSender, WlDataDeviceManager.DndActionEnum dndAction)
        {
            if (Drag != null)
            {
                Drag._action = dndAction;
            }
        }

        protected override void DndDropPerformed(WlDataSource eventSender) => Drag?.Release();

        protected override void DndFinished(WlDataSource eventSender)
        {
            // sway says so too when a window of GLFW lets go of a drag that goes on.
            if (Drag is { _isReleased: true } drag)
            {
                drag.End(ToEffect(drag._action));
            }
        }

        // Also when it was dropped where nobody takes it.
        protected override void Cancelled(WlDataSource eventSender) => Drag?.End((int)WpfDragDropEffects.None);
    }
}
