using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using NWayland.Protocols.FractionalScaleV1;
using NWayland.Protocols.Viewporter;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgActivationV1;
using NWayland.Protocols.XdgDecorationUnstableV1;
using NWayland.Protocols.XdgShell;
using NWayland.Protocols.XdgToplevelIconV1;
using LeXtudio.UI.Hosting;
using ProGPU.Wpf.Interop;
using Silk.NET.Core;
using Silk.NET.Core.Contexts;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>
/// A window on a Wayland compositor without GLFW in between: an <c>xdg_toplevel</c>, or an <c>xdg_popup</c> when
/// it was created with an owner.
/// </summary>
/// <remarks>
/// <para>GLFW does not hand out its <c>xdg_surface</c> and <c>xdg_toplevel</c>. Without them a popup cannot leave
/// its owner's window, a window cannot be dragged by its content, and a dialog cannot name its parent.</para>
/// <para>A toplevel does not know where it is on the screen. It reports the position it was given, which the
/// compositor never sees; it is the origin that popup positions and screen coordinates of this window count from.
/// </para>
/// </remarks>
internal sealed class WaylandWindow : IWindow
{
    private const int MinimumFramedWidth = 160;
    private static readonly TimeSpan ConfigureLimit = TimeSpan.FromSeconds(5);
    // GNOME answers most popups within a few milliseconds and some not at all, so a popup without an answer is asked for
    // again. The waits grow for a compositor that is only slow.
    private static readonly int[] s_popupConfigureLimits = [50, 100, 250, 600];

    /// <summary>How long hiding a window waits for its last frame. The compositor does not report one that nobody can see.</summary>
    private static readonly TimeSpan s_lastFrameLimit = TimeSpan.FromMilliseconds(100);

    private readonly WaylandConnection _connection;
    private readonly bool _isPopup;
    private WaylandWindow? _popupParent;
    private readonly List<WaylandWindow> _popups = new();
    private readonly HashSet<nint> _outputs = new();
    private readonly NativeView _native;
    private readonly long _start = Stopwatch.GetTimestamp();

    private WlSurface? _surface;
    private WpViewport? _viewport;
    private WpFractionalScaleV1? _fractionalScale;
    private XdgSurface? _xdgSurface;
    private XdgToplevel? _toplevel;
    private XdgPopup? _popup;
    private ZxdgToplevelDecorationV1? _decoration;
    private WaylandWindowFrame? _frame;
    private bool _compositorDraws;
    private bool _canResizeBorderless;
    private bool _canMinimize = true;
    private bool _canMaximize = true;
    private bool _compositorMinimizes = true;
    private bool _compositorMaximizes = true;
    private WaylandWindow? _owner;
    private bool _coversOwner;

    private Vector2D<int> _position;
    private Vector2D<int> _size;
    private Vector2D<int> _restoredSize;
    private Vector2D<int> _reportedSize;
    private Vector2D<int> _reportedFramebufferSize;
    private (int Width, int Height, bool Maximized, bool Fullscreen, bool Activated) _pending;
    private (int X, int Y) _pendingPopupPosition;
    private Vector2D<int> _targetStart;
    private Vector2D<int> _targetEnd;
    private double _scale = 1;
    private double _reportedScale = 1;
    private string _title;
    private WindowState _state;
    private WindowBorder _border;
    private bool _visible;
    private bool _configured;
    /// <summary>Whether something was drawn since the window was shown: only then the compositor takes it for shown.</summary>
    private bool _hasContent;
    private bool _wasShown;
    private bool _popupDone;
    private bool _initialized;
    private bool _closing;
    private bool _disposed;
    private bool _resizeQueued;
    private bool _renderMissed;
    private WlCallback? _frameShown;
    private readonly WaylandFrameClock _frameClock = new();
    private uint _repositionToken;
    private double _lastUpdate;
    private double _lastRender;

    internal WaylandWindow(WaylandConnection connection, WindowOptions options, WaylandWindow? popupParent)
    {
        _connection = connection;
        _popupParent = popupParent;
        _isPopup = popupParent != null;
        _title = options.Title ?? string.Empty;
        _size = _restoredSize = new(Math.Max(1, options.Size.X), Math.Max(1, options.Size.Y));
        _position = options.Position;
        _state = options.WindowState;
        _border = options.WindowBorder;
        _visible = options.IsVisible;
        TransparentFramebuffer = options.TransparentFramebuffer;
        TopMost = options.TopMost;
        VSync = options.VSync;
        IsEventDriven = options.IsEventDriven;
        _native = new NativeView(this);
    }

    internal bool IsPopup => _isPopup;
    internal WlSurface? Surface => _surface;
    internal XdgToplevel? Toplevel => _toplevel;

    /// <summary>The window is shown without taking the focus (Window.ShowActivated).</summary>
    internal bool IsNonActivating { get; set; }
    internal WaylandConnection Connection => _connection;
    internal nint SurfaceHandle => _surface?.Handle ?? 0;

    /// <summary>Pixels for each logical unit, as the compositor wants them for this window.</summary>
    internal double Scale => _scale;

    internal event Action<double>? ScaleChanged;

    /// <summary>
    /// Creates a window when the process uses this backend, else null.
    /// </summary>
    internal static WaylandWindow? TryCreate(WindowOptions options, IWindow? popupOwner)
    {
        if (!SilkNetGlfwPlatformSelector.UsesOwnWaylandWindows())
        {
            return null;
        }

        if (popupOwner is WaylandWindow owner)
        {
            return new WaylandWindow(owner._connection, options, owner);
        }

        return popupOwner == null && WaylandConnection.TryGetForCurrentThread() is { } connection
            ? new WaylandWindow(connection, options, popupParent: null)
            : null;
    }

    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
        {
            return;
        }

