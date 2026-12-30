using System;
using System.Buffers;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media.ProGPU.Platform;
using LeXtudio.UI.Hosting;
using ProGPU.Wpf.Interop;
using ProGPU.Backend;

namespace System.Windows.Media.ProGPU;

public sealed class WpfPortablePresentationSourceBridge : IDisposable, IPortableNativeCaretService, IPortableDragSourceService
{
    private const string TraceHitTestEnvironmentVariable = "PROGPU_WPF_TRACE_HIT_TEST";
    private const int HitTestOwnerBufferCapacity = 64;

    private static readonly bool s_traceHitTest = IsHitTestTraceEnabled();

    private readonly ProGpuWpfWindowHost _host;
    private readonly IPortablePresentationSourceHost _source;
    private readonly bool _ownsSource;
    private Func<double, double, object?>? _hitTestOverrideHandler;
    private Func<double, double, object?[]?>? _hitTestAllOverrideHandler;
    private PortableHitTestAllBufferOverride? _hitTestAllBufferOverrideHandler;
    private Func<double, double, double, double, object?[]?>? _hitTestBoundsOverrideHandler;
    private PortableGeometryHitTestBufferOverride? _hitTestBoundsBufferOverrideHandler;
    private Func<double, double, double, double, object?[]?>? _hitTestEllipseBoundsOverrideHandler;
    private PortableGeometryHitTestBufferOverride? _hitTestEllipseBoundsBufferOverrideHandler;
    private bool _isDisposed;
    private NativeWindowCaret? _nativeCaret;
    private NativeWindowHandle _nativeCaretWindow;

    private WpfPortablePresentationSourceBridge(
        ProGpuWpfWindowHost host,
        IPortablePresentationSourceHost source,
        bool ownsSource)
    {
        _host = host;
        _source = source;
        _ownsSource = ownsSource;
        if (source is IPortableNativeCaretHost caretHost &&
            (caretHost.NativeCaretService == null ||
             caretHost.NativeCaretService is WpfPortablePresentationSourceBridge previous && ReferenceEquals(previous._host, host)))
            caretHost.NativeCaretService = this;
        if (source is IPortableNativeViewHost viewHost &&
            (viewHost.NativeViewProvider == null ||
             viewHost.NativeViewProvider.Target is WpfPortablePresentationSourceBridge previousBridge && ReferenceEquals(previousBridge._host, host)))
            viewHost.NativeViewProvider = GetNativeView;
        if (source is IPortableDragSourceHost dragHost &&
            (dragHost.DragSourceService == null ||
             dragHost.DragSourceService is WpfPortablePresentationSourceBridge previousDrag && ReferenceEquals(previousDrag._host, host)))
            dragHost.DragSourceService = this;
    }

    bool IPortableDragSourceService.TryStart(IPortableClipboardData data, int allowedEffects, Action<int> completed)
    {
        ThrowIfDisposed();
        ClipboardCopy copy = ClipboardCopy.Create(data, Platform.DesktopWpfClipboard.ReadAll(data));
        if (_host.SilkWindow is global::ProGPU.Wayland.WaylandWindow wayland)
            return wayland.TryStartDrag(copy, allowedEffects, completed);

        ProGpuWpfWindowHost host = _host;
        return TryGetNativeHandle(out nint window) && SynchronizationContext.Current is { } context &&
            DragDropHost.TryStart(window, copy, (DropEffects)allowedEffects & (DropEffects.Copy | DropEffects.Move | DropEffects.Link),
                action => context.Post(static state => ((Action)state!)(), action),
                effect =>
                {
                    // AppKit kept the release that ended the session.
                    if (OperatingSystem.IsMacOS())
                        host.ReleaseLeftButtonAfterSystemDrag();
                    completed((int)effect);
                });
    }

    public object Source => _source;

    public object? CompositionTarget => _source.CompositionTarget;

    public IntPtr Handle => _source.Handle;

