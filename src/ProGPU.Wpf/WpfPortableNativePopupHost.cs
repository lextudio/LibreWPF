using System;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using ProGPU.Scene;
using System.Windows.Media.ProGPU.Platform;

namespace System.Windows.Media.ProGPU;

internal interface IWpfPortableNativePopupHost : IDisposable
{
    NativeWindowHandle NativeWindowHandle { get; }

    bool TryGetDesktopWindowSnapshot(out ProGpuWpfDiagnostics.DesktopWindowSnapshot snapshot)
    {
        snapshot = default;
        return false;
    }

    bool HasPresentedFrame { get; }

    bool HasGpuHitTestCache { get; }

    bool TryGetGpuHitTestCacheSnapshot(out ProGpuWpfDiagnostics.GpuHitTestCacheSnapshot snapshot);

    bool TryHitTestOwners(double x, double y, Span<object?> owners, out int ownerCount);

    bool TryQueryHitTestBoundsOwners(
        double minX,
        double minY,
        double maxX,
        double maxY,
        Span<object?> owners,
        out int ownerCount);

    void SetInputHandler(Func<WpfInputEventArgs, bool> inputHandler);

    // Called with the popup's place, in the units of SetPosition, when the compositor put it elsewhere than asked.
    void SetMovedHandler(Action<int, int> movedHandler)
    {
    }

    void RaiseInputForDiagnostics(WpfInputEventArgs input);

    // Scale of the owner's legacy position transport, never the popup framebuffer.
    void SetOwnerTransportScale(double dpiScaleX, double dpiScaleY);

    void SetPosition(int x, int y);

    // Tells a host whose compositor keeps popups on the screen what the popup belongs to, in the
    // coordinates of the placement query. False when WPF has to keep the popup on the screen itself.
    bool TrySetPlacementTarget(PortableRect target) => false;

    void SetSize(int width, int height);

    void Show();

    void Hide();

    // The popup window renders through its own host and scheduler; the owner's
    // render request does not reach it.
    void RequestRender()
    {
    }
}

internal sealed class WpfPortableNativePopupHost : IWpfPortableNativePopupHost
{
    private readonly ProGpuWpfWindowHost _ownerHost;
    private readonly ProGpuWpfWindowHost _popupHost;
    private Func<WpfInputEventArgs, bool>? _inputHandler;
    private Action<int, int>? _movedHandler;
    private double _ownerTransportScaleX;
    private double _ownerTransportScaleY;
    private int _nativeLogicalX;
    private int _nativeLogicalY;
    private PortableRect _placementTarget;
    private bool _isInitialized;
    private bool _isVisible;
    private bool _isPumping;
    private bool _disposeWhenPumpCompletes;
    private bool _isDisposed;

    public NativeWindowHandle NativeWindowHandle => _popupHost.NativeWindowHandle;

    public bool HasPresentedFrame => !_isDisposed && _popupHost.HasPresentedFrame;

    public bool TryGetDesktopWindowSnapshot(out ProGpuWpfDiagnostics.DesktopWindowSnapshot snapshot)
    {
        snapshot = default;
        return !_isDisposed && _isVisible && _popupHost.TryGetDesktopWindowSnapshot(out snapshot);
    }

    public bool HasGpuHitTestCache =>
        TryGetGpuHitTestCacheSnapshot(out var snapshot) && snapshot.OwnerCount > 0;

    public bool TryGetGpuHitTestCacheSnapshot(out ProGpuWpfDiagnostics.GpuHitTestCacheSnapshot snapshot)
    {
        snapshot = default;
        return !_isDisposed && _popupHost.TryGetGpuHitTestCacheSnapshot(out snapshot);
    }

    public bool TryHitTestOwners(double x, double y, Span<object?> owners, out int ownerCount)
    {
        ownerCount = 0;
        return !_isDisposed && _popupHost.TryHitTestOwners(x, y, owners, out ownerCount);
    }

    public bool TryQueryHitTestBoundsOwners(
        double minX,
        double minY,
        double maxX,
        double maxY,
        Span<object?> owners,
        out int ownerCount)
    {
        ownerCount = 0;
        return !_isDisposed && _popupHost.TryQueryHitTestBoundsOwners(
            minX,
            minY,
            maxX,
            maxY,
            owners,
            out ownerCount);
    }

