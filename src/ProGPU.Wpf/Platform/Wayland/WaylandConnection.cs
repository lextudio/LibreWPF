using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NWayland;
using NWayland.Interop;
using NWayland.Protocols.CursorShapeV1;
using NWayland.Protocols.FractionalScaleV1;
using NWayland.Protocols.TextInputUnstableV3;
using NWayland.Protocols.Viewporter;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.WpPrimarySelectionUnstableV1;
using NWayland.Protocols.XdgActivationV1;
using NWayland.Protocols.XdgDecorationUnstableV1;
using NWayland.Protocols.XdgForeignUnstableV2;
using NWayland.Protocols.XdgOutputUnstableV1;
using NWayland.Protocols.XdgShell;
using NWayland.Protocols.XdgToplevelDragV1;
using NWayland.Protocols.XdgToplevelIconV1;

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
    private static bool? s_isUsable;

    private readonly Dictionary<string, (uint Name, uint Version)> _globals = new();
    private readonly Queue<Action> _events = new();
    private readonly ConcurrentQueue<Action> _foreignEvents = new();
    private readonly Dictionary<nint, WaylandWindow> _windows = new();
    private readonly Dictionary<nint, WaylandWindowFrame> _frames = new();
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
        Subcompositor = Bind<WlSubcompositor>(WlSubcompositor.ProxyType, 1, 1, null);
        Shm = Bind<WlShm>(WlShm.ProxyType, 1, 1, null);
        Decorations = Bind<ZxdgDecorationManagerV1>(ZxdgDecorationManagerV1.ProxyType, 1, 1, null);
        FractionalScale = Bind<WpFractionalScaleManagerV1>(WpFractionalScaleManagerV1.ProxyType, 1, 1, null);
        Viewporter = Bind<WpViewporter>(WpViewporter.ProxyType, 1, 1, null);
        CursorShapes = Bind<WpCursorShapeManagerV1>(WpCursorShapeManagerV1.ProxyType, 1, 1, null);
        ToplevelDrags = Bind<XdgToplevelDragManagerV1>(XdgToplevelDragManagerV1.ProxyType, 1, 1, null);
        Activation = Bind<XdgActivationV1>(XdgActivationV1.ProxyType, 1, 1, null);
        ToplevelIcons = Bind<XdgToplevelIconManagerV1>(XdgToplevelIconManagerV1.ProxyType, 1, 1, null);
        Exporter = Bind<ZxdgExporterV2>(ZxdgExporterV2.ProxyType, 1, 1, null);
        Input = new WaylandSeatInput(this);
        _outputManager = Bind<ZxdgOutputManagerV1>(ZxdgOutputManagerV1.ProxyType, 2, 3, null);
        // The compositor sends outputs' scales and the seat's capabilities after they are bound.
        BindOutputs();
        Seat = Bind<WlSeat>(WlSeat.ProxyType, 5, 8, Input.CreateSeatListener());
        if (Seat != null)
        {
            Data = Bind<WlDataDeviceManager>(WlDataDeviceManager.ProxyType, 1, 3, null) is { } data
                ? new WaylandDataDevice(this, data, Seat) : null;
            PrimarySelection = Bind<ZwpPrimarySelectionDeviceManagerV1>(
                ZwpPrimarySelectionDeviceManagerV1.ProxyType, 1, 1, null) is { } primary
                ? new WaylandPrimarySelection(this, primary, Seat) : null;
        }

        display.Roundtrip();
        display.Roundtrip();
    }

    internal WlDisplay Display { get; }
    internal WlCompositor? Compositor { get; }
    internal XdgWmBase? WmBase { get; }
    internal WlSubcompositor? Subcompositor { get; }
    internal WlShm? Shm { get; }
    internal ZxdgDecorationManagerV1? Decorations { get; }
    internal WpFractionalScaleManagerV1? FractionalScale { get; }
    internal WpViewporter? Viewporter { get; }
    internal WpCursorShapeManagerV1? CursorShapes { get; }
    internal XdgActivationV1? Activation { get; }
    internal ZxdgExporterV2? Exporter { get; }
    internal XdgToplevelDragManagerV1? ToplevelDrags { get; }
    internal XdgToplevelIconManagerV1? ToplevelIcons { get; }
    internal WlSeat? Seat { get; }
    internal WaylandSeatInput Input { get; }
    internal WaylandDataDevice? Data { get; }

    /// <summary>The primary selection, where the compositor offers it.</summary>
    internal WaylandPrimarySelection? PrimarySelection { get; }

    private readonly Dictionary<uint, (WlOutput Output, OutputListener State)> _outputs = new();
    private readonly ZxdgOutputManagerV1? _outputManager;

    /// <summary>The connection the calling thread has already, if any.</summary>
    internal static WaylandConnection? Current => t_current;

    /// <summary>Whether this session has a compositor this backend can work with. It does not change.</summary>
    internal static bool IsUsable => t_current != null || (s_isUsable ??= TryGetForCurrentThread() != null);

    /// <summary>
    /// The connection of the calling thread, or null when this session has no compositor this backend can work
    /// with.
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
            Trace.TraceWarning($"The Wayland compositor has no {missing}; LibreWPF uses GLFW for its windows, with XWayland if there is one.");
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
        Decorations == null && !CanDrawFrames ? "wl_subcompositor or wl_shm" :
        null;

    /// <summary>Whether a window may get the title bar this backend draws.</summary>
    internal bool CanDrawFrames => Subcompositor != null && Shm != null;

    internal void RegisterFrame(WlSurface surface, WaylandWindowFrame frame) => _frames[surface.Handle] = frame;

    internal void UnregisterFrame(WlSurface surface) => _frames.Remove(surface.Handle);

    internal WaylandWindowFrame? FindFrame(WlSurface? surface) =>
        surface != null && _frames.TryGetValue(surface.Handle, out var frame) ? frame : null;

    internal void Register(WaylandWindow window) => _windows[window.SurfaceHandle] = window;

    internal void Unregister(WaylandWindow window) => _windows.Remove(window.SurfaceHandle);

    internal IReadOnlyCollection<WaylandWindow> Windows => _windows.Values;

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

    /// <summary>The refresh period of the fastest of the given outputs, or null when none of them tells its rate.</summary>
    internal TimeSpan? GetRefreshPeriod(IReadOnlyCollection<nint> outputs)
    {
        int fastest = 0;
        foreach (var (output, state) in _outputs.Values)
        {
            if (state.Millihertz > fastest && outputs.Contains(output.Handle))
            {
                fastest = state.Millihertz;
            }
        }

        return fastest > 0 ? TimeSpan.FromSeconds(1000d / fastest) : null;
    }

    /// <summary>The screens in the order the compositor names them; Wayland calls none of them the primary one.</summary>
    internal IReadOnlyList<WpfMonitorInfo> GetMonitors() =>
        _outputs.OrderBy(output => output.Key)
            .Select((output, index) => output.Value.State.CreateInfo(index))
            .ToArray();

    internal static WpfMonitorInfo CreateMonitorInfo(
        string name,
        bool isPrimary,
        (int X, int Y) position,
        (int Width, int Height) pixels,
        int factor,
        (int X, int Y, int Width, int Height) logical)
    {
        if (logical.Width <= 0 || logical.Height <= 0)
        {
            logical = (position.X, position.Y, pixels.Width / factor, pixels.Height / factor);
        }
        else if (factor > 1 && (logical.Width, logical.Height) == pixels)
        {
            // GNOME without fractional scaling lays its screens out in pixels and calls that logical, while a
            // window that fills the screen is still the factor smaller.
            logical = (logical.X / factor, logical.Y / factor, logical.Width / factor, logical.Height / factor);
        }

        return new WpfMonitorInfo(
            name, logical.X, logical.Y, logical.Width, logical.Height,
            pixels.Width > 0 && logical.Width > 0 ? Math.Round(pixels.Width / (double)logical.Width, 4) : factor,
            isPrimary)
        {
            UsesLogicalCoordinates = true,
        };
    }

    internal bool TryGetPrimaryOutput(out nint output, out double scale)
    {
        (output, scale) = (0, 1);
        if (_outputs.Count == 0)
        {
            return false;
        }

        var (first, state) = _outputs[_outputs.Keys.Min()];
        (output, scale) = (first.Handle, state.CreateInfo(0).DpiScale);
        return true;
    }

    internal void Post(Action action) => _events.Enqueue(action);

    internal void PostFromAnyThread(Action action)
    {
        _foreignEvents.Enqueue(action);
        Wake();
    }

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
        while (_foreignEvents.TryDequeue(out Action? action))
        {
            _events.Enqueue(action);
        }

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

    /// <summary>
    /// Waits until the compositor sends something, <see cref="Wake"/> is called or the time is over, and leaves it to
    /// <see cref="Pump"/> to read what came. Returns false when the time is over.
    /// </summary>
    internal bool WaitForEvents(TimeSpan timeout)
    {
        int milliseconds = (int)Math.Ceiling(timeout.TotalMilliseconds);
        if (Input.MillisecondsToKeyRepeat is >= 0 and int repeat)
        {
            milliseconds = Math.Min(milliseconds, repeat);
        }

        if (_events.Count > 0 || !_foreignEvents.IsEmpty || Display.PrepareRead() != 0)
        {
            return true;
        }

        Display.Flush();
        PollFd* descriptors = stackalloc PollFd[2];
        descriptors[0] = new PollFd { Fd = _displayFd, Events = PollIn };
        descriptors[1] = new PollFd { Fd = _wakeFd, Events = PollIn };
        bool ready = poll(descriptors, 2, milliseconds) > 0;
        Display.CancelRead();
        return ready;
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
            WlOutput output = _registry.Bind<WlOutput>(name, Math.Min(version, 4), state);
            _outputs[name] = (output, state);
            _outputManager?.GetXdgOutput(output, new OutputPlaceListener(state));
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

        /// <summary>The refresh rate, or 0 when the output has none, as a virtual one may.</summary>
        internal int Millihertz { get; private set; }
        internal (int X, int Y, int Width, int Height) Logical { get; set; }

        private (int X, int Y) _position;
        private (int Width, int Height) _pixels;
        private bool _isTurned;
        private string _name = string.Empty;

        /// <summary>Places and sizes are the logical ones that windows are measured in.</summary>
        internal WpfMonitorInfo CreateInfo(int index)
        {
            (int width, int height) = _isTurned ? (_pixels.Height, _pixels.Width) : _pixels;
            return CreateMonitorInfo(
                _name.Length > 0 ? _name : $"Wayland-{index + 1}", index == 0, _position, (width, height), Factor, Logical);
        }

        protected override void Geometry(
            WlOutput eventSender, int x, int y, int physicalWidth, int physicalHeight, WlOutput.SubpixelEnum subpixel,
            string make, string model, WlOutput.TransformEnum transform)
        {
            _position = (x, y);
            // Every second one of the eight is a quarter turn.
            _isTurned = ((int)transform & 1) != 0;
        }

        protected override void Mode(WlOutput eventSender, WlOutput.ModeEnum flags, int width, int height, int refresh)
        {
            if ((flags & WlOutput.ModeEnum.Current) != 0)
            {
                _pixels = (width, height);
                Millihertz = Math.Max(0, refresh);
            }
        }

        protected override void Name(WlOutput eventSender, string name) => _name = name;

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

    private sealed class OutputPlaceListener(OutputListener output) : ZxdgOutputV1.Listener
    {
        protected override void LogicalPosition(ZxdgOutputV1 eventSender, int x, int y) =>
            output.Logical = output.Logical with { X = x, Y = y };

        protected override void LogicalSize(ZxdgOutputV1 eventSender, int width, int height) =>
            output.Logical = output.Logical with { Width = width, Height = height };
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
