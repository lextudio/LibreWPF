using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using NWayland;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.WpPrimarySelectionUnstableV1;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>
/// The primary selection (zwp_primary_selection_v1): the text last selected anywhere, which a middle click pastes.
/// </summary>
/// <remarks>
/// It works like the clipboard: the compositor holds no data, who pastes gets a pipe from who selected, and what this
/// process selected is answered from memory instead of through the compositor.
/// </remarks>
internal sealed unsafe class WaylandPrimarySelection
{
    private readonly WaylandConnection _connection;
    private readonly ZwpPrimarySelectionDeviceManagerV1 _manager;
    private readonly ZwpPrimarySelectionDeviceV1 _device;
    private readonly Dictionary<nint, OfferListener> _offers = new();
    private ZwpPrimarySelectionOfferV1? _selection;
    private SourceListener? _source;

    internal WaylandPrimarySelection(
        WaylandConnection connection, ZwpPrimarySelectionDeviceManagerV1 manager, WlSeat seat)
    {
        _connection = connection;
        _manager = manager;
        _device = manager.GetDevice(seat, new DeviceListener(this));
    }

    /// <returns>False when the compositor would refuse: no input event of this application to name.</returns>
    /// <remarks>
    /// Unlike the clipboard, keyboard focus is not required: text is selected with the pointer, and the selection
    /// request names that pointer event.
    /// </remarks>
    internal bool TrySetText(string? text)
    {
        if (string.IsNullOrEmpty(text) || !_connection.Input.TryGetLastSerial(out uint serial))
        {
            return false;
        }

        if (_source?.Text == text)
        {
            return true;
        }

        var listener = new SourceListener(this, text);
        ZwpPrimarySelectionSourceV1 source = _manager.CreateSource(listener);
        foreach (string type in WaylandDataDevice.s_textTypes)
        {
            source.Offer(type);
        }

        _device.SetSelection(source, serial);
        _source = listener;
        _connection.Flush();
        return true;
    }

    /// <returns>False when the compositor has offered nothing.</returns>
    internal bool TryGetText(out string? text)
    {
        text = _source?.Text;
        if (_source != null)
        {
            return true;
        }

        if (_selection == null)
        {
            return false;
        }

        if (_offers.TryGetValue(_selection.Handle, out OfferListener? offered) &&
            WaylandDataDevice.ChooseType(offered.Types, WaylandDataDevice.s_textTypes) is { } type &&
            Request(_selection, type) is { } descriptor)
        {
            text = WaylandDataDevice.DecodeText(WaylandDataDevice.ReadToEnd(descriptor, WaylandDataDevice.s_patience));
        }

        return text != null;
    }

    private void SelectionChanged(ZwpPrimarySelectionOfferV1? offer)
    {
        if (_selection != null && _selection.Handle != offer?.Handle && _offers.Remove(_selection.Handle))
        {
            _selection.Destroy();
        }

        _selection = offer;
    }

    private int? Request(ZwpPrimarySelectionOfferV1 offer, string type)
    {
        int* ends = stackalloc int[2];
        if (pipe2(ends, CloseOnExec) != 0)
        {
            return null;
        }

        offer.Receive(type, ends[1]);
        // The request carries a copy of the descriptor. With this one open the data would never end.
        _connection.Flush();
        close(ends[1]);
        return ends[0];
    }

    private sealed class DeviceListener(WaylandPrimarySelection owner) : ZwpPrimarySelectionDeviceV1.Listener
    {
        protected override void DataOffer(
            ZwpPrimarySelectionDeviceV1 eventSender,
            NewId<ZwpPrimarySelectionOfferV1, ZwpPrimarySelectionOfferV1.Listener> offer)
        {
            var listener = new OfferListener();
            owner._offers[offer.GetAndConsume(listener).Handle] = listener;
        }

        protected override void Selection(ZwpPrimarySelectionDeviceV1 eventSender, ZwpPrimarySelectionOfferV1 id) =>
            owner.SelectionChanged(id);
    }

    private sealed class OfferListener : ZwpPrimarySelectionOfferV1.Listener
    {
        internal HashSet<string> Types { get; } = new();

        protected override void Offer(ZwpPrimarySelectionOfferV1 eventSender, string mimeType) => Types.Add(mimeType);
    }

    private sealed class SourceListener(WaylandPrimarySelection owner, string text) : ZwpPrimarySelectionSourceV1.Listener
    {
        internal string Text => text;

        protected override void Send(ZwpPrimarySelectionSourceV1 eventSender, string mimeType, WaylandFd fd)
        {
            int descriptor = fd.Consume();
            byte[] data = Encoding.UTF8.GetBytes(text);
            Task.Run(() => WaylandDataDevice.WriteAll(descriptor, data, TimeSpan.FromSeconds(30)));
        }

        protected override void Cancelled(ZwpPrimarySelectionSourceV1 eventSender)
        {
            eventSender.Destroy();
            if (ReferenceEquals(owner._source, this))
            {
                owner._source = null;
            }
        }
    }

    private const int CloseOnExec = 0x80000;

    [DllImport("libc")]
    private static extern int pipe2(int* ends, int flags);

    [DllImport("libc")]
    private static extern int close(int fd);
}