    /// <summary>Resolves the native OS handle backing this portable host.</summary>
    public bool TryGetNativeHandle(out IntPtr handle)
    {
        handle = IntPtr.Zero;
        if (_host.SilkWindow is not { } silkWindow || silkWindow.Native is not { } native)
        {
            return false;
        }

        if (native.Cocoa is { } cocoa && cocoa != IntPtr.Zero)
        {
            handle = cocoa;
            return true;
        }

        if (native.Win32 is { Item1: var hwnd } && hwnd != IntPtr.Zero)
        {
            handle = hwnd;
            return true;
        }

        if (native.X11 is { Item2: var x11Window } && x11Window != UIntPtr.Zero)
        {
            handle = (IntPtr)x11Window;
            return true;
        }

        return false;
    }

    // The NSView that the window is drawn into. Other systems have no native views to show in a window.
    private nint GetNativeView() =>
        OperatingSystem.IsMacOS() && TryGetNativeHandle(out nint window) ? Platform.AppleWebViewService.GetContentView(window) : 0;

    bool IPortableNativeCaretService.TryUpdate(object owner, in PortableRect clientBounds)
    {
        ThrowIfDisposed();
        NativeWindowHandle window = _host.NativeCaretWindow;
        if (window != _nativeCaretWindow)
        {
            _nativeCaret?.Dispose();
            _nativeCaret = null;
            _nativeCaretWindow = window;
        }
        if (_nativeCaret == null && !NativeWindowCaret.TryCreate(window, out _nativeCaret)) return false;
        if (clientBounds.IsEmpty || clientBounds.Width < 0 || !TryCaretInteger(clientBounds.X, out int x) ||
            !TryCaretInteger(clientBounds.Y, out int y) ||
            !TryCaretInteger(Math.Ceiling(clientBounds.Width), out int width) ||
            !TryCaretInteger(Math.Ceiling(clientBounds.Height), out int height) || height <= 0)
            return false;
        return _nativeCaret!.TryUpdate(owner, x, y, Math.Max(1, width), height);
    }

    void IPortableNativeCaretService.Release(object owner) => _nativeCaret?.Release(owner);

    internal void ReleaseNativeCaret()
    {
        _nativeCaret?.Dispose();
        _nativeCaret = null;
    }

    private static bool TryCaretInteger(double value, out int result)
    {
        result = 0;
        if (!double.IsFinite(value) || value < int.MinValue || value > int.MaxValue) return false;
        result = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return true;
    }

    public object? RootVisual
    {
        get => _source.RootVisual;
        set
        {
            ThrowIfDisposed();
            _source.RootVisual = value;
            SyncHostRootVisual();
        }
    }

    public static bool TryCreate(
        ProGpuWpfWindowHost host,
        out WpfPortablePresentationSourceBridge? bridge)
    {
        return TryCreate(host, 1.0, 1.0, out bridge);
    }

    public static bool TryCreate(
        ProGpuWpfWindowHost host,
        double dpiScaleX,
        double dpiScaleY,
        out WpfPortablePresentationSourceBridge? bridge)
    {
        ArgumentNullException.ThrowIfNull(host);

        IPortablePresentationSourceHost source;
        try
        {
            source = PortablePresentationSourceHost.Create(dpiScaleX, dpiScaleY);
        }
        catch (PlatformNotSupportedException)
        {
            bridge = null;
            return false;
        }

        return TryBind(host, source, ownsSource: true, out bridge);
    }

    public static bool TryBind(
        ProGpuWpfWindowHost host,
        object presentationSource,
        out WpfPortablePresentationSourceBridge? bridge)
    {
        return TryBind(host, presentationSource, ownsSource: false, out bridge);
    }

    public bool TrySetDeviceScale(double dpiScaleX, double dpiScaleY)
    {
        ThrowIfDisposed();
        _source.SetDeviceScale(dpiScaleX, dpiScaleY);
        return true;
    }

    public bool TrySetClientSize(double width, double height)
    {
        ThrowIfDisposed();
        _source.SetClientSize(width, height);
        return true;
    }

    public bool TrySetClientOrigin(double x, double y)
    {
        ThrowIfDisposed();
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return false;
        }

