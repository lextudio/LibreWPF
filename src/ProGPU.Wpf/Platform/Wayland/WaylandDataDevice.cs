using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LeXtudio.UI.Hosting;
using NWayland;
using NWayland.Protocols.Wayland;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The clipboard, and what is dragged onto a window from another application.</summary>
/// <remarks>
/// The compositor holds no data: who pastes gets a pipe from who copied. An application that asks itself would wait
/// for its own answer, so what this process copied is never read back through the compositor.
/// </remarks>
internal sealed unsafe class WaylandDataDevice
{
    private const string UriList = "text/uri-list";
    // Says whose clipboard it is, also when what was copied has no form for other applications.
    private const string Owned = "application/x-librewpf-clipboard";
    private const string Text = "text/plain;charset=utf-8";
    private const string Rtf = "text/rtf";
    internal static readonly string[] s_textTypes =
        ["text/plain;charset=utf-8", "UTF8_STRING", "text/plain", "TEXT", "STRING"];
    private const string GnomeFiles = "x-special/gnome-copied-files";
    // The other names under which applications ask for the same thing, the best first.
    private static readonly (string Type, string Mime)[] s_aliases =
    [
        .. s_textTypes[1..].Select(type => (type, Text)),
        ("application/rtf", Rtf), ("text/richtext", Rtf),
        ("audio/x-wav", "audio/wav"), (GnomeFiles, UriList),
    ];
    internal static readonly TimeSpan s_patience = TimeSpan.FromSeconds(2);

    private readonly WaylandConnection _connection;
    private readonly WlDataDeviceManager _manager;
    private readonly WlDataDevice _device;
    private readonly Dictionary<nint, OfferListener> _offers = new();
    private WlDataOffer? _selection;
    private SourceListener? _source;
    private Drag? _drag;
    private WaylandWindowDrag? _windowDrag;
    private WaylandDragSource? _dragSource;

    internal WaylandDataDevice(WaylandConnection connection, WlDataDeviceManager manager, WlSeat seat)
    {
        _connection = connection;
        _manager = manager;
        _device = manager.GetDataDevice(seat, new DeviceListener(this));
    }

    /// <returns>False when the compositor refuses: only the application the user works with may copy.</returns>
    internal bool TrySet(ClipboardCopy copy)
    {
        if (_connection.Input.KeyboardWindow == null || !_connection.Input.TryGetLastSerial(out uint serial))
        {
            return false;
        }

        var listener = new SourceListener(this, copy);
        WlDataSource source = _manager.CreateDataSource(listener);
        string mark = Owned + ";copy=" + Guid.NewGuid().ToString("N");
        source.Offer(mark);
        foreach (string type in copy.Types.Concat(s_aliases.Where(alias => copy.Data.ContainsKey(alias.Mime)).Select(alias => alias.Type)))
        {
            source.Offer(type);
        }

        _device.SetSelection(source, serial);
        // It refuses without a word when another application has copied since the event of that serial. What it takes it
        // offers to the focused window, which is one of this process.
        _connection.Display.Roundtrip();
        if (_selection == null || !_offers[_selection.Handle].Types.Contains(mark))
        {
            source.Destroy();
            _connection.Flush();
            return false;
        }

        _source = listener;
        WaylandClipboard.s_offered = copy;
        return true;
    }

    /// <returns>False when the compositor has not told this application what is on the clipboard.</returns>
    internal bool TryGet(out IClipboardContents? contents)
    {
        // Word of what another application has just copied may be on its way.
        _connection.Display.Roundtrip();
        contents = _source?.Copy;
        if (_source != null)
        {
            return true;
        }

        if (_selection == null)
        {
            return _connection.Input.KeyboardWindow != null;
        }

        contents = _offers[_selection.Handle].Contents ??= new OfferContents(this, _selection, _offers[_selection.Handle].Types);
        return true;
    }

    private sealed class OfferContents : IClipboardContents
    {
        private readonly WaylandDataDevice _owner;
        private readonly WlDataOffer _offer;
        // What the other application calls each type.
        private readonly Dictionary<string, string> _names = new();

        internal OfferContents(WaylandDataDevice owner, WlDataOffer offer, HashSet<string> types)
        {
            _owner = owner;
            _offer = offer;
            foreach (string type in types)
            {
                _names[type] = type;
            }

            foreach ((string type, string mime) in s_aliases)
            {
                if (types.Contains(type))
                {
                    _names.TryAdd(mime, type);
                }
            }
        }