    internal WpfPortableNativePopupHost(
        ProGpuWpfWindowHost ownerHost,
        IPortablePresentationSourceHost source,
        PortablePopupCreateRequest request,
        double dpiScaleX,
        double dpiScaleY)
    {
        _ownerHost = ownerHost;
        _ownerTransportScaleX = NormalizeDeviceScale(dpiScaleX);
        _ownerTransportScaleY = NormalizeDeviceScale(dpiScaleY);
        _nativeLogicalX = ToNativeLogicalScreenCoordinate(request.PopupScreenDeviceX, _ownerTransportScaleX);
        _nativeLogicalY = ToNativeLogicalScreenCoordinate(request.PopupScreenDeviceY, _ownerTransportScaleY);
        _popupHost = new ProGpuWpfWindowHost(new ProGpuWpfWindowOptions
        {
            RendererMode = ownerHost.RendererMode,
            DeviceProvider = ownerHost.DeviceProvider,
            EnableNativeMilHitTesting = ownerHost.NativeMilHitTestingEnabled,
            Title = string.Empty,
            Width = 1,
            Height = 1,
            // WPF placement uses device-screen pixels. Silk/GLFW window positions use
            // native logical screen coordinates, including on Retina displays.
            Left = _nativeLogicalX,
            Top = _nativeLogicalY,
            IsVisible = false,
            IsEventDriven = false,
            // Native transient ownership keeps the popup above its owner. A global topmost
            // level would incorrectly float it above other applications on macOS/X11.
            Topmost = IsTopmost(ownerHost.Topmost, OperatingSystem.IsWindows()),
            ShowActivated = false,
            TransparentFramebuffer = request.IsTransparent,
            WindowBorder = ProGpuWpfWindowBorder.Hidden,
            IsPopupSurface = true,
            EnablePortablePopupService = false,
            IncludePortablePopupRootsInWpfReplay = true,
            // Cocoa/GLFW reports pointer positions for these transient surfaces in
            // popup-local logical coordinates. Do not reinterpret them as coordinates
            // relative to the owner window: doing so subtracts the popup screen origin
            // a second time and causes every menu hover event to miss its item.
            NativePointerCoordinatesAreOwnerRelative = false,
            SharedRenderDeviceOwner = ownerHost,
            CompositorOptions = new CompositorOptions
            {
                GlyphAtlasSize = 1024,
                // The path atlas starts at 512 and grows on demand, so this is only a ceiling. A
                // drop-down is small in pixels but not in paths: 60 list rows at 2x do not fit
                // 1024, and paths that do not fit the ceiling are not drawn. Keep the compositor
                // default instead of a smaller popup limit.
                PathAtlasSize = CompositorOptions.Default.PathAtlasSize,
                InitialVertexCount = 4096,
                InitialIndexCount = 6144,
                EnableGpuHitTesting = true,
                EnableCompiledSceneCache = true,
                PrimarySampleCount = ProGpuWpfMultisampling.SampleCount
            }
        })
        {
            // Input and native-window events are per surface. Reusing the process-wide default
            // service instance would broadcast the popup's move/focus callbacks to the owner.
            PlatformServices = new CrossPlatformWpfPlatformServices(),
            WpfResourceResolver = ownerHost.WpfResourceResolver,
            WpfImageSourceAdapter = ownerHost.WpfImageSourceAdapter
        };
        try
        {
            _popupHost.UseExternalNativeLoopPump();
            _popupHost.InheritModalInputOwner(ownerHost);
            if (!_popupHost.TryBindPortablePresentationSource(source))
                throw new PlatformNotSupportedException("The popup presentation source cannot be bound to a native ProGPU host.");

            // Seed the not-yet-created surface once. After initialization its own
            // native framebuffer/content callbacks are authoritative for source DPI.
            _popupHost.UpdatePortablePresentationSourceDpiScale(dpiScaleX, dpiScaleY);
            _popupHost.InputReceived += OnPopupInputReceived;
            _ownerHost.OwnedPopupTick += OnOwnerUpdateTick;
        }
        catch { DisposePreservingFailure(); throw; }
    }

    /// <summary>
    /// Windows keeps the windows that are always on top in a band of their own. It lifts an owned window there only when the
    /// owner becomes topmost later, and the popup gets its owner after it was created: it would open behind a topmost owner.
    /// </summary>
    internal static bool IsTopmost(bool ownerIsTopmost, bool isWindows) => ownerIsTopmost && isWindows;

    public static IWpfPortableNativePopupHost? TryCreate(
        ProGpuWpfWindowHost ownerHost,
        IPortablePresentationSourceHost source,
        PortablePopupCreateRequest request,
        double dpiScaleX,
        double dpiScaleY)
    {
        ArgumentNullException.ThrowIfNull(ownerHost);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);

        bool explicitlyDisabled = string.Equals(
            Environment.GetEnvironmentVariable("PROGPU_WPF_DISABLE_NATIVE_POPUPS"),
            "1",
            StringComparison.Ordinal);
        bool isWayland = ownerHost.SilkWindow is not global::ProGPU.Wayland.WaylandWindow &&
            ownerHost.SilkWindow?.Native?.Wayland is not null;
        if (!ShouldUseNativePopup(
                OperatingSystem.IsWindows(),
                OperatingSystem.IsMacOS(),
                explicitlyDisabled,
                isWayland))
        {
            return null;
        }

