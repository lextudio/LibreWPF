using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using NWayland;
using NWayland.Interop;
using NWayland.Protocols.CursorShapeV1;
using NWayland.Protocols.FractionalScaleV1;
using NWayland.Protocols.Viewporter;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgActivationV1;
using NWayland.Protocols.XdgDecorationUnstableV1;
using NWayland.Protocols.XdgShell;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>
/// One connection to the Wayland compositor for the UI thread that created it. Every window of that thread, and
/// the pointer and keyboard, belong to it.
/// </summary>
/// <remarks>
/// Protocol events are answered where the protocol needs an immediate answer (configure, ping) and are otherwise
/// queued. <see cref="Pump"/> hands the queue over after libwayland has returned, one event at a time: a handler
/// may open a modal dialog, which pumps the same connection again.
/// </remarks>
internal sealed unsafe class WaylandConnection
{
    [ThreadStatic]
    private static WaylandConnection? t_current;

    private readonly Dictionary<string, (uint Name, uint Version)> _globals = new();
    private readonly Queue<Action> _events = new();
    private readonly Dictionary<nint, WaylandWindow> _windows = new();
    private readonly WlRegistry _registry;
    private readonly int _displayFd;
    private readonly int _wakeFd;

    private WaylandConnection(WlDisplay display)
    {
        Display = display;
        _displayFd = display.GetFd();
        _wakeFd = eventfd(0, EfdCloexec | EfdNonblock);
        if (_wakeFd < 0)
        {
            throw new PlatformNotSupportedException("The Wayland event loop could not create its wake-up descriptor.");
        }

        _registry = display.GetRegistry(new RegistryListener(this));
        display.Roundtrip();

        Compositor = Bind<WlCompositor>(WlCompositor.ProxyType, 4, 6, null);
        WmBase = Bind<XdgWmBase>(XdgWmBase.ProxyType, 1, 5, new WmBaseListener());
        Decorations = Bind<ZxdgDecorationManagerV1>(ZxdgDecorationManagerV1.ProxyType, 1, 1, null);
        FractionalScale = Bind<WpFractionalScaleManagerV1>(WpFractionalScaleManagerV1.ProxyType, 1, 1, null);
        Viewporter = Bind<WpViewporter>(WpViewporter.ProxyType, 1, 1, null);
        CursorShapes = Bind<WpCursorShapeManagerV1>(WpCursorShapeManagerV1.ProxyType, 1, 1, null);
        Activation = Bind<XdgActivationV1>(XdgActivationV1.ProxyType, 1, 1, null);
        Input = new WaylandSeatInput(this);
        // The compositor sends outputs' scales and the seat's capabilities after they are bound.
        BindOutputs();
        Seat = Bind<WlSeat>(WlSeat.ProxyType, 5, 8, Input.CreateSeatListener());
        display.Roundtrip();
        display.Roundtrip();
    }

    internal WlDisplay Display { get; }
    internal WlCompositor? Compositor { get; }
    internal XdgWmBase? WmBase { get; }
    internal ZxdgDecorationManagerV1? Decorations { get; }
    internal WpFractionalScaleManagerV1? FractionalScale { get; }
    internal WpViewporter? Viewporter { get; }
    internal WpCursorShapeManagerV1? CursorShapes { get; }
    internal XdgActivationV1? Activation { get; }
    internal WlSeat? Seat { get; }
    internal WaylandSeatInput Input { get; }

    private readonly Dictionary<uint, (WlOutput Output, OutputListener State)> _outputs = new();

    /// <summary>
    /// The connection of the calling thread, or null when this session has no compositor this backend can work
    /// with. It needs window title bars and pointer shapes from the compositor and does not draw its own.
    /// </summary>
    internal static WaylandConnection? TryGetForCurrentThread()
    {
        if (t_current != null)
        {
            return t_current;
        }

        WaylandConnection connection;
        try
        {
            connection = new WaylandConnection(WlDisplay.Connect(null!));
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException
            or NWaylandException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }

        if (connection.MissingRequirement is { } missing)
        {
            Trace.TraceWarning($"The Wayland compositor has no {missing}; LibreWPF uses GLFW for its windows.");
            connection.Display.Dispose();
            close(connection._wakeFd);
            return null;
        }

        return t_current = connection;
    }

    private string? MissingRequirement =>
        Compositor == null ? "wl_compositor" :
        WmBase == null ? "xdg_wm_base" :
        Seat == null ? "wl_seat" :
        Decorations == null ? "zxdg_decoration_manager_v1" :
        CursorShapes == null ? "wp_cursor_shape_manager_v1" :
        null;

    internal void Register(WaylandWindow window) => _windows[window.SurfaceHandle] = window;

    internal void Unregister(WaylandWindow window) => _windows.Remove(window.SurfaceHandle);

    internal WaylandWindow? FindWindow(WlSurface? surface) =>
        surface != null && _windows.TryGetValue(surface.Handle, out var window) ? window : null;

    /// <summary>The largest scale of the given outputs, for a compositor without a preferred scale per surface.</summary>
    internal int GetOutputScale(IReadOnlyCollection<nint> outputs)
    {
        int scale = 0;
        int largest = 1;
        foreach (var (output, state) in _outputs.Values)
        {
            largest = Math.Max(largest, state.Factor);
            if (outputs.Contains(output.Handle))
            {
                scale = Math.Max(scale, state.Factor);
            }
        }

        return scale > 0 ? scale : largest;
    }

    internal void Post(Action action) => _events.Enqueue(action);