        public IReadOnlyCollection<string> Types => _names.Keys;

        public byte[]? Read(string type) =>
            Request(type, out string name) is { } descriptor ? Receive(descriptor, name) : null;

        /// <summary>The request belongs to the thread of the windows; the answer can take its time.</summary>
        public ValueTask<byte[]?> ReadAsync(string type, CancellationToken cancellationToken) =>
            WaylandConnection.Current == _owner._connection && Request(type, out string name) is { } descriptor
                ? new(Task.Run(() => Receive(descriptor, name), CancellationToken.None).WaitAsync(cancellationToken))
                : default;

        private int? Request(string type, out string name)
        {
            // The offer ends when something else is copied.
            if (_names.TryGetValue(type, out string? known) && ReferenceEquals(_owner._selection, _offer))
            {
                name = known;
                return _owner.Request(_offer, name);
            }

            name = string.Empty;
            return null;
        }

        private static byte[]? Receive(int descriptor, string name)
        {
            byte[]? data = ReadToEnd(descriptor, s_patience);
            return data != null && name == GnomeFiles
                // The first line says whether the files were copied or cut.
                ? Encoding.UTF8.GetBytes(string.Join('\n', Encoding.UTF8.GetString(data).Split('\n').Skip(1)))
                : data;
        }
    }

    internal static string? ChooseType(IReadOnlyCollection<string> offered, params string[] wanted) =>
        wanted.FirstOrDefault(offered.Contains);

    internal static string? DecodeText(byte[]? data) =>
        data == null ? null : Encoding.UTF8.GetString(data).TrimEnd('\0');

    /// <summary>The local files of a text/uri-list (RFC 2483), and the rest of it as text.</summary>
    internal static WpfDragDropData ParseUriList(string list)
    {
        var files = new List<string>();
        var others = new List<string>();
        foreach (string line in list.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line[0] == '#')
            {
                continue;
            }

            // The host in file://host/path names this computer.
            if (Uri.TryCreate(line, UriKind.Absolute, out Uri? uri) && uri.IsFile)
            {
                files.Add(Uri.UnescapeDataString(uri.AbsolutePath));
            }
            else
            {
                others.Add(line);
            }
        }