        // WPF places the popup after this, from the origin of its owner.
        ownerHost.RefreshX11ClientOrigin();
        return new WpfPortableNativePopupHost(ownerHost, source, request, dpiScaleX, dpiScaleY);
    }

    internal static bool ShouldUseNativePopup(
        bool isWindows,
        bool isMacOS,
        bool explicitlyDisabled,
        bool isWayland)
    {
        // GLFW exposes Wayland popup surfaces as ordinary xdg_toplevel windows and
        // cannot position them. Cocoa transient child windows are positionable and
        // their owner-relative pointer coordinates are normalized by the popup bridge.
        // This factory is reached only for a portable owner. Windows, X11 and
        // Cocoa use owned native surfaces; native WPF HWND routing is separate.
        _ = isWindows;
        _ = isMacOS;
        return !explicitlyDisabled && !isWayland;
    }

    public void SetInputHandler(Func<WpfInputEventArgs, bool> inputHandler)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        _inputHandler = inputHandler ?? throw new ArgumentNullException(nameof(inputHandler));
    }

    public void SetMovedHandler(Action<int, int> movedHandler)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(movedHandler);
        if (_movedHandler == null)
        {
            _popupHost.WindowEventReceived += OnPopupWindowEventReceived;
        }

        _movedHandler = movedHandler;
    }

    private void OnPopupWindowEventReceived(object? sender, WpfWindowEventArgs e)
    {
        // Wayland only: its compositor slides or flips a popup that would leave the screen. Elsewhere WPF does that
        // itself, and a move event only repeats, possibly late, what WPF asked for.
        if (!_isDisposed && e is { Kind: WpfWindowEventKind.WindowPositionChanged, Left: { } left, Top: { } top } &&
            _popupHost.SilkWindow is global::ProGPU.Wayland.WaylandWindow)
        {
            // The popup's own host keeps the origin too and would write the old one back with its next frame.
            _popupHost.UpdatePortablePresentationSourceClientOrigin(left, top);
            _movedHandler?.Invoke(
                ToTransportCoordinate(left, _ownerTransportScaleX), ToTransportCoordinate(top, _ownerTransportScaleY));
        }
    }

    // The way back from ToNativeLogicalScreenCoordinate.
    internal static int ToTransportCoordinate(int nativeCoordinate, double deviceScale) =>
        (int)Math.Clamp(
            Math.Round(nativeCoordinate * NormalizeDeviceScale(deviceScale), MidpointRounding.AwayFromZero),
            int.MinValue, int.MaxValue);

    public void RaiseInputForDiagnostics(WpfInputEventArgs input)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(input);
        // Native input is dispatched by DoEvents after its pre-event render has
        // refreshed the GPU hit-test cache. Preserve that ordering for injected
        // input so diagnostics exercise the same popup state as the native path.
        PumpEventsIfNeeded();
        _popupHost.RaiseInputForDiagnostics(input);
    }

    // A failed Show disposes this host while WPF still has the popup open, so what WPF does to an open popup until it
    // closes it (scale, position, size, hide) must be harmless afterwards. Only showing it again is an error.
    public void SetOwnerTransportScale(double dpiScaleX, double dpiScaleY)
    {
        if (_isDisposed)
            return;
        _ownerTransportScaleX = NormalizeDeviceScale(dpiScaleX);
        _ownerTransportScaleY = NormalizeDeviceScale(dpiScaleY);
    }

    public void SetPosition(int x, int y)
    {
        if (_isDisposed)
            return;
        _nativeLogicalX = ToNativeLogicalScreenCoordinate(x, _ownerTransportScaleX);
        _nativeLogicalY = ToNativeLogicalScreenCoordinate(y, _ownerTransportScaleY);
        _popupHost.SetPosition(_nativeLogicalX, _nativeLogicalY);
    }

    public bool TrySetPlacementTarget(PortableRect target)
    {
        if (_isDisposed || _ownerHost.SilkWindow is not global::ProGPU.Wayland.WaylandWindow)
        {
            return false;
        }

        _placementTarget = target;
        (_popupHost.SilkWindow as global::ProGPU.Wayland.WaylandWindow)?.SetPlacementTarget(new(target.X, target.Y, target.Width, target.Height));
        return true;
    }

    internal static int ToNativeLogicalScreenCoordinate(int deviceCoordinate, double deviceScale)
    {
        double normalizedScale = NormalizeDeviceScale(deviceScale);
        double value = deviceCoordinate / normalizedScale;
        if (value <= int.MinValue)
        {
            return int.MinValue;
        }

        if (value >= int.MaxValue)
        {
            return int.MaxValue;
        }

        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static double NormalizeDeviceScale(double deviceScale) =>
        double.IsFinite(deviceScale) && deviceScale > 0.0
            ? deviceScale
            : 1.0;

    public void RequestRender()
    {
        if (_isDisposed)
            return;
        // The popup's PresentationSource asks for a render without naming the
        // changed visual, so dirty the popup root; otherwise its retained scene
        // is presented again unchanged (a MenuItem never shows its hover state).
        _popupHost.InvalidateWpfSourceForPortableRender(null);
        _popupHost.RequestRenderAndWakeNativeLoop();
    }

    public void SetSize(int width, int height)
    {
        if (_isDisposed)
            return;
        _popupHost.SetClientSize(Math.Max(1, width), Math.Max(1, height));
    }

    public void Show()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        EnsureInitialized();
        // X11 window managers are allowed to ignore a position supplied before a
        // transient window is mapped. Reapply the settled WPF placement after the
        // owner/type hints exist and immediately before the nonactivating map.
        _popupHost.SetPosition(_nativeLogicalX, _nativeLogicalY);
        (_popupHost.SilkWindow as global::ProGPU.Wayland.WaylandWindow)?.SetPlacementTarget(
            new(_placementTarget.X, _placementTarget.Y, _placementTarget.Width, _placementTarget.Height));
        _isVisible = true;
        try
        {
            _popupHost.ShowWithoutActivation(show =>
                _ownerHost.PlatformServices.WindowDecorations.TryShowOwnedPopup(
                    _ownerHost.SilkWindow!, _popupHost.SilkWindow!, show));
        }
        catch
        {
            _isVisible = false;
            DisposePreservingFailure();
            throw;
        }
    }

    public void Hide()
    {
        if (_isDisposed)
            return;
        _isVisible = false;
        _popupHost.Hide();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _ownerHost.OwnedPopupTick -= OnOwnerUpdateTick;
        _popupHost.InputReceived -= OnPopupInputReceived;
        _popupHost.WindowEventReceived -= OnPopupWindowEventReceived;
        _inputHandler = null;
        _movedHandler = null;
        if (_isPumping)
        {
            _disposeWhenPumpCompletes = true;
            return;
        }

        _popupHost.Dispose();
    }

    private void EnsureInitialized()
    {
        if (_isInitialized)
        {
            return;
        }

        try
        {
            // Hidden initialization can fail after creating a native window or
            // render target. Its partial ownership has the same cleanup rule as
            // rejected owner configuration, before the popup can be published.
            _popupHost.InitializeHidden();
            bool ownerConfigured = false;
            if (_ownerHost.SilkWindow is { } ownerWindow && _popupHost.SilkWindow is { } popupWindow)
            {
                ownerConfigured = _ownerHost.PlatformServices.WindowDecorations.TryPreparePopupOwner(ownerWindow, popupWindow);
            }

            if (!ownerConfigured)
            {
                throw new PlatformNotSupportedException("The selected native popup owner could not be configured.");
            }
            _isInitialized = true;
        }
        catch
        {
            // Never retain or show a partially initialized/unowned replacement
            // after explicit native popup selection, on any platform.
            DisposePreservingFailure();
            throw;
        }
    }

    private void DisposePreservingFailure()
    {
        try { Dispose(); }
        catch
        {
            // The inner source host retains its exact failed renderer/native
            // cleanup owner in the creating-thread retirement queue. Do not
            // replace the setup/input exception or touch arbitrary Exception.Data.
        }
    }

    private void OnOwnerUpdateTick(object? sender, EventArgs e)
    {
        PumpEventsIfNeeded();
    }

    private void PumpEventsIfNeeded()
    {
        if (!ShouldPumpEvents(_isDisposed, _isInitialized, _isVisible, _isPumping))
        {
            return;
        }

        _isPumping = true;
        Exception? inputFailure = null;
        try
        {
            _popupHost.DoEvents();
        }
        catch (ObjectDisposedException) when (_isDisposed)
        {
        }
        catch (Exception failure)
        {
            inputFailure = failure;
            throw;
        }
        finally
        {
            _isPumping = false;
            if (_disposeWhenPumpCompletes)
            {
                _disposeWhenPumpCompletes = false;
                try { _popupHost.Dispose(); }
                catch (Exception) when (inputFailure != null)
                {
                    // Failed cleanup stays queued by the inner source host.
                }
            }
        }
    }

    internal static bool ShouldPumpEvents(
        bool isDisposed,
        bool isInitialized,
        bool isVisible,
        bool isPumping) =>
        !isDisposed && isInitialized && isVisible && !isPumping;

    private void OnPopupInputReceived(object? sender, WpfInputEventArgs e)
    {
        if (!_isDisposed && _inputHandler?.Invoke(e) == true && e.NativePointer == null)
        {
            // Legacy host delivery retains its existing ownership convention.
            // Native source delivery publishes Handled independently: accepting
            // a packet must not claim unconsumed point/line scrolling.
            e.Handled = true;
        }
    }
}