        _source.SetClientOrigin(x, y);
        return true;
    }

    internal PortableDesktopTransform DesktopTransform =>
        _source is IPortableDesktopGeometryHost geometry ? geometry.DesktopTransform : PortableDesktopTransform.Identity;

    internal void SetDesktopTransform(in PortableDesktopTransform transform)
    {
        ThrowIfDisposed();
        if (!transform.IsValid) throw new ArgumentException("Invalid desktop geometry.", nameof(transform));
        if (_source is IPortableDesktopGeometryHost geometry)
            geometry.SetDesktopTransform(transform);
        else if (transform.ScaleX == 1 && transform.ScaleY == 1)
            _source.SetClientOrigin(transform.OriginX, transform.OriginY);
        else
            throw new PlatformNotSupportedException("Scaled desktop coordinates require the typed portable desktop geometry capability.");
    }

    public bool TryDispatchHwndSourceHook(int message, IntPtr wParam, IntPtr lParam, out IntPtr result, out bool handled)
    {
        ThrowIfDisposed();
        return _source.DispatchHwndSourceHook(message, wParam, lParam, out result, out handled);
    }

    public bool SyncHostRootVisual()
    {
        ThrowIfDisposed();

        object? rootVisual = RootVisual;
        if (ReferenceEquals(_host.WpfRootVisual, rootVisual))
        {
            return false;
        }

        _host.WpfRootVisual = rootVisual;
        return true;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        ReleaseNativeCaret();
        if (_source is IPortableNativeCaretHost caretHost && ReferenceEquals(caretHost.NativeCaretService, this))
            caretHost.NativeCaretService = null;
        if (_source is IPortableNativeViewHost viewHost && ReferenceEquals(viewHost.NativeViewProvider?.Target, this))
            viewHost.NativeViewProvider = null;
        if (_source is IPortableDragSourceHost dragHost && ReferenceEquals(dragHost.DragSourceService, this))
            dragHost.DragSourceService = null;

        _source.RenderRequested -= OnSourceRenderRequested;
        _source.CursorRequested -= OnSourceCursorRequested;

        if (_hitTestOverrideHandler != null &&
            ReferenceEquals(_source.HitTestOverride, _hitTestOverrideHandler))
        {
            _source.HitTestOverride = null;
        }

        if (_hitTestAllOverrideHandler != null &&
            ReferenceEquals(_source.HitTestAllOverride, _hitTestAllOverrideHandler))
        {
            _source.HitTestAllOverride = null;
        }

        if (_hitTestAllBufferOverrideHandler != null &&
            ReferenceEquals(_source.HitTestAllBufferOverride, _hitTestAllBufferOverrideHandler))
        {
            _source.HitTestAllBufferOverride = null;
        }

        if (_hitTestBoundsOverrideHandler != null &&
            ReferenceEquals(_source.HitTestBoundsOverride, _hitTestBoundsOverrideHandler))
        {
            _source.HitTestBoundsOverride = null;
        }

        if (_hitTestBoundsBufferOverrideHandler != null &&
            ReferenceEquals(_source.HitTestBoundsBufferOverride, _hitTestBoundsBufferOverrideHandler))
        {
            _source.HitTestBoundsBufferOverride = null;
        }

        if (_hitTestEllipseBoundsOverrideHandler != null &&
            ReferenceEquals(_source.HitTestEllipseBoundsOverride, _hitTestEllipseBoundsOverrideHandler))
        {
            _source.HitTestEllipseBoundsOverride = null;
        }

        if (_hitTestEllipseBoundsBufferOverrideHandler != null &&
            ReferenceEquals(_source.HitTestEllipseBoundsBufferOverride, _hitTestEllipseBoundsBufferOverrideHandler))
        {
            _source.HitTestEllipseBoundsBufferOverride = null;
        }

        object? rootVisual = _source.RootVisual;
        if (ReferenceEquals(_host.WpfRootVisual, rootVisual))
        {
            _host.WpfRootVisual = null;
        }

        if (_ownsSource)
        {
            _source.Dispose();
        }

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private static bool TryBind(
        ProGpuWpfWindowHost host,
        object presentationSource,
        bool ownsSource,
        out WpfPortablePresentationSourceBridge? bridge)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(presentationSource);

        if (presentationSource is not IPortablePresentationSourceHost source)
        {
            bridge = null;
            return false;
        }

        bridge = new WpfPortablePresentationSourceBridge(host, source, ownsSource);
        bridge.SubscribeToSource();
        if (!ProGpuWpfIncrementalScenePages.IsEnabledFor(host.RendererMode))
        {
            // With incremental scene pages the managed compositor builds no GPU hit-test index, and
            // WPF's CPU hit test answers when no override is installed. A native MIL host keeps them.
            bridge.InstallHitTestOverrides();
        }
        bridge.SyncHostRootVisual();
        return true;
    }

    private void SubscribeToSource()
    {
        _source.RenderRequested += OnSourceRenderRequested;
        _source.CursorRequested += OnSourceCursorRequested;
    }

    private void InstallHitTestOverrides()
    {
        _hitTestOverrideHandler = TryHitTestOwner;
        _hitTestAllOverrideHandler = HitTestOwners;
        _hitTestAllBufferOverrideHandler = HitTestOwners;
        _hitTestBoundsOverrideHandler = HitTestBoundsOwners;
        _hitTestBoundsBufferOverrideHandler = HitTestBoundsOwners;
        _hitTestEllipseBoundsOverrideHandler = HitTestEllipseBoundsOwners;
        _hitTestEllipseBoundsBufferOverrideHandler = HitTestEllipseBoundsOwners;

        _source.HitTestOverride = _hitTestOverrideHandler;
        _source.HitTestAllOverride = _hitTestAllOverrideHandler;
        _source.HitTestAllBufferOverride = _hitTestAllBufferOverrideHandler;
        _source.HitTestBoundsOverride = _hitTestBoundsOverrideHandler;
        _source.HitTestBoundsBufferOverride = _hitTestBoundsBufferOverrideHandler;
        _source.HitTestEllipseBoundsOverride = _hitTestEllipseBoundsOverrideHandler;
        _source.HitTestEllipseBoundsBufferOverride = _hitTestEllipseBoundsBufferOverrideHandler;
    }

    private void OnSourceRenderRequested(object? sender, EventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        if (!SyncHostRootVisual())
        {
            _host.RequestRenderAndWakeNativeLoop();
        }
    }

    private void OnSourceCursorRequested(object? sender, EventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        _host.ApplyPortableCursor(ToWpfCursor(_source.RequestedCursorName ?? _source.RequestedCursor?.ToString()));
    }

    private object? TryHitTestOwner(double rootX, double rootY)
    {
        object?[] ownerBuffer = ArrayPool<object?>.Shared.Rent(HitTestOwnerBufferCapacity);
        try
        {
            if (_host.TryHitTestOwners(rootX, rootY, ownerBuffer, out int ownerCount))
            {
                ownerCount = RemoveHitTestCoreRejections(ownerBuffer.AsSpan(0, ownerCount), _source.RootVisual, rootX, rootY);
                ReadOnlySpan<object?> owners = ownerBuffer.AsSpan(0, ownerCount);
                if (TrySelectPointerInputOwner(owners, out object? selectedOwner))
                {
                    TraceHitTestOwners(rootX, rootY, owners, selectedOwner);
                    return selectedOwner;
                }

                object? handledMiss = _host.HasGpuHitTestCache ? Source : null;
                TraceHitTestOwners(rootX, rootY, owners, handledMiss);
                return handledMiss;
            }

            object? fallbackOwner = _host.HasGpuHitTestCache ? Source : null;
            TraceHitTestOwners(rootX, rootY, ReadOnlySpan<object?>.Empty, fallbackOwner, hasOwners: false);
            return fallbackOwner;
        }
        finally
        {
            ArrayPool<object?>.Shared.Return(ownerBuffer, clearArray: true);
        }
    }

    /// <summary>
    /// An owner hit only through its HitTestCore region (see IPortableHitTestCoreSource) is the
    /// outer bound WPF tests; WPF then lets that element's own HitTestCore decide. Ask it the same
    /// question here, so a conditional override is not hit where WPF would pass the point through.
    /// Keeps the descending Z order and compacts the span in place.
    /// </summary>
    internal static int RemoveHitTestCoreRejections(Span<object?> owners, object? rootVisual, double rootX, double rootY)
    {
        if (rootVisual == null)
        {
            return owners.Length;
        }

        int kept = 0;
        for (int i = 0; i < owners.Length; i++)
        {
            object? owner = owners[i];
            // An IPortablePointHitRegionSource region is authoritative and never filtered. For the
            // rest, Accepts is cheap without an override (a cached per-type check returns true), so
            // the region (GetHitTestBounds, a bounds walk) is not recomputed on every pointer move.
            if (owner is IPortableHitTestCoreSource hitTestCoreSource &&
                owner is not IPortablePointHitRegionSource &&
                !hitTestCoreSource.PortableHitTestCoreAccepts(rootVisual, rootX, rootY))
            {
                continue;
            }

            owners[kept++] = owner;
        }

        owners.Slice(kept).Clear();
        return kept;
    }

    internal static bool TrySelectPointerInputOwner(ReadOnlySpan<object?> owners, out object? selectedOwner)
    {
        selectedOwner = null;

        for (int i = 0; i < owners.Length; i++)
        {
            object? owner = owners[i];
            if (owner == null)
            {
                continue;
            }

            if (!TryNormalizePointerInputOwner(owner, out object? normalizedOwner) ||
                normalizedOwner == null)
            {
                continue;
            }

            bool hasMoreSpecificDescendant = false;
            for (int j = 0; j < owners.Length; j++)
            {
                if (j == i || owners[j] == null ||
                    !TryNormalizePointerInputOwner(owners[j]!, out object? otherOwner) ||
                    otherOwner == null ||
                    ReferenceEquals(normalizedOwner, otherOwner))
                {
                    continue;
                }

                if (IsVisualOwnerDescendantOrSelf(otherOwner, normalizedOwner))
                {
                    hasMoreSpecificDescendant = true;
                    break;
                }
            }

            if (hasMoreSpecificDescendant)
            {
                continue;
            }

            // Broad container and pointer-infrastructure primitives may precede a
            // descendant hit. After removing those ancestors, preserve ProGPU's
            // descending Z order so a ComboBox toggle still wins over the editor in
            // its underlying sibling subtree.
            selectedOwner = normalizedOwner;
            return true;
        }

        return false;
    }

    private static bool TryNormalizePointerInputOwner(object owner, out object? normalizedOwner)
    {
        normalizedOwner = null;
        if (IsTransparentPointerOverlay(owner))
        {
            return false;
        }

        object? firstEnabledOwner = null;
        object? current = owner;
        for (int depth = 0; current != null && depth < 128; depth++)
        {
            // An input-disabled or explicitly transparent branch should expose the
            // next lower Z-order hit, not promote an enabled ancestor over it.
            if (IsTransparentPointerOverlay(current) || !IsEnabledInputOwner(current))
            {
                return false;
            }

            firstEnabledOwner ??= current;
            if (IsWindowOwner(current))
            {
                normalizedOwner = firstEnabledOwner;
                return normalizedOwner != null;
            }

            if (!IsPointerInputInfrastructure(current))
            {
                normalizedOwner = current;
                return true;
            }

            current = TryGetVisualParent(current);
        }

        normalizedOwner = firstEnabledOwner;
        return normalizedOwner != null;
    }

    private static bool IsEnabledInputOwner(object owner)
    {
        return owner is not IPortableVisualOwnerHost host || host.IsPortableInputEnabled;
    }

    private static bool IsTransparentPointerOverlay(object owner)
    {
        return owner is IPortableVisualOwnerHost
        {
            PortableVisualOwnerKind: PortableVisualOwnerKind.TransparentPointerOverlay
        };
    }

    private static bool IsPointerInputInfrastructure(object owner)
    {
        return owner is IPortableVisualOwnerHost
        {
            PortableVisualOwnerKind: PortableVisualOwnerKind.PointerInfrastructure
        };
    }

    private static bool IsWindowOwner(object owner)
    {
        return owner is IPortableVisualOwnerHost
        {
            PortableVisualOwnerKind: PortableVisualOwnerKind.Window
        };
    }

    private static object? TryGetVisualParent(object current)
    {
        return current is IPortableVisualOwnerHost host ? host.PortableVisualParent : null;
    }

    private static void TraceHitTestOwners(
        double rootX,
        double rootY,
        ReadOnlySpan<object?> owners,
        object? selectedOwner,
        bool hasOwners = true)
    {
        if (!s_traceHitTest)
        {
            return;
        }

        string ownerList = !hasOwners
            ? "<none>"
            : DescribeHitTestOwners(owners);
        Console.Error.WriteLine(
            $"ProGPU WPF GPU hit-test ({rootX:0.###},{rootY:0.###}) owners=[{ownerList}] selected={DescribeHitTestOwner(selectedOwner)}");
    }

    private static string DescribeHitTestOwners(ReadOnlySpan<object?> owners)
    {
        if (owners.IsEmpty)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (int i = 0; i < owners.Length; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            builder.Append(DescribeHitTestOwner(owners[i]));
        }

        return builder.ToString();
    }

    private static bool IsHitTestTraceEnabled()
    {
        string? value = Environment.GetEnvironmentVariable(TraceHitTestEnvironmentVariable);
        return string.Equals(value, "1", StringComparison.Ordinal) ||
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string DescribeHitTestOwner(object? owner)
    {
        if (owner == null)
        {
            return "<null>";
        }

        if (owner is IPortableVisualOwnerHost)
        {
            return "PortableVisualOwnerHost";
        }

        return owner is string label && !string.IsNullOrEmpty(label)
            ? label
            : "Owner";
    }

    private object?[]? HitTestOwners(double rootX, double rootY)
    {
        object?[] ownerBuffer = ArrayPool<object?>.Shared.Rent(HitTestOwnerBufferCapacity);
        try
        {
            if (!HitTestOwners(rootX, rootY, ownerBuffer, out int ownerCount))
            {
                return _host.HasGpuHitTestCache ? Array.Empty<object>() : null;
            }

            if (ownerCount == 0)
            {
                return Array.Empty<object?>();
            }

            var owners = new object?[ownerCount];
            ownerBuffer.AsSpan(0, ownerCount).CopyTo(owners);
            return owners;
        }
        finally
        {
            ArrayPool<object?>.Shared.Return(ownerBuffer, clearArray: true);
        }
    }

    private bool HitTestOwners(double rootX, double rootY, Span<object?> owners, out int ownerCount)
    {
        if (!_host.TryHitTestOwners(rootX, rootY, owners, out ownerCount))
        {
            ownerCount = 0;
            return _host.HasGpuHitTestCache;
        }

        ownerCount = FilterTransparentPointerOverlays(owners[..ownerCount]);
        // Same rule as the single-owner pointer path (TryHitTestOwner): an owner reached only
        // through its HitTestCore region is reported only when its own HitTestCore accepts.
        ownerCount = RemoveHitTestCoreRejections(owners[..ownerCount], _source.RootVisual, rootX, rootY);
        return true;
    }

    internal static int FilterTransparentPointerOverlays(Span<object?> owners)
    {
        int writeIndex = 0;
        for (int i = 0; i < owners.Length; i++)
        {
            object? owner = owners[i];
            if (owner != null && IsTransparentPointerOverlay(owner))
            {
                continue;
            }

            owners[writeIndex++] = owner;
        }

        for (int i = writeIndex; i < owners.Length; i++)
        {
            owners[i] = null;
        }

        return writeIndex;
    }

    internal static int FilterVisualOwnerSubtree(Span<object?> candidates, object? rootVisual)
    {
        if (rootVisual == null)
        {
            candidates.Clear();
            return 0;
        }

        int writeIndex = 0;
        for (int i = 0; i < candidates.Length; i++)
        {
            object? candidate = candidates[i];
            object? owner = candidate is PortableGeometryHitTestCandidate geometryCandidate
                ? geometryCandidate.VisualHit
                : candidate;
            if (owner == null || !IsVisualOwnerDescendantOrSelf(owner, rootVisual))
            {
                continue;
            }

            candidates[writeIndex++] = candidate;
        }

        for (int i = writeIndex; i < candidates.Length; i++)
        {
            candidates[i] = null;
        }

        return writeIndex;
    }

    private static bool IsVisualOwnerDescendantOrSelf(object owner, object rootVisual)
    {
        object? current = owner;
        for (int depth = 0; current != null && depth < 128; depth++)
        {
            if (ReferenceEquals(current, rootVisual))
            {
                return true;
            }

            current = TryGetVisualParent(current);
        }

        return false;
    }

    private object?[]? HitTestBoundsOwners(double minX, double minY, double maxX, double maxY)
    {
        return HitTestGeometryOwners(minX, minY, maxX, maxY, isEllipse: false);
    }

    private bool HitTestBoundsOwners(double minX, double minY, double maxX, double maxY, Span<object?> candidates, out int candidateCount)
    {
        if (_host.TryQueryHitTestBoundsCandidates(minX, minY, maxX, maxY, candidates, out candidateCount))
        {
            return true;
        }

        candidateCount = 0;
        return _host.HasGpuHitTestCache;
    }

    private object?[]? HitTestEllipseBoundsOwners(double minX, double minY, double maxX, double maxY)
    {
        return HitTestGeometryOwners(minX, minY, maxX, maxY, isEllipse: true);
    }

    private bool HitTestEllipseBoundsOwners(double minX, double minY, double maxX, double maxY, Span<object?> candidates, out int candidateCount)
    {
        if (_host.TryQueryHitTestEllipseCandidates(minX, minY, maxX, maxY, candidates, out candidateCount))
        {
            return true;
        }

        candidateCount = 0;
        return _host.HasGpuHitTestCache;
    }

    private object?[]? HitTestGeometryOwners(double minX, double minY, double maxX, double maxY, bool isEllipse)
    {
        object?[] candidateBuffer = ArrayPool<object?>.Shared.Rent(HitTestOwnerBufferCapacity);
        try
        {
            bool hit = isEllipse
                ? HitTestEllipseBoundsOwners(minX, minY, maxX, maxY, candidateBuffer, out int candidateCount)
                : HitTestBoundsOwners(minX, minY, maxX, maxY, candidateBuffer, out candidateCount);
            if (!hit)
            {
                return null;
            }

            if (candidateCount == 0)
            {
                return Array.Empty<object>();
            }

            var candidates = new object?[candidateCount];
            candidateBuffer.AsSpan(0, candidateCount).CopyTo(candidates);
            return candidates;
        }
        finally
        {
            ArrayPool<object?>.Shared.Return(candidateBuffer, clearArray: true);
        }
    }

    internal static WpfCursor ToWpfCursor(string? cursorName)
    {
        return cursorName switch
        {
            "No" => WpfCursor.No,
            "Arrow" => WpfCursor.Arrow,
            "AppStarting" => WpfCursor.AppStarting,
            "Cross" => WpfCursor.Crosshair,
            "IBeam" => WpfCursor.IBeam,
            "SizeAll" => WpfCursor.SizeAll,
            "SizeNESW" => WpfCursor.SizeNESW,
            "SizeNS" => WpfCursor.SizeNS,
            "SizeNWSE" => WpfCursor.SizeNWSE,
            "SizeWE" => WpfCursor.SizeWE,
            "Wait" => WpfCursor.Wait,
            "Hand" => WpfCursor.Hand,
            _ => WpfCursor.Default
        };
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }
}