        return new WpfDragDropData(files, others.Count > 0 ? string.Join(Environment.NewLine, others) : null);
    }

    // ---- Dragging ----

    internal bool IsWindowDragged => _windowDrag != null;

    internal bool TryStartWindowDrag(
        WaylandWindow window, WaylandWindow pressed, uint serial, System.Numerics.Vector2 windowOrigin, System.Numerics.Vector2 grip)
    {
        // Older ones do not tell the source how a drag ended.
        if (_windowDrag != null || _manager.Version < 3)
        {
            return false;
        }

        _windowDrag = WaylandWindowDrag.Start(_connection, _manager, _device, window, pressed, serial, windowOrigin, grip);
        return true;
    }

    /// <summary>Hands a WPF drag to the compositor, while the button that started it is still down.</summary>
    internal bool TryStartDrag(PortableDragPayload payload, int allowedEffects, Action<int> completed)
    {
        // Older ones do not tell the source how a drag ended.
        if (_windowDrag != null || _dragSource != null || _manager.Version < 3 ||
            _connection.Input.PressedWindow is not { Surface: not null } pressed ||
            !_connection.Input.TryGetPressSerial(out uint serial))
        {
            return false;
        }

        _dragSource = WaylandDragSource.Start(_connection, _manager, _device, pressed, serial, payload, allowedEffects, completed);
        return true;
    }

    internal void ForgetDragSource(WaylandDragSource drag)
    {
        if (ReferenceEquals(_dragSource, drag))
        {
            _dragSource = null;
        }
    }

    internal void ForgetWindowDrag(WaylandWindowDrag drag)
    {
        if (ReferenceEquals(_windowDrag, drag))
        {
            _windowDrag = null;
        }
    }

    private void DragEntered(uint serial, WlSurface surface, double x, double y, WlDataOffer? offer)
    {
        EndDrag();
        if (offer == null || !_offers.TryGetValue(offer.Handle, out var listener))
        {
            return;
        }

        if (_windowDrag != null && listener.Types.Contains(WaylandWindowDrag.DataType))
        {
            // Taken everywhere in this application: what is done with the window is for the program to say.
            var own = new Drag(offer, listener, serial, _connection.FindWindow(surface), WaylandWindowDrag.DataType);
            _drag = own;
            Accept(own, WpfDragDropEffects.Move);
            _windowDrag.Entered(own.Window, x, y);
            return;
        }

        if (_dragSource is { } source && listener.Types.Contains(WaylandDragSource.DataType))
        {
            // To ask for the data would be to wait for this application's own answer; WPF has it anyway.
            var own = new Drag(offer, listener, serial, _connection.FindWindow(surface), WaylandDragSource.DataType)
            {
                X = x,
                Y = y,
                Data = source.Data,
            };
            _drag = own;
            if (own.Window == null)
            {
                Accept(own, WpfDragDropEffects.None);
                return;
            }

            Accept(own, listener.Allowed);
            _connection.Post(() =>
            {
                if (!own.IsOver)
                {
                    Raise(own, WpfDragDropEventKind.DragEnter);
                }
            });
            return;
        }

        string? type = ChooseType(listener.Types, [UriList, .. s_textTypes]);
        var drag = new Drag(offer, listener, serial, _connection.FindWindow(surface), type) { X = x, Y = y };
        _drag = drag;
        if (drag.Window == null || type == null)
        {
            Accept(drag, WpfDragDropEffects.None);
            return;
        }

        // Accepted until WPF has seen the data: it may be dropped before that.
        Accept(drag, WpfDragDropEffects.Copy);
        if (Request(offer, type) is { } descriptor)
        {
            // The other application may take its time, and the windows of this one go on meanwhile.
            Task.Run(() =>
            {
                string text = DecodeText(ReadToEnd(descriptor, s_patience)) ?? string.Empty;
                _connection.PostFromAnyThread(() => DragDataArrived(drag, text));
            });
        }
    }

    private void DragDataArrived(Drag drag, string text)
    {
        if (drag.IsOver)
        {
            return;
        }

        drag.Data = drag.Type == UriList ? ParseUriList(text) : new WpfDragDropData(text: text);
        Raise(drag, WpfDragDropEventKind.DragEnter);
        if (drag.IsDropped)
        {
            FinishDrop(drag);
        }
    }

    private void DragMoved(double x, double y)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        if (drag.Type == WaylandWindowDrag.DataType)
        {
            _windowDrag?.Moved(x, y);
            return;
        }

        (drag.X, drag.Y) = (x, y);
        if (drag.Data != null && !drag.IsMoveQueued)
        {
            drag.IsMoveQueued = true;
            _connection.Post(() =>
            {
                drag.IsMoveQueued = false;
                if (!drag.IsOver && !drag.IsDropped)
                {
                    Raise(drag, WpfDragDropEventKind.DragOver);
                }
            });
        }
    }

    private void Dropped()
    {
        if (_drag is not { } drag)
        {
            return;
        }

        // A leave may still follow, and means nothing any more.
        _drag = null;
        drag.IsDropped = true;
        if (drag.Type == WaylandWindowDrag.DataType)
        {
            _windowDrag?.Release();
            // To finish what was not accepted is a protocol error.
            if (drag.Listener.ChosenAction != WlDataDeviceManager.DndActionEnum.None)
            {
                drag.Offer.Finish();
            }

            Forget(drag);
            _connection.Flush();
            return;
        }

        if (drag.Window == null || drag.Type == null)
        {
            Forget(drag);
        }
        else if (drag.Data != null)
        {
            _connection.Post(() => FinishDrop(drag));
        }
    }

    private void FinishDrop(Drag drag)
    {
        if (drag.IsOver)
        {
            return;
        }

        // To finish what was not accepted is a protocol error.
        bool canFinish = drag.Effect != WpfDragDropEffects.None &&
            (!drag.Offer.IsFinishAvailable || drag.Listener.ChosenAction != WlDataDeviceManager.DndActionEnum.None);
        if (canFinish && Raise(drag, WpfDragDropEventKind.Drop) != WpfDragDropEffects.None && drag.Offer.IsFinishAvailable)
        {
            drag.Offer.Finish();
        }
        else if (!canFinish)
        {
            Raise(drag, WpfDragDropEventKind.DragLeave);
        }

        Forget(drag);
        _connection.Flush();
    }

    private void EndDrag()
    {
        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        if (drag.Type == WaylandWindowDrag.DataType)
        {
            _windowDrag?.Left();
        }
        else if (drag.Data != null)
        {
            _connection.Post(() => Raise(drag, WpfDragDropEventKind.DragLeave));
        }

        Forget(drag);
    }

    private void Forget(Drag drag)
    {
        drag.IsOver = true;
        DestroyOffer(drag.Offer);
    }

    private WpfDragDropEffects Raise(Drag drag, WpfDragDropEventKind kind)
    {
        var args = new WpfDragDropEventArgs(
            kind, drag.Data!, drag.Listener.Allowed, WpfDragDropEffects.None, drag.X, drag.Y);
        drag.Window!.RaiseDragDrop(args);
        if (kind is WpfDragDropEventKind.DragEnter or WpfDragDropEventKind.DragOver && !drag.IsOver && !drag.IsDropped)
        {
            Accept(drag, args.AcceptedEffect);
        }

        return args.AcceptedEffect;
    }

    private void Accept(Drag drag, WpfDragDropEffects effect)
    {
        // Wayland has no link.
        WlDataDeviceManager.DndActionEnum action =
            (effect & WpfDragDropEffects.Copy) != 0 ? WlDataDeviceManager.DndActionEnum.Copy :
            (effect & WpfDragDropEffects.Move) != 0 ? WlDataDeviceManager.DndActionEnum.Move :
            WlDataDeviceManager.DndActionEnum.None;
        effect = action == WlDataDeviceManager.DndActionEnum.None ? WpfDragDropEffects.None : effect;
        if (drag.Effect == effect)
        {
            return;
        }

        drag.Effect = effect;
        drag.Offer.Accept(drag.Serial, effect == WpfDragDropEffects.None ? null! : drag.Type!);
        if (drag.Offer.IsSetActionsAvailable)
        {
            drag.Offer.SetActions(action, action);
        }

        _connection.Flush();
    }

    private void SelectionChanged(WlDataOffer? offer)
    {
        if (_selection != null && _selection.Handle != offer?.Handle)
        {
            DestroyOffer(_selection);
        }

        _selection = offer;
        ClipboardHost.NotifyChanged();
    }

    private void DestroyOffer(WlDataOffer offer)
    {
        if (_offers.Remove(offer.Handle))
        {
            offer.Destroy();
        }
    }

    // ---- Pipes ----

    private int? Request(WlDataOffer offer, string type)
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

    /// <summary>Everything from the pipe, which it closes; null when the other side fell silent.</summary>
    internal static byte[]? ReadToEnd(int descriptor, TimeSpan patience)
    {
        try
        {
            using var result = new MemoryStream();
            Span<byte> part = stackalloc byte[4096];
            while (true)
            {
                var poll = new PollFd { Fd = descriptor, Events = PollIn };
                int ready = WaylandDataDevice.poll(&poll, 1, (int)patience.TotalMilliseconds);
                if (ready < 0 && Marshal.GetLastPInvokeError() == Interrupted)
                {
                    continue;
                }

                if (ready <= 0)
                {
                    Trace.TraceWarning("The application that owns the clipboard or the dragged data does not answer.");
                    return null;
                }

                nint count;
                fixed (byte* buffer = part)
                {
                    count = read(descriptor, buffer, (nuint)part.Length);
                }

                if (count < 0)
                {
                    if (Marshal.GetLastPInvokeError() is Interrupted or Again)
                    {
                        continue;
                    }

                    return null;
                }

                if (count == 0)
                {
                    return result.ToArray();
                }

                result.Write(part[..(int)count]);
            }
        }
        finally
        {
            close(descriptor);
        }
    }

    /// <summary>Writes everything to the pipe and closes it. The reader may be slow, or go away.</summary>
    internal static void WriteAll(int descriptor, byte[] data, TimeSpan patience)
    {
        try
        {
            int sent = 0;
            while (sent < data.Length)
            {
                var poll = new PollFd { Fd = descriptor, Events = PollOut };
                int ready = WaylandDataDevice.poll(&poll, 1, (int)patience.TotalMilliseconds);
                if (ready < 0 && Marshal.GetLastPInvokeError() == Interrupted)
                {
                    continue;
                }

                if (ready <= 0)
                {
                    return;
                }

                nint count;
                fixed (byte* buffer = data)
                {
                    // No more than a pipe takes at once when it is ready, so that a blocking one cannot hold the thread.
                    count = write(descriptor, buffer + sent, (nuint)Math.Min(data.Length - sent, 4096));
                }

                if (count > 0)
                {
                    sent += (int)count;
                }
                else if (Marshal.GetLastPInvokeError() is not (Interrupted or Again))
                {
                    return;
                }
            }
        }
        finally
        {
            close(descriptor);
        }
    }

    private sealed class Drag(
        WlDataOffer offer, OfferListener listener, uint serial, WaylandWindow? window, string? type)
    {
        internal WlDataOffer Offer => offer;
        internal OfferListener Listener => listener;
        internal uint Serial => serial;
        internal WaylandWindow? Window => window;
        internal string? Type => type;
        internal double X { get; set; }
        internal double Y { get; set; }
        internal WpfDragDropData? Data { get; set; }
        internal WpfDragDropEffects? Effect { get; set; }
        internal bool IsMoveQueued { get; set; }
        internal bool IsDropped { get; set; }
        internal bool IsOver { get; set; }
    }

    private sealed class DeviceListener(WaylandDataDevice owner) : WlDataDevice.Listener
    {
        protected override void DataOffer(WlDataDevice eventSender, NewId<WlDataOffer, WlDataOffer.Listener> id)
        {
            var listener = new OfferListener();
            owner._offers[id.GetAndConsume(listener).Handle] = listener;
        }

        protected override void Enter(
            WlDataDevice eventSender, uint serial, WlSurface surface, WlFixed x, WlFixed y, WlDataOffer id) =>
            owner.DragEntered(serial, surface, (double)x, (double)y, id);

        protected override void Leave(WlDataDevice eventSender) => owner.EndDrag();

        protected override void Motion(WlDataDevice eventSender, uint time, WlFixed x, WlFixed y) =>
            owner.DragMoved((double)x, (double)y);

        protected override void Drop(WlDataDevice eventSender) => owner.Dropped();

        protected override void Selection(WlDataDevice eventSender, WlDataOffer id) => owner.SelectionChanged(id);
    }

    private sealed class OfferListener : WlDataOffer.Listener
    {
        internal HashSet<string> Types { get; } = new();
        internal IClipboardContents? Contents { get; set; }
        internal WpfDragDropEffects Allowed { get; private set; } = WpfDragDropEffects.Copy;
        internal WlDataDeviceManager.DndActionEnum ChosenAction { get; private set; }

        protected override void Offer(WlDataOffer eventSender, string mimeType) => Types.Add(mimeType);

        protected override void SourceActions(WlDataOffer eventSender, WlDataDeviceManager.DndActionEnum sourceActions)
        {
            Allowed = WpfDragDropEffects.None;
            if ((sourceActions & WlDataDeviceManager.DndActionEnum.Copy) != 0)
            {
                Allowed |= WpfDragDropEffects.Copy;
            }

            if ((sourceActions & WlDataDeviceManager.DndActionEnum.Move) != 0)
            {
                Allowed |= WpfDragDropEffects.Move;
            }
        }

        protected override void Action(WlDataOffer eventSender, WlDataDeviceManager.DndActionEnum dndAction) =>
            ChosenAction = dndAction;
    }

    private sealed class SourceListener(WaylandDataDevice owner, ClipboardCopy copy) : WlDataSource.Listener
    {
        internal ClipboardCopy Copy => copy;

        protected override void Send(WlDataSource eventSender, string mimeType, WaylandFd fd)
        {
            int descriptor = fd.Consume();
            string type = s_aliases.FirstOrDefault(alias => alias.Type == mimeType).Mime ?? mimeType;
            byte[] data = copy.Read(type) ?? [];
            if (mimeType == GnomeFiles)
            {
                data = Encoding.UTF8.GetBytes("copy\n" + Encoding.UTF8.GetString(data).Replace("\r", string.Empty).TrimEnd('\n'));
            }

            Task.Run(() => WriteAll(descriptor, data, TimeSpan.FromSeconds(30)));
        }

        protected override void Cancelled(WlDataSource eventSender)
        {
            eventSender.Destroy();
            if (ReferenceEquals(owner._source, this))
            {
                owner._source = null;
                WaylandClipboard.s_offered = null;
            }
        }
    }

    private const int CloseOnExec = 0x80000;
    private const short PollIn = 1;
    private const short PollOut = 4;
    private const int Interrupted = 4;
    private const int Again = 11;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Returned;
    }

    [DllImport("libc")]
    private static extern int pipe2(int* ends, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(PollFd* descriptors, nuint count, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, void* buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, void* buffer, nuint count);

    [DllImport("libc")]
    private static extern int close(int fd);
}