        _surface = _connection.Compositor!.CreateSurface(new SurfaceListener(this));
        _connection.Register(this);
        if (_connection.Viewporter != null && _connection.FractionalScale != null)
        {
            _viewport = _connection.Viewporter.GetViewport(_surface);
            _fractionalScale = _connection.FractionalScale.GetFractionalScale(_surface, new FractionalScaleListener(this));
        }

        // Until the compositor names a scale: the owner's for a popup, else that of the (usually only) output.
        _scale = _popupParent?._scale ?? _connection.GetOutputScale(_outputs);
        ApplySurfaceScale();
        _reportedScale = _scale;
        _reportedSize = _size;
        _reportedFramebufferSize = FramebufferSize;
        _initialized = true;
        _lastUpdate = _lastRender = Time;
        if (_visible)
        {
            Map();
        }

        Load?.Invoke();
    }

    // ---- Showing and hiding ----

    /// <summary>
    /// Gives the surface its role and waits for the compositor's first configure: drawing into it earlier is a
    /// protocol error. A popup that the compositor does not show counts as one that it closed: the program goes on.
    /// </summary>
    private void Map()
    {
        foreach (int milliseconds in s_popupConfigureLimits)
        {
            if (TryMap(TimeSpan.FromMilliseconds(milliseconds)))
            {
                return;
            }

            bool unanswered = _popup != null && !_popupDone;
            Unmap();
            if (!unanswered)
            {
                break;
            }
        }

        _visible = false;
    }

    private bool TryMap(TimeSpan popupLimit)
    {
        if (_isPopup && _popupParent != null && _popupParent._xdgSurface == null)
        {
            // The owner was hidden, or it is a popup that the compositor closed or did not show. Asked before anything is made:
            // the compositor ends the connection for an xdg_surface that is destroyed without a role.
            return false;
        }

        // A surface must have no content when it gets its role; a renderer may have drawn while it was hidden.
        // The answer to such a frame comes only now, and it does not mean that the window is on the screen.
        ForgetFrame();
        _surface!.Attach(null!, 0, 0);
        _surface.Commit();
        _configured = _popupDone = false;
        _xdgSurface = _connection.WmBase!.GetXdgSurface(_surface, new XdgSurfaceListener(this));
        if (!_isPopup)
        {
            // Such a window belongs to a place in its owner: the completion list of an editor, the targets that show
            // where a window can be docked. The compositor puts only a popup there.
            _popupParent = IsNonActivating && _border == WindowBorder.Hidden && _owner?._xdgSurface != null ? _owner : null;
            _coversOwner = _popupParent != null && _connection.Input.TryGetPressSerial(out _);
            if (_coversOwner)
            {
                // Shown while the user drags something: it must not come between the pointer and the window below.
                WlRegion nowhere = _connection.Compositor!.CreateRegion(null!);
                _surface.SetInputRegion(nowhere);
                nowhere.Destroy();
            }
            else
            {
                _surface.SetInputRegion(null!);
            }
        }

        if (_popupParent != null)
        {
            XdgPositioner positioner = CreatePositioner();
            _popup = _xdgSurface.GetPopup(_popupParent._xdgSurface!, positioner, new PopupListener(this));
            positioner.Destroy();
            _popupParent._popups.Add(this);
        }
        else
        {
            _toplevel = _xdgSurface.GetToplevel(new ToplevelListener(this));
            _toplevel.SetTitle(_title);
            _toplevel.SetAppId(ResolveAppId());
            _decoration = _connection.Decorations?.GetToplevelDecoration(_toplevel, new DecorationListener(this));
            // Until it says otherwise; it answers before the first configure is complete.
            _compositorDraws = _decoration != null;
            ApplyDecoration();
            ApplySizeLimits();
            ApplyIcon();
            ApplyParent();
            if (_state == WindowState.Maximized)
            {
                _toplevel.SetMaximized();
            }
            else if (_state == WindowState.Fullscreen)
            {
                _toplevel.SetFullscreen(null!);
            }
        }

        _surface.Commit();
        // The compositor may close a popup at once, without a configure.
        if (!_connection.WaitFor(() => _configured || _popupDone, _popup != null ? popupLimit : ConfigureLimit) || !_configured)
        {
            if (_popup != null)
            {
                return false;
            }

            throw new InvalidOperationException("The Wayland compositor did not configure the window.");
        }

        if (_toplevel != null && _state == WindowState.Minimized)
        {
            _toplevel.SetMinimized();
        }

        // The compositor shows a window when it has content, and whoever asked to draw may not ask again.
        RenderMissed();

        return true;
    }

    private void Unmap(bool surfaceStays = true)
    {
        // The compositor requires a popup to go before the window it belongs to.
        while (_popups.Count > 0)
        {
            WaylandWindow popup = _popups[^1];
            popup._visible = false;
            popup.Unmap();
        }

        if (_xdgSurface == null)
        {
            return;
        }

        if (surfaceStays)
        {
            WaitForLastFrame();
        }

        _configured = _hasContent = _wasShown = false;
        // No word of it may come for a window that is not shown.
        ForgetFrame();
        _popupParent?._popups.Remove(this);
        _connection.Input.ForgetWindow(this);
        _frame?.Dispose();
        _frame = null;
        _decoration?.Destroy();
        _decoration = null;
        _popup?.Destroy();
        _popup = null;
        _toplevel?.Destroy();
        _toplevel = null;
        _xdgSurface.Destroy();
        _xdgSurface = null;
        _surface!.Attach(null!, 0, 0);
        _surface.Commit();
        _connection.Flush();
    }

    /// <summary>
    /// The compositor may hold a frame back until the one before was on the screen or the graphics card is done, and
    /// everything after it waits too, the removal of the content as well. A window shown again before that would have
    /// content when it gets its role: a protocol error, which ends the program.
    /// </summary>
    private void WaitForLastFrame()
    {
        if (_frameShown == null || _connection.WaitFor(() => _frameShown == null, s_lastFrameLimit))
        {
            return;
        }

        // Nobody can see the window, and then only the graphics card holds the frame back, or one of the two is slow.
        FinishDrawing?.Invoke();
        // The answer comes when the compositor works again, and what it held back is free then.
        _connection.Display.Roundtrip();
        _connection.WaitFor(() => _frameShown == null, s_lastFrameLimit);
    }

    /// <summary>Waits until the graphics card has done what was drawn into the window.</summary>
    internal Action? FinishDrawing { get; set; }

    private static string ResolveAppId()
    {
        // What a .desktop file names its application by; the process name is what X11 windows report as well.
        string? name = Environment.GetEnvironmentVariable("PROGPU_WPF_APP_ID");
        return !string.IsNullOrWhiteSpace(name)
            ? name
            : System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "LibreWPF";
    }

    // ---- What an ordinary window tells the compositor ----

    /// <summary>The window this one belongs to: the compositor keeps it above its owner.</summary>
    internal void SetOwner(WaylandWindow? owner)
    {
        if (IsPopup || ReferenceEquals(owner, this))
        {
            return;
        }

        _owner = owner;
        ApplyParent();
    }

    private void ApplyParent()
    {
        if (_toplevel != null)
        {
            // An owner that is not shown has no toplevel and cannot be named; null clears the relation.
            _toplevel.SetParent(_owner?._toplevel!);
        }
    }

    /// <summary>
    /// Names this window again as the owner of those that belong to it. They may have been shown before it, and the compositor
    /// forgets the relation when the owner is hidden: they would stay behind it.
    /// </summary>
    private void AdoptOwnedWindows()
    {
        if (_toplevel == null || !_hasContent)
        {
            return;
        }

        foreach (WaylandWindow window in _connection.Windows)
        {
            if (ReferenceEquals(window._owner, this))
            {
                window.ApplyParent();
            }
        }

        _connection.Flush();
    }

    private void ApplySizeLimits()
    {
        if (_toplevel == null)
        {
            return;
        }

        bool fixedSize = _border == WindowBorder.Fixed && _state == WindowState.Normal;
        var title = new Vector2D<int>(0, TitleHeight);
        // Equal limits are how a window says that it cannot be resized; zero means no limit.
        Vector2D<int> limit = fixedSize ? _size + title : default;
        if (!fixedSize)
        {
            limit = new(
                _maxContent.X > 0 ? Math.Max(_maxContent.X, _minContent.X) : 0,
                _maxContent.Y > 0 ? Math.Max(_maxContent.Y, _minContent.Y) + title.Y : 0);
        }

        _toplevel.SetMaxSize(limit.X, limit.Y);
        if (!fixedSize)
        {
            // Room for the buttons of the title bar, if this backend draws one.
            var least = TitleHeight > 0 ? new Vector2D<int>(MinimumFramedWidth, 1) : default;
            limit = new(
                Math.Max(least.X, _minContent.X),
                Math.Max(least.Y, _minContent.Y) is var y and > 0 ? y + title.Y : 0);
        }

        _toplevel.SetMinSize(limit.X, limit.Y);
    }

    /// <summary>A finger on this window's surface, in surface coordinates. Raised on the connection's queue.</summary>
    internal event Action<PortableTouchInput>? TouchReceived;

    internal void RaiseTouch(PortableTouchInput input) => TouchReceived?.Invoke(input);

    private Vector2D<int> _minContent;
    private Vector2D<int> _maxContent;

    /// <summary>WPF's MinWidth, MinHeight, MaxWidth and MaxHeight of the content, in surface units; 0 is no limit.</summary>
    internal void SetContentSizeLimits(Vector2D<int> min, Vector2D<int> max)
    {
        // Like the rest of xdg_toplevel's state, the limits take effect with the next commit of a frame.
        (_minContent, _maxContent) = (min, max);
        ApplySizeLimits();
    }

    // ---- The frame this backend draws when the compositor does not ----

    /// <summary>The part of the window above its content that this backend draws.</summary>
    private int TitleHeight => _frame != null ? WaylandWindowFrame.GetTitleHeight(FrameStyle) : 0;

    private WaylandFrameStyle FrameStyle => new(
        HasTitle: !_compositorDraws && _border != WindowBorder.Hidden && _state != WindowState.Fullscreen,
        CanResize: _border == WindowBorder.Resizable || _border == WindowBorder.Hidden && _canResizeBorderless,
        CanMinimize: _canMinimize && _compositorMinimizes,
        CanMaximize: _canMaximize && _compositorMaximizes && _border == WindowBorder.Resizable,
        IsMaximized: _state is WindowState.Maximized or WindowState.Fullscreen,
        IsActive: _pending.Activated,
        Colors: _titleBarColors);

    private PortableTitleBarColors _titleBarColors;

    internal void SetTitleBarColors(PortableTitleBarColors colors)
    {
        _titleBarColors = colors;
        if (_frame != null)
        {
            UpdateFrame();
            CommitFrame();
        }
    }

    internal void SetFrameOptions(bool canResizeBorderless, bool canMinimize, bool canMaximize)
    {
        (_canResizeBorderless, _canMinimize, _canMaximize) = (canResizeBorderless, canMinimize, canMaximize);
        UpdateFrame();
    }

    /// <summary>Makes the frame fit the window. It appears with the window's next commit.</summary>
    private void UpdateFrame()
    {
        if (_toplevel == null || !_connection.CanDrawFrames)
        {
            return;
        }

        // A window without a title that can be resized has edges to drag, whoever draws the titles.
        bool needed = _border == WindowBorder.Hidden ? _canResizeBorderless : !_compositorDraws;
        if (!needed)
        {
            if (_frame != null)
            {
                _frame.Dispose();
                _frame = null;
                _xdgSurface!.SetWindowGeometry(0, 0, _size.X, _size.Y);
                ApplySizeLimits();
            }

            return;
        }

        bool created = _frame == null;
        _frame ??= new WaylandWindowFrame(this, _surface!);
        WaylandFrameStyle style = FrameStyle;
        _frame.Update(_size, _scale, _title, style);
        int title = WaylandWindowFrame.GetTitleHeight(style);
        // What the compositor places, snaps and reports the size of: the shadow is not part of it.
        _xdgSurface!.SetWindowGeometry(0, -title, _size.X, _size.Y + title);
        if (created)
        {
            ApplySizeLimits();
        }
    }

    /// <summary>Shows a change of the frame alone.</summary>
    internal void CommitFrame()
    {
        if (_configured)
        {
            _surface!.Commit();
            _connection.Flush();
        }
    }

    internal void BeginMove(uint serial)
    {
        _toplevel?.Move(_connection.Seat!, serial);
        _connection.Flush();
    }

    internal void BeginResize(uint serial, XdgToplevel.ResizeEdgeEnum edge)
    {
        _toplevel?.Resize(_connection.Seat!, serial, edge);
        _connection.Flush();
    }

    internal void ShowWindowMenu(uint serial, int x, int y)
    {
        _toplevel?.ShowWindowMenu(_connection.Seat!, serial, x, y + TitleHeight);
        _connection.Flush();
    }

    internal void OnFrameButton(WaylandFramePart part)
    {
        switch (part)
        {
            case WaylandFramePart.Close:
                _connection.Post(RequestClose);
                break;
            case WaylandFramePart.Minimize:
                WindowState = WindowState.Minimized;
                break;
            case WaylandFramePart.Maximize:
                WindowState = _state == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;
        }
    }

    private void ApplyDecoration() =>
        _decoration?.SetMode(_border == WindowBorder.Hidden
            ? ZxdgToplevelDecorationV1.ModeEnum.ClientSide
            : ZxdgToplevelDecorationV1.ModeEnum.ServerSide);

    /// <summary>Lets the compositor move the window with the pointer, whose left button must be down.</summary>
    internal bool TryBeginMove()
    {
        if (_connection.Input.TryMoveOtherWindow(this))
        {
            return true;
        }

        if (_toplevel == null || !_connection.Input.TryGetPressSerial(out uint serial))
        {
            return false;
        }

        _toplevel.Move(_connection.Seat!, serial);
        _connection.Flush();
        return true;
    }

    /// <summary>The compositor moved the window with the pointer, and it is taken to be there.</summary>
    internal void Follow(Vector2D<int> position)
    {
        if (position != _position)
        {
            _position = position;
            _connection.Post(() => { if (!_disposed) Move?.Invoke(position); });
        }
    }

    /// <summary>Asks the compositor to give the window the keyboard. It may refuse.</summary>
    public void Focus()
    {
        if (_toplevel == null || _pending.Activated || _connection.Activation == null)
        {
            return;
        }

        XdgActivationTokenV1 token = _connection.Activation.GetActivationToken(new ActivationListener(this));
        if (_connection.Input.TryGetLastSerial(out uint serial))
        {
            token.SetSerial(serial, _connection.Seat!);
        }

        if (_connection.Input.KeyboardWindow?._surface is { } focused)
        {
            token.SetSurface(focused);
        }

        token.Commit();
        _connection.Flush();
    }

    // ---- Popup placement ----

    private XdgPositioner CreatePositioner()
    {
        WaylandWindow parent = _popupParent!;
        int x = _position.X - parent._position.X;
        int y = _position.Y - parent._position.Y;
        var horizontal = WaylandPopupAxis.Place(
            x, _size.X, _targetStart.X - parent._position.X, _targetEnd.X - parent._position.X, parent._size.X);
        var vertical = WaylandPopupAxis.Place(
            y, _size.Y, _targetStart.Y - parent._position.Y, _targetEnd.Y - parent._position.Y, parent._size.Y);

        XdgPositioner positioner = _connection.WmBase!.CreatePositioner();
        positioner.SetSize(_size.X, _size.Y);
        // Counted from the corner of the parent with its title bar.
        positioner.SetAnchorRect(horizontal.AnchorStart, vertical.AnchorStart + parent.TitleHeight, horizontal.AnchorLength, vertical.AnchorLength);
        positioner.SetAnchor((horizontal.After, vertical.After) switch
        {
            (true, true) => XdgPositioner.AnchorEnum.BottomRight,
            (true, false) => XdgPositioner.AnchorEnum.TopRight,
            (false, true) => XdgPositioner.AnchorEnum.BottomLeft,
            _ => XdgPositioner.AnchorEnum.TopLeft,
        });
        positioner.SetGravity((horizontal.GrowsForward, vertical.GrowsForward) switch
        {
            (true, true) => XdgPositioner.GravityEnum.BottomRight,
            (true, false) => XdgPositioner.GravityEnum.TopRight,
            (false, true) => XdgPositioner.GravityEnum.BottomLeft,
            _ => XdgPositioner.GravityEnum.TopLeft,
        });
        positioner.SetOffset(horizontal.Offset, vertical.Offset);
        // WPF chose the place without knowing where its window is on the screen. The compositor does know: it puts
        // a popup that would leave the screen on the other side of its target, or moves it.
        var adjustment = XdgPositioner.ConstraintAdjustmentEnum.SlideX | XdgPositioner.ConstraintAdjustmentEnum.SlideY;
        if (horizontal.CanFlip)
        {
            adjustment |= XdgPositioner.ConstraintAdjustmentEnum.FlipX;
        }

        if (vertical.CanFlip)
        {
            adjustment |= XdgPositioner.ConstraintAdjustmentEnum.FlipY;
        }

        positioner.SetConstraintAdjustment(_coversOwner ? XdgPositioner.ConstraintAdjustmentEnum.None : adjustment);
        return positioner;
    }

    /// <summary>What the popup belongs to, in the coordinates of <see cref="Position"/>.</summary>
    internal void SetPlacementTarget(PortableRect target)
    {
        _targetStart = new((int)Math.Floor(target.X), (int)Math.Floor(target.Y));
        _targetEnd = new((int)Math.Ceiling(target.X + target.Width), (int)Math.Ceiling(target.Y + target.Height));
    }

    private void Reposition()
    {
        if (_popup == null)
        {
            return;
        }

        if (_popup.IsRepositionAvailable)
        {
            XdgPositioner positioner = CreatePositioner();
            _popup.Reposition(positioner, ++_repositionToken);
            positioner.Destroy();
            _connection.Flush();
            return;
        }

        Unmap();
        Map();
    }

    // ---- Size and scale ----

    private void ApplySurfaceScale()
    {
        if (_viewport != null)
        {
            _viewport.SetDestination(_size.X, _size.Y);
        }
        else
        {
            _surface!.SetBufferScale((int)_scale);
        }
    }

    private void SetScale(double scale)
    {
        if (!(scale > 0) || scale == _scale)
        {
            return;
        }

        _scale = scale;
        ApplySurfaceScale();
        UpdateFrame();
        QueueGeometryEvents();
    }

    internal void OnOutputsChanged()
    {
        if (_fractionalScale == null && _surface is { Version: < 6 })
        {
            SetScale(_connection.GetOutputScale(_outputs));
        }
    }

    private void SetSize(Vector2D<int> size)
    {
        size = new(Math.Max(1, size.X), Math.Max(1, size.Y));
        if (size == _size)
        {
            return;
        }

        _size = size;
        if (_surface != null)
        {
            ApplySurfaceScale();
            UpdateFrame();
        }

        QueueGeometryEvents();
    }

    private void QueueGeometryEvents()
    {
        if (!_initialized || _resizeQueued)
        {
            return;
        }

        _resizeQueued = true;
        _connection.Post(RaiseGeometryEvents);
    }

    private void RaiseGeometryEvents()
    {
        _resizeQueued = false;
        if (_disposed || _closing)
        {
            return;
        }

        if (_reportedScale != _scale)
        {
            _reportedScale = _scale;
            ScaleChanged?.Invoke(_scale);
        }

        if (!_disposed && _reportedSize != _size)
        {
            _reportedSize = _size;
            Resize?.Invoke(_size);
        }

        Vector2D<int> framebuffer = FramebufferSize;
        if (!_disposed && _reportedFramebufferSize != framebuffer)
        {
            _reportedFramebufferSize = framebuffer;
            FramebufferResize?.Invoke(framebuffer);
        }
    }

    private void OnConfigure(XdgSurface surface, uint serial)
    {
        surface.AckConfigure(serial);
        bool first = !_configured;
        _configured = true;
        Vector2D<int> before = _size;
        if (_popup != null)
        {
            OnPopupConfigured();
        }
        else if (_toplevel != null)
        {
            OnToplevelConfigured(first);
            UpdateFrame();
        }

        if (!first && before == _size)
        {
            // Nothing will be drawn for this configure, so the acknowledgement needs its own commit.
            _surface!.Commit();
        }
    }

    private void OnPopupConfigured()
    {
        // The compositor may have moved the popup to keep it on the screen.
        Vector2D<int> position = _popupParent!._position +
            new Vector2D<int>(_pendingPopupPosition.X, _pendingPopupPosition.Y - _popupParent.TitleHeight);
        if (position != _position)
        {
            _position = position;
            _connection.Post(() => { if (!_disposed) Move?.Invoke(_position); });
        }
    }

    private void OnToplevelConfigured(bool first)
    {
        WindowState state = _pending.Fullscreen ? WindowState.Fullscreen
            : _pending.Maximized ? WindowState.Maximized
            : WindowState.Normal;
        if (first)
        {
            // The compositor has said by now who draws the title, which its sizes include.
            UpdateFrame();
        }

        // The compositor never says that a window is minimized, only that the user works with it again.
        bool minimized = _state == WindowState.Minimized && (first || !_pending.Activated);
        if (state != _state && !minimized)
        {
            _state = state;
            ApplySizeLimits();
            _connection.Post(() => { if (!_disposed) StateChanged?.Invoke(_state); });
        }

        if (_pending.Width > 0 && _pending.Height > 0)
        {
            SetSize(new(_pending.Width, _pending.Height - TitleHeight));
        }
        else if (!first && state == WindowState.Normal && _restoredSize != _size)
        {
            SetSize(_restoredSize);
        }

        if (state == WindowState.Normal)
        {
            _restoredSize = _size;
        }
    }

    internal event Action<WpfDragDropEventArgs>? DragDropReceived;

    /// <summary>Carries a WPF drag beyond its window; see <see cref="WaylandDragSource"/>.</summary>
    internal bool TryStartDrag(ClipboardCopy copy, int allowedEffects, Action<int> completed) =>
        _connection.Data?.TryStartDrag(copy, allowedEffects, completed) == true;

    internal void RaiseDragDrop(WpfDragDropEventArgs args)
    {
        if (!_disposed)
        {
            DragDropReceived?.Invoke(args);
        }
    }

    internal WaylandWindow? PopupParent => _popupParent;

    internal void RaiseFocusChanged(bool focused)
    {
        if (!_disposed)
        {
            FocusChanged?.Invoke(focused);
        }
    }

    private void RequestClose()
    {
        if (_disposed || _closing)
        {
            return;
        }

        Close();
    }

    // ---- IWindow ----

    public bool IsVisible
    {
        get => _visible;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_visible == value)
            {
                return;
            }

            _visible = value;
            if (!_initialized)
            {
                return;
            }

            if (!value)
            {
                Unmap();
                return;
            }

            try
            {
                Map();
            }
            catch
            {
                _visible = false;
                Unmap();
                throw;
            }
        }
    }

    public Vector2D<int> Position
    {
        get => _position;
        set
        {
            if (_position == value)
            {
                return;
            }

            Vector2D<int> before = _position;
            _position = value;
            // Only the compositor places a toplevel; the value is no more than an origin there.
            Reposition();
            if (_popup == null)
            {
                _connection.Input.OnPositionSet(this, new(before.X, before.Y));
            }
        }
    }

    public Vector2D<int> Size
    {
        get => _size;
        set
        {
            if (_state is WindowState.Maximized or WindowState.Fullscreen && _toplevel != null)
            {
                // The compositor decides now; this is the size to return to.
                _restoredSize = value;
                return;
            }

            Vector2D<int> before = _size;
            SetSize(value);
            _restoredSize = _size;
            if (before != _size)
            {
                ApplySizeLimits();
                Reposition();
            }
        }
    }

    public Vector2D<int> FramebufferSize => new(ToPixels(_size.X, _scale), ToPixels(_size.Y, _scale));

    // The rounding wp_fractional_scale_v1 prescribes: half away from zero.
    internal static int ToPixels(int logical, double scale) =>
        Math.Max(1, (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero));

    public string Title
    {
        get => _title;
        set
        {
            _title = value ?? string.Empty;
            _toplevel?.SetTitle(_title);
            if (_frame != null)
            {
                UpdateFrame();
                CommitFrame();
            }
        }
    }

    public WindowState WindowState
    {
        get => _state;
        set
        {
            if (IsPopup || _state == value && value != WindowState.Minimized)
            {
                return;
            }

            if (_toplevel == null)
            {
                _state = value;
                return;
            }

            // The state changes when the compositor says so; it never reports that a window is minimized.
            switch (value)
            {
                case WindowState.Minimized:
                    if (_compositorMinimizes)
                    {
                        _toplevel.SetMinimized();
                        _state = WindowState.Minimized;
                    }

                    // Without the request nothing happens, and whoever asked hears the old state again.
                    _connection.Post(() => { if (!_disposed) StateChanged?.Invoke(_state); });
                    break;
                case WindowState.Maximized:
                    _toplevel.UnsetFullscreen();
                    _toplevel.SetMaximized();
                    break;
                case WindowState.Fullscreen:
                    _toplevel.SetFullscreen(null!);
                    break;
                default:
                    _toplevel.UnsetFullscreen();
                    _toplevel.UnsetMaximized();
                    break;
            }

            _connection.Flush();
        }
    }

    public WindowBorder WindowBorder
    {
        get => _border;
        set
        {
            _border = value;
            ApplyDecoration();
            UpdateFrame();
            ApplySizeLimits();
        }
    }

    public bool IsClosing
    {
        get => _closing;
        set => _closing = value;
    }

    public INativeWindow? Native => _surface != null && !_disposed ? _native : null;

    // ProGPU renders only into a window with a handle.
    public nint Handle => SurfaceHandle;

    public IWindowHost Parent => null!;
    public bool IsInitialized => _initialized && !_disposed;
    public Rectangle<int> BorderSize => default;
    public double Time => Stopwatch.GetElapsedTime(_start).TotalSeconds;
    public GraphicsAPI API => GraphicsAPI.None;
    public bool TransparentFramebuffer { get; }
    public bool TopMost { get; set; }
    public string? WindowClass => null;
    public IGLContext? GLContext => null;
    public IGLContext? SharedContext => null;
    public IVkSurface? VkSurface => null;
    public Vector4D<int>? PreferredBitDepth => null;
    public int? PreferredDepthBufferBits => null;
    public int? PreferredStencilBufferBits => null;
    public int? Samples => null;
    public VideoMode VideoMode => default;
    public IMonitor? Monitor { get => null; set { } }
    public bool IsContextControlDisabled { get => true; set { } }
    public bool ShouldSwapAutomatically { get => false; set { } }
    public bool VSync { get; set; }
    public bool IsEventDriven { get; set; }
    public double FramesPerSecond { get; set; }
    public double UpdatesPerSecond { get; set; }

    public event Action? Load;
    public event Action? Closing;
    public event Action<double>? Update;
    public event Action<double>? Render;
    public event Action<Vector2D<int>>? Move;
    public event Action<Vector2D<int>>? Resize;
    public event Action<Vector2D<int>>? FramebufferResize;
    public event Action<bool>? FocusChanged;
    public event Action<WindowState>? StateChanged;
    // Dropping files needs wl_data_device, which this backend does not use yet.
    public event Action<string[]>? FileDrop { add { } remove { } }

    public void DoEvents()
    {
        if (!_disposed)
        {
            _connection.Pump(IsEventDriven);
        }
    }

    public void DoUpdate()
    {
        if (_disposed || _closing)
        {
            return;
        }

        double now = Time;
        double elapsed = now - _lastUpdate;
        _lastUpdate = now;
        Update?.Invoke(elapsed);
    }

    public void DoRender()
    {
        if (_disposed || _closing)
        {
            return;
        }

        // The compositor closes a popup at once that has content before the window it belongs to is on the screen, such as the
        // description that opens together with its completion list.
        if (!_configured || _frameShown != null || _popupParent is { _wasShown: false })
        {
            _renderMissed = true;
            return;
        }

        double now = Time;
        double elapsed = now - _lastRender;
        _lastRender = now;
        Render?.Invoke(elapsed);
        _connection.Flush();
    }

    /// <summary>Draws what could not be drawn when it was asked for.</summary>
    private void RenderMissed()
    {
        if (_renderMissed)
        {
            _renderMissed = false;
            _connection.Post(DoRender);
        }
    }

    /// <summary>The next thing the caller does is to present what it drew.</summary>
    /// <remarks>
    /// Presenting in step with the screen waits until the compositor has shown the frame before, and it shows none of
    /// a window that is covered or minimized: the thread would stand still, with every other window on it. So nothing
    /// is drawn until the compositor asks for the next frame.
    /// </remarks>
    internal void OnPresenting()
    {
        _frameShown = _surface?.Frame(new FrameListener(this));
        if (!_hasContent && _toplevel != null)
        {
            _hasContent = true;
            // After the caller has presented: a window without content cannot be an owner yet.
            _connection.Post(AdoptOwnedWindows);
        }
    }

    /// <summary>The clock of the screen that shows the window, or null while no screen with a known rate does.</summary>
    internal DisplayFrameClock? FrameClock => _connection.GetRefreshPeriod(_outputs) == null ? null : _frameClock;

    private void ForgetFrame()
    {
        _frameShown?.Dispose();
        _frameShown = null;
    }

    public void ContinueEvents() => _connection.Wake();

    public void Close()
    {
        if (_closing || _disposed)
        {
            return;
        }

        _closing = true;
        Closing?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _visible = false;
        Unmap(surfaceStays: false);
        _disposed = true;
        if (_surface == null)
        {
            return;
        }

        _connection.Unregister(this);
        _fractionalScale?.Destroy();
        _viewport?.Destroy();
        _surface.Destroy();
        _surface = null;
        _connection.Flush();
    }

    public void Reset() => throw new NotSupportedException("Create a new window instead.");

    public void Run(Action onFrame)
    {
        while (!_closing && !_disposed)
        {
            onFrame();
        }
    }

    public object Invoke(Delegate d, params object[] args) => d.DynamicInvoke(args)!;

    public IWindow CreateWindow(WindowOptions opts) => new WaylandWindow(_connection, opts, popupParent: null);

    // Without xdg_toplevel_icon_v1 the icon of a Wayland window comes from the .desktop file its application ID names.
    public void SetWindowIcon(ReadOnlySpan<RawImage> icons)
    {
        _iconPictures.Clear();
        foreach (RawImage image in icons)
        {
            if (image.Width > 0 && image.Height > 0 && image.Pixels.Length >= image.Width * image.Height * 4)
            {
                _iconPictures.Add(ToSquarePicture(image));
            }
        }

        ApplyIcon();
    }

    private readonly List<WaylandPicture> _iconPictures = [];

    /// <summary>Tells the compositor the icon. Like the title, it takes effect with the next commit.</summary>
    private void ApplyIcon()
    {
        if (_toplevel == null || _connection.ToplevelIcons is not { } icons || _connection.Shm is not { } shm)
        {
            return;
        }

        if (_iconPictures.Count == 0)
        {
            // No icon object: the compositor's default icon again.
            icons.SetIcon(_toplevel, null);
            return;
        }

        XdgToplevelIconV1 icon = icons.CreateIcon();
        var buffers = new List<WlBuffer>(_iconPictures.Count);
        foreach (WaylandPicture picture in _iconPictures)
        {
            WlBuffer buffer = WaylandSharedMemory.CreateKeptBuffer(shm, picture);
            buffers.Add(buffer);
            icon.AddBuffer(buffer, 1);
        }

        icons.SetIcon(_toplevel, icon);
        // Once set, the toplevel keeps the icon: the object and then its buffers can go.
        icon.Destroy();
        foreach (WlBuffer buffer in buffers)
        {
            buffer.Destroy();
        }
    }

    /// <summary>The compositor takes square icons only: the image goes in the middle of a square of its longer side.</summary>
    private static WaylandPicture ToSquarePicture(RawImage image)
    {
        int side = Math.Max(image.Width, image.Height);
        var picture = new WaylandPicture(side, side);
        int left = (side - image.Width) / 2;
        int top = (side - image.Height) / 2;
        ReadOnlySpan<byte> rgba = image.Pixels.Span;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int i = (y * image.Width + x) * 4;
                uint a = rgba[i + 3];
                uint r = rgba[i] * a / 255, g = rgba[i + 1] * a / 255, b = rgba[i + 2] * a / 255;
                picture.Pixels[(top + y) * side + left + x] = a << 24 | r << 16 | g << 8 | b;
            }
        }

        return picture;
    }

    public Vector2D<int> PointToClient(Vector2D<int> point) => point - _position;
    public Vector2D<int> PointToScreen(Vector2D<int> point) => point + _position;
    public Vector2D<int> PointToFramebuffer(Vector2D<int> point) =>
        new((int)Math.Round(point.X * _scale), (int)Math.Round(point.Y * _scale));

    // ---- Protocol listeners ----

    private sealed class SurfaceListener(WaylandWindow window) : WlSurface.Listener
    {
        protected override void Enter(WlSurface eventSender, WlOutput output)
        {
            if (output != null)
            {
                window._outputs.Add(output.Handle);
                window.OnOutputsChanged();
            }
        }

        protected override void Leave(WlSurface eventSender, WlOutput output)
        {
            if (output != null)
            {
                window._outputs.Remove(output.Handle);
                window.OnOutputsChanged();
            }
        }

        protected override void PreferredBufferScale(WlSurface eventSender, int factor)
        {
            if (window._fractionalScale == null)
            {
                window.SetScale(factor);
            }
        }
    }

    private sealed class FrameListener(WaylandWindow window) : WlCallback.Listener
    {
        protected override void Done(WlCallback eventSender, uint callbackData)
        {
            if (!ReferenceEquals(eventSender, window._frameShown))
            {
                return;
            }

            window.ForgetFrame();
            if (!window._wasShown)
            {
                window._wasShown = true;
                foreach (WaylandWindow popup in window._popups)
                {
                    popup.RenderMissed();
                }
            }

            if (window._connection.GetRefreshPeriod(window._outputs) is { } period)
            {
                window._frameClock.OnFrameWanted(Stopwatch.GetTimestamp(), period);
            }

            window.RenderMissed();
        }
    }

    private sealed class FractionalScaleListener(WaylandWindow window) : WpFractionalScaleV1.Listener
    {
        protected override void PreferredScale(WpFractionalScaleV1 eventSender, uint scale) =>
            window.SetScale(scale / 120.0);
    }

    private sealed class XdgSurfaceListener(WaylandWindow window) : XdgSurface.Listener
    {
        protected override void Configure(XdgSurface eventSender, uint serial)
        {
            if (ReferenceEquals(eventSender, window._xdgSurface))
            {
                window.OnConfigure(eventSender, serial);
            }
        }
    }

    private sealed class ToplevelListener(WaylandWindow window) : XdgToplevel.Listener
    {
        protected override void Configure(XdgToplevel eventSender, int width, int height, ReadOnlySpan<byte> states)
        {
            bool maximized = false, fullscreen = false, activated = false;
            foreach (uint state in MemoryMarshal.Cast<byte, uint>(states))
            {
                maximized |= state == (uint)XdgToplevel.StateEnum.Maximized;
                fullscreen |= state == (uint)XdgToplevel.StateEnum.Fullscreen;
                activated |= state == (uint)XdgToplevel.StateEnum.Activated;
            }

            window._pending = (width, height, maximized, fullscreen, activated);
        }

        protected override void WmCapabilities(XdgToplevel eventSender, ReadOnlySpan<byte> capabilities)
        {
            window._compositorMinimizes = window._compositorMaximizes = false;
            foreach (uint capability in MemoryMarshal.Cast<byte, uint>(capabilities))
            {
                window._compositorMinimizes |= capability == (uint)XdgToplevel.WmCapabilitiesEnum.Minimize;
                window._compositorMaximizes |= capability == (uint)XdgToplevel.WmCapabilitiesEnum.Maximize;
            }
        }

        protected override void Close(XdgToplevel eventSender) => window._connection.Post(window.RequestClose);
    }

    private sealed class DecorationListener(WaylandWindow window) : ZxdgToplevelDecorationV1.Listener
    {
        // The compositor may refuse to draw the title; a configure of the window follows.
        protected override void Configure(ZxdgToplevelDecorationV1 eventSender, ZxdgToplevelDecorationV1.ModeEnum mode) =>
            window._compositorDraws = window._border == WindowBorder.Hidden || mode == ZxdgToplevelDecorationV1.ModeEnum.ServerSide;
    }

    private sealed class PopupListener(WaylandWindow window) : XdgPopup.Listener
    {
        protected override void Configure(XdgPopup eventSender, int x, int y, int width, int height) =>
            window._pendingPopupPosition = (x, y);

        protected override void PopupDone(XdgPopup eventSender)
        {
            window._popupDone |= ReferenceEquals(eventSender, window._popup);
            window._connection.Post(() =>
            {
                if (ReferenceEquals(eventSender, window._popup))
                {
                    window._visible = false;
                    window.Unmap();
                }
            });
        }
    }

    private sealed class ActivationListener(WaylandWindow window) : XdgActivationTokenV1.Listener
    {
        protected override void Done(XdgActivationTokenV1 eventSender, string token)
        {
            eventSender.Destroy();
            if (window._surface != null && !window._disposed)
            {
                window._connection.Activation!.Activate(token, window._surface);
            }
        }
    }

    private sealed class NativeView(WaylandWindow window) : INativeWindow
    {
        public NativeWindowFlags Kind => NativeWindowFlags.Wayland;
        public (nint Display, nint Surface)? Wayland => (window._connection.Display.Handle, window.SurfaceHandle);
        // Zero, not null: ProGPU takes the window's own handle for a GLFW window when there is no value at all.
        public nint? Glfw => 0;
        public nint? Cocoa => null;
        public nint? Sdl => null;
        public nint? DXHandle => null;
        public nint? WinRT => null;
        public (nint Window, nint Surface)? Android => null;
        public (nint? Display, nint? Surface)? EGL => null;
        public (nint Window, uint Framebuffer, uint Colorbuffer, uint ResolveFramebuffer)? UIKit => null;
        public (nint Display, nint Window)? Vivante => null;
        public (nint Hwnd, nint HDC, nint HInstance)? Win32 => null;
        public (nint Display, nuint Window)? X11 => null;
    }
}
