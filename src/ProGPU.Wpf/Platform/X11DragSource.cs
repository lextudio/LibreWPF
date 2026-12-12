using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>A WPF drag that left its window on X11: this process speaks XDND to whoever is under the pointer.</summary>
/// <remarks>
/// <para>
/// GLFW owns the display connection of the windows and answers every selection request there with its clipboard,
/// so the drag has a connection and an unmapped window of its own, on a thread of its own. It needs no pointer
/// grab: the window the button was pressed in keeps the implicit one, and the drag asks the server where the pointer
/// is and whether the button is still down, as often as the pointer moves anyway.
/// </para>
/// <para>
/// See https://freedesktop.org/wiki/Specifications/XDND/ (version 5). GLFW's windows are XDND targets that take
/// files, so the other windows of this application take files, and get the original data from WPF.
/// </para>
/// </remarks>
internal static unsafe class X11DragSource
{
    private const string X11Library = "libX11.so.6";
    private const int Version = 5;
    private const int ClientMessage = 33;
    private const int SelectionRequest = 30;
    private const int PropModeReplace = 0;
    private const long Button1Mask = 1 << 8;
    private static readonly TimeSpan s_finishPatience = TimeSpan.FromSeconds(5);

    private static int s_running;

    /// <returns>False when another drag runs, or the X server cannot be reached from here.</returns>
    internal static bool TryStart(PortableDragPayload payload, int allowedEffects, Action<int> completed)
    {
        if (payload.Files.Count == 0 && string.IsNullOrEmpty(payload.Text))
        {
            return false;
        }

        if (Interlocked.Exchange(ref s_running, 1) != 0)
        {
            return false;
        }

        nint display;
        try
        {
            display = XOpenDisplay(0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            display = 0;
        }

        if (display == 0)
        {
            Volatile.Write(ref s_running, 0);
            return false;
        }

        SynchronizationContext? context = SynchronizationContext.Current;
        Session session;
        try
        {
            session = new Session(display, payload, allowedEffects);
        }
        catch
        {
            XCloseDisplay(display);
            Volatile.Write(ref s_running, 0);
            throw;
        }

        var thread = new Thread(() =>
        {
            int effect = (int)WpfDragDropEffects.None;
            try
            {
                effect = session.Run();
            }
            catch
            {
                // A broken drag ends as a refused one; nothing may unwind on this thread.
            }
            finally
            {
                session.Dispose();
                Volatile.Write(ref s_running, 0);
            }

            if (context != null)
            {
                context.Post(_ => completed(effect), null);
            }
            else
            {
                completed(effect);
            }
        })
        {
            IsBackground = true,
            Name = "XDND drag source",
        };
        try
        {
            thread.Start();
        }
        catch
        {
            session.Dispose();
            Volatile.Write(ref s_running, 0);
            throw;
        }

        return true;
    }

    private sealed class Session : IDisposable
    {
        private readonly nint _display;
        private readonly nuint _root;
        private readonly nuint _window;
        private readonly PortableDragPayload _payload;
        private readonly nuint[] _types;
        private readonly nuint _action;
        private readonly Dictionary<string, nuint> _atoms = new();
        private nuint _target;
        // Where messages go: the target, or the window it names as its proxy.
        private nuint _proxy;
        private int _targetVersion;
        private bool _isWaitingForStatus;
        private bool _isAccepted;
        private nuint _acceptedAction;

        internal Session(nint display, PortableDragPayload payload, int allowedEffects)
        {
            _display = display;
            _payload = payload;
            _root = XDefaultRootWindow(display);
            _window = XCreateSimpleWindow(display, _root, -10, -10, 1, 1, 0, 0, 0);
            var types = new List<nuint>();
            if (payload.Files.Count > 0)
            {
                types.Add(Atom("text/uri-list"));
            }

            if (!string.IsNullOrEmpty(payload.Text))
            {
                types.Add(Atom("UTF8_STRING"));
                types.Add(Atom("text/plain;charset=utf-8"));
                types.Add(Atom("text/plain"));
            }

            _types = types.ToArray();
            nuint list = Atom("XdndTypeList");
            fixed (nuint* data = _types)
            {
                XChangeProperty(display, _window, list, Atom("ATOM"), 32, PropModeReplace, (byte*)data, _types.Length);
            }

            _action = (allowedEffects & (int)WpfDragDropEffects.Move) != 0 && (allowedEffects & (int)WpfDragDropEffects.Copy) == 0
                ? Atom("XdndActionMove")
                : Atom("XdndActionCopy");
            XSetSelectionOwner(display, Atom("XdndSelection"), _window, 0);
            XFlush(display);
        }

        public void Dispose()
        {
            XDestroyWindow(_display, _window);
            XCloseDisplay(_display);
        }

        internal int Run()
        {
            while (true)
            {
                Serve();
                if (XQueryPointer(_display, _root, out _, out _, out int x, out int y, out _, out _, out uint state) == 0)
                {
                    Leave();
                    return (int)WpfDragDropEffects.None;
                }

                if ((state & Button1Mask) == 0)
                {
                    return Drop();
                }

                Move(FindTarget(x, y, out int version), version, x, y);
                Thread.Sleep(15);
            }
        }

        private void Move(nuint target, int version, int x, int y)
        {
            if (target != _target)
            {
                Leave();
                _target = target;
                _proxy = target == 0 ? 0 : Proxy(target);
                _targetVersion = version;
                if (target != 0)
                {
                    Send("XdndEnter",
                        (long)_window,
                        ((long)_targetVersion << 24) | (_types.Length > 3 ? 1L : 0L),
                        _types.Length > 0 ? (long)_types[0] : 0,
                        _types.Length > 1 ? (long)_types[1] : 0,
                        _types.Length > 2 ? (long)_types[2] : 0);
                }
            }

            if (_target != 0 && !_isWaitingForStatus)
            {
                _isWaitingForStatus = true;
                Send("XdndPosition", (long)_window, 0, ((long)x << 16) | (uint)(y & 0xFFFF), 0, (long)_action);
            }
        }

        private void Leave()
        {
            if (_target != 0)
            {
                Send("XdndLeave", (long)_window, 0, 0, 0, 0);
            }

            _target = 0;
            _proxy = 0;
            _isWaitingForStatus = false;
            _isAccepted = false;
        }

        private int Drop()
        {
            // The last status may still be on its way, and says whether the target takes it.
            DateTime until = DateTime.UtcNow + TimeSpan.FromMilliseconds(300);
            while (_target != 0 && _isWaitingForStatus && DateTime.UtcNow < until)
            {
                Serve();
                Thread.Sleep(5);
            }

            if (_target == 0 || !_isAccepted)
            {
                Leave();
                return (int)WpfDragDropEffects.None;
            }

            Send("XdndDrop", (long)_window, 0, 0, 0, 0);
            until = DateTime.UtcNow + s_finishPatience;
            while (DateTime.UtcNow < until)
            {
                if (Serve() is { } finished)
                {
                    return finished;
                }

                Thread.Sleep(5);
            }

            return (int)WpfDragDropEffects.None;
        }

        /// <summary>Answers what came: a status, a request for the data, or the end of a drop (its effect).</summary>
        private int? Serve()
        {
            int? finished = null;
            XEvent e;
            while (XPending(_display) > 0)
            {
                XNextEvent(_display, &e);
                if (e.Type == SelectionRequest)
                {
                    Answer(ref e.SelectionRequest);
                }
                else if (e.Type == ClientMessage && e.Client.Window == _window)
                {
                    if (e.Client.MessageType == Atom("XdndStatus") && (nuint)e.Client.L0 == _target)
                    {
                        _isWaitingForStatus = false;
                        _isAccepted = (e.Client.L1 & 1) != 0;
                        _acceptedAction = (nuint)e.Client.L4;
                    }
                    else if (e.Client.MessageType == Atom("XdndFinished"))
                    {
                        // Before version 5 a finished drop says nothing more: it was taken as accepted. GLFW puts the
                        // length of what it read where the specification has a flag, so any of it says taken.
                        bool taken = _targetVersion < 5 || e.Client.L1 != 0;
                        nuint action = _targetVersion < 5 ? _acceptedAction : (nuint)e.Client.L2;
                        finished = !taken ? (int)WpfDragDropEffects.None
                            : action == Atom("XdndActionMove") ? (int)WpfDragDropEffects.Move
                            : action == Atom("XdndActionLink") ? (int)WpfDragDropEffects.Link
                            : (int)WpfDragDropEffects.Copy;
                    }
                }
            }

            return finished;
        }

        private void Answer(ref XSelectionRequestEvent request)
        {
            byte[]? data = null;
            string type = AtomName(request.Target);
            if (type == "text/uri-list")
            {
                data = Encoding.UTF8.GetBytes(string.Concat(_payload.Files.Select(file => new Uri(file).AbsoluteUri + "\r\n")));
            }
            else if (type is "UTF8_STRING" or "text/plain;charset=utf-8" or "text/plain")
            {
                data = Encoding.UTF8.GetBytes(_payload.Text ?? string.Empty);
            }
            else if (type == "TARGETS")
            {
                nuint[] targets = [Atom("TARGETS"), .. _types];
                fixed (nuint* list = targets)
                {
                    XChangeProperty(_display, request.Requestor, request.Property, Atom("ATOM"), 32, PropModeReplace, (byte*)list, targets.Length);
                }
            }

            if (data != null)
            {
                fixed (byte* bytes = data)
                {
                    XChangeProperty(_display, request.Requestor, request.Property, request.Target, 8, PropModeReplace, bytes, data.Length);
                }
            }

            XEvent reply = default;
            reply.SelectionNotify.Type = 31;
            reply.SelectionNotify.Display = _display;
            reply.SelectionNotify.Requestor = request.Requestor;
            reply.SelectionNotify.Selection = request.Selection;
            reply.SelectionNotify.Target = request.Target;
            reply.SelectionNotify.Property = data != null || type == "TARGETS" ? request.Property : 0;
            reply.SelectionNotify.Time = request.Time;
            XSendEvent(_display, request.Requestor, 0, 0, &reply);
            XFlush(_display);
        }

        /// <summary>The innermost window under the pointer that takes XDND, and the version it speaks.</summary>
        private nuint FindTarget(int x, int y, out int version)
        {
            nuint window = _root;
            version = 0;
            for (int depth = 0; depth < 16; depth++)
            {
                if (IsAware(window, out int aware))
                {
                    version = Math.Min(Version, aware);
                    return window;
                }

                if (XTranslateCoordinates(_display, _root, window, x, y, out _, out _, out nuint child) == 0 || child == 0)
                {
                    return 0;
                }

                window = child;
            }

            return 0;
        }

        private bool IsAware(nuint window, out int version)
        {
            version = 0;
            if (window == _root || window == _window)
            {
                return false;
            }

            if (XGetWindowProperty(_display, window, Atom("XdndAware"), 0, 1, 0, Atom("ATOM"),
                    out _, out int format, out nuint count, out _, out byte* data) != 0 || data == null)
            {
                return false;
            }

            try
            {
                if (format != 32 || count == 0)
                {
                    return false;
                }

                version = (int)*(nuint*)data;
                return version >= 3;
            }
            finally
            {
                XFree(data);
            }
        }

        private nuint Proxy(nuint window)
        {
            if (XGetWindowProperty(_display, window, Atom("XdndProxy"), 0, 1, 0, Atom("WINDOW"),
                    out _, out int format, out nuint count, out _, out byte* data) != 0 || data == null)
            {
                return window;
            }

            try
            {
                return format == 32 && count == 1 && *(nuint*)data is var proxy and not 0 ? proxy : window;
            }
            finally
            {
                XFree(data);
            }
        }

        /// <summary>Sends to the proxy of the target, if it has one, a message about the target.</summary>
        private void Send(string type, long l0, long l1, long l2, long l3, long l4)
        {
            XEvent e = default;
            e.Client.Type = ClientMessage;
            e.Client.Display = _display;
            e.Client.Window = _target;
            e.Client.MessageType = Atom(type);
            e.Client.Format = 32;
            e.Client.L0 = l0;
            e.Client.L1 = l1;
            e.Client.L2 = l2;
            e.Client.L3 = l3;
            e.Client.L4 = l4;
            XSendEvent(_display, _proxy, 0, 0, &e);
            XFlush(_display);
        }

        private nuint Atom(string name)
        {
            if (!_atoms.TryGetValue(name, out nuint atom))
            {
                atom = XInternAtom(_display, name, 0);
                _atoms[name] = atom;
            }

            return atom;
        }

        private string AtomName(nuint atom)
        {
            nint name = XGetAtomName(_display, atom);
            if (name == 0)
            {
                return string.Empty;
            }

            try
            {
                return Marshal.PtrToStringUTF8(name) ?? string.Empty;
            }
            finally
            {
                XFree((byte*)name);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XClientMessageEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nuint Window;
        public nuint MessageType;
        public int Format;
        public long L0;
        public long L1;
        public long L2;
        public long L3;
        public long L4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XSelectionRequestEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nuint Owner;
        public nuint Requestor;
        public nuint Selection;
        public nuint Target;
        public nuint Property;
        public nuint Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XSelectionEvent
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display;
        public nuint Requestor;
        public nuint Selection;
        public nuint Target;
        public nuint Property;
        public nuint Time;
    }

    // XEvent is a union of 24 longs.
    [StructLayout(LayoutKind.Explicit, Size = 24 * 8)]
    private struct XEvent
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(0)] public XClientMessageEvent Client;
        [FieldOffset(0)] public XSelectionRequestEvent SelectionRequest;
        [FieldOffset(0)] public XSelectionEvent SelectionNotify;
    }

    [DllImport(X11Library)] private static extern nint XOpenDisplay(nint name);
    [DllImport(X11Library)] private static extern int XCloseDisplay(nint display);
    [DllImport(X11Library)] private static extern nuint XDefaultRootWindow(nint display);
    [DllImport(X11Library)] private static extern nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);
    [DllImport(X11Library)] private static extern int XDestroyWindow(nint display, nuint window);
    [DllImport(X11Library)] private static extern nuint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);
    [DllImport(X11Library)] private static extern nint XGetAtomName(nint display, nuint atom);
    [DllImport(X11Library)] private static extern int XSetSelectionOwner(nint display, nuint selection, nuint owner, nuint time);
    [DllImport(X11Library)] private static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, byte* data, int count);
    [DllImport(X11Library)] private static extern int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint requestedType, out nuint actualType, out int actualFormat, out nuint count, out nuint bytesAfter, out byte* data);
    [DllImport(X11Library)] private static extern int XFree(byte* data);
    [DllImport(X11Library)] private static extern int XSendEvent(nint display, nuint window, int propagate, nint eventMask, XEvent* e);
    [DllImport(X11Library)] private static extern int XFlush(nint display);
    [DllImport(X11Library)] private static extern int XPending(nint display);
    [DllImport(X11Library)] private static extern int XNextEvent(nint display, XEvent* e);
    [DllImport(X11Library)] private static extern int XQueryPointer(nint display, nuint window, out nuint root, out nuint child, out int rootX, out int rootY, out int x, out int y, out uint mask);
    [DllImport(X11Library)] private static extern int XTranslateCoordinates(nint display, nuint source, nuint destination, int x, int y, out int destinationX, out int destinationY, out nuint child);
}