    /// <summary>Ends a waiting <see cref="Pump"/>. Any thread may call this.</summary>
    internal void Wake()
    {
        ulong one = 1;
        _ = write(_wakeFd, &one, sizeof(ulong));
    }

    /// <summary>Reads what the compositor sent, optionally waiting for something to happen, and delivers it.</summary>
    internal void Pump(bool wait)
    {
        Input.QueueKeyRepeat();
        int timeout = !wait || _events.Count > 0 ? 0 : Input.MillisecondsToKeyRepeat;
        Read(timeout);
        Input.QueueKeyRepeat();

        // Only what is queued now: a handler that queues more must not keep the caller here.
        for (int count = _events.Count; count > 0 && _events.Count > 0; count--)
        {
            _events.Dequeue()();
        }
    }

    /// <summary>Answers protocol events until the condition holds, without delivering queued events.</summary>
    internal bool WaitFor(Func<bool> condition, TimeSpan limit)
    {
        long start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            double left = (limit - Stopwatch.GetElapsedTime(start)).TotalMilliseconds;
            if (left <= 0)
            {
                return false;
            }

            Read((int)Math.Ceiling(left));
        }

        return true;
    }

    internal void Flush() => Display.Flush();

    private void Read(int timeout)
    {
        while (Display.PrepareRead() != 0)
        {
            if (Display.DispatchPending() > 0)
            {
                // Something arrived already, so the caller has no reason to wait.
                timeout = 0;
            }

            ThrowIfBroken();
        }

        Display.Flush();
        PollFd* descriptors = stackalloc PollFd[2];
        descriptors[0] = new PollFd { Fd = _displayFd, Events = PollIn };
        descriptors[1] = new PollFd { Fd = _wakeFd, Events = PollIn };
        // An interrupted poll (the runtime uses signals) reports nothing ready; callers loop anyway.
        bool ready = poll(descriptors, 2, timeout) > 0;
        if (ready && descriptors[0].Returned != 0)
        {
            Display.ReadEvents();
        }
        else
        {
            Display.CancelRead();
        }

        if (ready && descriptors[1].Returned != 0)
        {
            ulong count;
            _ = read(_wakeFd, &count, sizeof(ulong));
        }

        Display.DispatchPending();
        ThrowIfBroken();
    }

    private void ThrowIfBroken()
    {
        int error = Display.GetError();
        if (error == 0)
        {
            return;
        }

        throw new InvalidOperationException(Display.GetProtocolError() is { } protocolError
            ? $"The Wayland compositor rejected a request: {protocolError}"
            : $"The connection to the Wayland compositor was lost (error {error}).");
    }

    private T? Bind<T>(WlProxyTypeDescriptor type, uint minimum, uint maximum, IWlEventsListener? listener)
        where T : WlProxy, IWlProxyTypeDescriptorProvider =>
        _globals.TryGetValue(type.Interface.Name, out var global) && global.Version >= minimum
            ? _registry.Bind<T>(global.Name, Math.Min(global.Version, maximum), listener!)
            : null;

    private void BindOutputs()
    {
        foreach (var (name, version) in _pendingOutputs)
        {
            var state = new OutputListener(this);
            _outputs[name] = (_registry.Bind<WlOutput>(name, Math.Min(version, 4), state), state);
        }

        _pendingOutputs.Clear();
        _bindOutputsAtOnce = true;
    }

    private readonly List<(uint Name, uint Version)> _pendingOutputs = new();
    private bool _bindOutputsAtOnce;

    private void OnOutputScaleChanged()
    {
        foreach (var window in _windows.Values)
        {
            window.OnOutputsChanged();
        }
    }

    private sealed class RegistryListener(WaylandConnection owner) : WlRegistry.Listener
    {
        protected override void Global(WlRegistry eventSender, uint name, string @interface, uint version)
        {
            if (@interface == WlOutput.ProxyType.Interface.Name)
            {
                owner._pendingOutputs.Add((name, version));
                if (owner._bindOutputsAtOnce)
                {
                    owner.BindOutputs();
                }

                return;
            }

            // The first one of a kind: a second seat is a second pointer and keyboard, which WPF does not have.
            owner._globals.TryAdd(@interface, (name, version));
        }

        protected override void GlobalRemove(WlRegistry eventSender, uint name)
        {
            if (owner._outputs.Remove(name, out var output))
            {
                output.Output.Dispose();
                owner.OnOutputScaleChanged();
            }
        }
    }

    private sealed class OutputListener(WaylandConnection owner) : WlOutput.Listener
    {
        private int _pending = 1;

        internal int Factor { get; private set; } = 1;

        protected override void Scale(WlOutput eventSender, int factor) => _pending = Math.Max(1, factor);

        protected override void Done(WlOutput eventSender)
        {
            if (Factor != _pending)
            {
                Factor = _pending;
                owner.OnOutputScaleChanged();
            }
        }
    }

    private sealed class WmBaseListener : XdgWmBase.Listener
    {
        protected override void Ping(XdgWmBase eventSender, uint serial) => eventSender.Pong(serial);
    }

    private const int EfdCloexec = 0x80000;
    private const int EfdNonblock = 0x800;
    private const short PollIn = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Returned;
    }

    [DllImport("libc")]
    private static extern int eventfd(uint initialValue, int flags);

    [DllImport("libc")]
    private static extern int poll(PollFd* descriptors, nuint count, int timeout);

    [DllImport("libc")]
    private static extern nint read(int fd, void* buffer, nuint count);

    [DllImport("libc")]
    private static extern nint write(int fd, void* buffer, nuint count);

    [DllImport("libc")]
    private static extern int close(int fd);
}
