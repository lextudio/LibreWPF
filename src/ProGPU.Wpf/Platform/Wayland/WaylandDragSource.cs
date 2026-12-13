using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NWayland;
using NWayland.Protocols.Wayland;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>A WPF drag that left its window: the compositor carries it to whoever is under the pointer.</summary>
/// <remarks>
/// From the start of it the compositor, not the window, has the pointer: the button release ends the drag, and the
/// windows of this application hear of it as of any drag from outside (see <see cref="WaylandDataDevice"/>).
/// </remarks>
internal sealed class WaylandDragSource
{
    /// <summary>Marks a drag of this application, whose data its windows never ask the compositor for.</summary>
    internal const string DataType = "application/x-librewpf-drag";
    private const string UriList = "text/uri-list";
    private static readonly string[] s_textTypes = ["text/plain;charset=utf-8", "UTF8_STRING", "text/plain", "TEXT", "STRING"];

    private readonly WaylandConnection _connection;
    private readonly WlDataSource _source;
    private readonly Action<int> _completed;
    private WlDataDeviceManager.DndActionEnum _action;
    private bool _isReleased;
    private bool _isEnded;

    private WaylandDragSource(WaylandConnection connection, WlDataSource source, PortableDragPayload payload, Action<int> completed)
    {
        _connection = connection;
        _source = source;
        _completed = completed;
        Data = new WpfDragDropData(payload.Files, payload.Text);
    }

    /// <summary>What the windows of this application are told is dragged over them.</summary>
    internal WpfDragDropData Data { get; }

    internal static WaylandDragSource Start(
        WaylandConnection connection,
        WlDataDeviceManager manager,
        WlDataDevice device,
        WaylandWindow pressed,
        uint serial,
        PortableDragPayload payload,
        int allowedEffects,
        Action<int> completed)
    {
        var listener = new SourceListener(payload);
        WlDataSource source = manager.CreateDataSource(listener);
        source.Offer(DataType);
        if (payload.Files.Count > 0)
        {
            source.Offer(UriList);
        }

        if (!string.IsNullOrEmpty(payload.Text))
        {
            foreach (string type in s_textTypes)
            {
                source.Offer(type);
            }
        }

        source.SetActions(ToActions(allowedEffects));
        var drag = new WaylandDragSource(connection, source, payload, completed);
        listener.Drag = drag;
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

    /// <summary>The URIs of local files, as RFC 2483 lists them.</summary>
    internal static string ToUriList(IReadOnlyList<string> files) =>
        string.Concat(files.Select(file => new Uri(file).AbsoluteUri + "\r\n"));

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
        _source.Destroy();
        _connection.Data!.ForgetDragSource(this);
        _connection.Flush();
        _completed(effect);
    }

    private sealed class SourceListener(PortableDragPayload payload) : WlDataSource.Listener
    {
        internal WaylandDragSource? Drag { get; set; }

        protected override void Send(WlDataSource eventSender, string mimeType, WaylandFd fd)
        {
            int descriptor = fd.Consume();
            byte[] data = mimeType == UriList ? Encoding.UTF8.GetBytes(ToUriList(payload.Files))
                : s_textTypes.Contains(mimeType) ? Encoding.UTF8.GetBytes(payload.Text ?? string.Empty)
                : [];
            Task.Run(() => WaylandDataDevice.WriteAll(descriptor, data, TimeSpan.FromSeconds(30)));
        }

        protected override void Action(WlDataSource eventSender, WlDataDeviceManager.DndActionEnum dndAction)
        {
            if (Drag != null)
            {
                Drag._action = dndAction;
            }
        }

        protected override void DndDropPerformed(WlDataSource eventSender) => Drag?.Release();

        protected override void DndFinished(WlDataSource eventSender) => Drag?.End(ToEffect(Drag._action));

        // Also when it was dropped where nobody takes it.
        protected override void Cancelled(WlDataSource eventSender) => Drag?.End((int)WpfDragDropEffects.None);
    }
}
