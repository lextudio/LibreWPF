using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using Silk.NET.WebGPU;
using Silk.NET.Core.Contexts;
using Silk.NET.Windowing;
using System.Windows.Media.ProGPU.Composition;
using System.Windows.Media.ProGPU.Composition.Mil;
using MediaDrawingContext = System.Windows.Media.DrawingContext;
using ProGpuContainerVisual = global::ProGPU.Scene.ContainerVisual;
using ProGpuCompositor = global::ProGPU.Scene.Compositor;
using ProGpuDrawingVisual = global::ProGPU.Scene.DrawingVisual;
using ProGpuHitTestDeviceIndex = global::ProGPU.Vector.GpuHitTestDeviceIndex;
using ProGpuHitTestIndex = global::ProGPU.Vector.GpuHitTestIndex;
using ProGpuHitTestResult = global::ProGPU.Vector.GpuHitTestResult;
using ProGpuRenderTargetViewport = global::ProGPU.Scene.RenderTargetViewport;
using ProGpuWgpuContext = global::ProGPU.Backend.WgpuContext;
using DawnGpuContext = global::ProGPU.Backend.Dawn.DawnGpuContext;
using DawnNativeWindowSource = global::ProGPU.Backend.Dawn.DawnNativeWindowSource;

namespace System.Windows.Media.ProGPU;

public unsafe sealed class ProGpuWpfCompositionTarget : IDisposable
{
    private const int HitTestStackResultLimit = 64;

    private readonly WpfVisualTreeRenderer _visualTreeRenderer = new();
    private readonly bool _ownsContext;
    private readonly bool _ownsCompositor;
    private readonly WpfShaderEffectSamplerTextureCache _shaderEffectSamplerTextureCache;
    private readonly WpfBitmapCacheRasterPolicySource _cacheRasterPolicySource;
    internal Func<global::System.Windows.Media.ProGPU.Platform.IWpfMonitorService> CacheRasterMonitors { get; set; } =
        static () => global::System.Windows.Media.ProGPU.Platform.CrossPlatformWpfPlatformServices.Instance.Monitors;
    private IWpfImageSourceAdapter? _frameImageSourceAdapterSource;
    private float _frameHostContentScale = 1f;
    private WpfRetainedVisualReuse? _visualReuse;
    private WpfShaderEffectSamplerImageSourceAdapter? _frameImageSourceAdapter;
    private bool _isDisposed;

    public ProGpuWgpuContext Context { get; }

    /// <summary>
    /// The Dawn device owner when this target was created by
    /// <see cref="CreateForWindowOnDawn"/>; it owns <see cref="Context"/>.
    /// </summary>
    public DawnGpuContext? DawnContext { get; }

    public ProGpuCompositor Compositor { get; }

    public ProGpuContainerVisual SceneRootVisual { get; } = new();

    public ProGpuContainerVisual RetainedWpfVisualRoot { get; } = new();

    public ProGpuContainerVisual PopupRetainedWpfVisualRoot { get; } = new();

    public ProGpuDrawingVisual RootVisual { get; } = new();

    public event EventHandler? RenderInvalidated;

    public IWpfImageSourceAdapter? WpfImageSourceAdapter { get; set; }

    public WpfVisualInvalidationTracker WpfInvalidationTracker { get; } = new();

    // One tracker per overlay root drawn by the overlay ReplayVisualSubtree, so a change inside a popup (a template
    // storyboard, a bound value) is seen by DetectWpfSourceChanges the way a change in the main root is.
    private readonly Dictionary<object, WpfVisualInvalidationTracker> _overlayTrackers = new(ReferenceEqualityComparer.Instance);
    private readonly WpfVisualTreePollGate _visualTreePollGate = new();
    private readonly List<object> _staleOverlayRoots = new();
    private uint _overlayReplayPixelWidth;
    private uint _overlayReplayPixelHeight;
    private double _overlayReplayRootScale = 1.0;
    private WpfVisualReplayResult _overlayReplayLastResult;

    public WpfRetainedVisualBranchMap RetainedVisualBranchMap { get; } = new();

    public WpfGpuHitTestOwnerMap GpuHitTestOwnerMap { get; } = new();

    public long SceneChangeVersion => SceneRootVisual.ChangeVersion;

    public long RetainedWpfChangeVersion => RetainedWpfVisualRoot.ChangeVersion;

    public long FlatDrawingChangeVersion => RootVisual.ChangeVersion;

    public int DirtySourceCount => WpfInvalidationTracker.DirtySourceCount;

    public object? LastDirtySource => WpfInvalidationTracker.LastDirtySource;

    public int RetainedVisualBranchSourceCount => RetainedVisualBranchMap.SourceCount;

    public int RetainedVisualBranchCount => RetainedVisualBranchMap.VisualCount;

    public ProGpuHitTestIndex? LastGpuHitTestIndex => Compositor.LastHitTestIndex;
    public ProGpuHitTestDeviceIndex? LastGpuHitTestDeviceIndex => Compositor.LastHitTestDeviceIndex;

    public int LastRetainedBranchInvalidationCount { get; private set; }

    public int LastRetainedBranchDirtySourceCount { get; private set; }

    public int LastRetainedBranchMappedSourceCount { get; private set; }

    public int LastRetainedBranchUnmappedSourceCount { get; private set; }

    public int LastRetainedBranchSharedWithCleanSourceVisualCount { get; private set; }

    public int LastRetainedBranchReplayTargetConflictCount { get; private set; }

    public bool LastRetainedBranchInvalidationUsedFallback { get; private set; }

    internal WpfViewport3DTextureCache Viewport3DTextureCache { get; }

    internal void GetWpfTextureCacheMemoryDiagnostics(
        out int viewport3DTextureSetCount,
        out ulong viewport3DTextureBytes,
        out int shaderSamplerTextureCount,
        out ulong shaderSamplerTextureBytes)
    {
        Viewport3DTextureCache.GetMemoryDiagnostics(
            out viewport3DTextureSetCount,
            out viewport3DTextureBytes);
        _shaderEffectSamplerTextureCache.GetMemoryDiagnostics(
            out shaderSamplerTextureCount,
            out shaderSamplerTextureBytes);
    }

    public ProGpuWpfCompositionTarget(
        ProGpuWgpuContext context,
        ProGpuCompositor compositor,
        bool ownsContext = false,
        bool ownsCompositor = false)
        : this(context, compositor, dawnContext: null, ownsContext, ownsCompositor)
    {
    }

    private ProGpuWpfCompositionTarget(
        ProGpuWgpuContext context,
        ProGpuCompositor compositor,
        DawnGpuContext? dawnContext,
        bool ownsContext,
        bool ownsCompositor)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        DawnContext = dawnContext;
        Compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
        _ownsContext = ownsContext;
        _ownsCompositor = ownsCompositor;
        Viewport3DTextureCache = new WpfViewport3DTextureCache(Context);
        _cacheRasterPolicySource = new WpfBitmapCacheRasterPolicySource(Context, () => CacheRasterMonitors());
        _shaderEffectSamplerTextureCache = new WpfShaderEffectSamplerTextureCache(
            Context,
            Compositor,
            Viewport3DTextureCache,
            _cacheRasterPolicySource.CaptureFrame);
        WpfInvalidationTracker.Invalidated += OnWpfSourceInvalidated;
        _appliedTextRenderingVersion = ProGpuWpfTextRendering.Apply(Compositor);
        ResetSceneRoot();
    }

    private int _appliedTextRenderingVersion;

    /// <summary>Hands a target whose owner serializes its callers to the calling thread.</summary>
    internal void AdoptCurrentThread() => _cacheRasterPolicySource.AdoptCurrentThread();

    public static ProGpuWpfCompositionTarget CreateHeadless(TextureFormat renderFormat = TextureFormat.Rgba8Unorm)
    {
        var context = new ProGpuWgpuContext();
        context.Initialize(null);

        return new ProGpuWpfCompositionTarget(
            context,
            new ProGpuCompositor(context, renderFormat, ProGpuWpfMultisampling.DefaultOptions),
            ownsContext: true,
            ownsCompositor: true);
    }

    public static ProGpuWpfCompositionTarget CreateForWindow(IWindow window)
    {
        return CreateForWindow(window, sharedDeviceContext: null, compositorOptions: null);
    }

    internal static ProGpuWpfCompositionTarget CreateForWindow(
        IWindow window,
        ProGpuWgpuContext? sharedDeviceContext,
        global::ProGPU.Scene.CompositorOptions? compositorOptions,
        global::ProGPU.Backend.WgpuNativeBackendOptions? nativeBackendOptions = null,
        global::ProGPU.Backend.WgpuDx12CompilerOptions? dx12CompilerOptions = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        var context = CreateDeviceContext(nativeBackendOptions, sharedDeviceContext, dx12CompilerOptions);
        ProGpuCompositor? compositor = null;
        try
        {
            context.IsPacedByOwner = global::ProGPU.Wayland.WaylandPlatform.PacesFrames(window);
            if (sharedDeviceContext == null)
            {
                context.Initialize(window);
            }
            else
            {
                context.InitializeSharedDevice(window, sharedDeviceContext);
            }

            compositor = new ProGpuCompositor(
                context,
                context.SwapChainFormat,
                ProGpuWpfIncrementalScenePages.ApplyTo(compositorOptions) ?? ProGpuWpfMultisampling.DefaultOptions);
            if (ProGpuWpfPartialRedraw.IsEnabled && compositor.Options.PrimarySampleCount == 1)
            {
                // The host configures the surface again before its first frame.
                context.RequestSurfaceCopies();
            }
            return new ProGpuWpfCompositionTarget(
                context, compositor, ownsContext: true, ownsCompositor: true);
        }
        catch
        {
            compositor?.Dispose();
            context.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a window target on a new Dawn device that presents to the
    /// window's own surface. The target owns the device.
    /// </summary>
    internal static ProGpuWpfCompositionTarget CreateForWindowOnDawn(
        IWindow window,
        global::ProGPU.Scene.CompositorOptions? compositorOptions)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window is not INativeWindowSource { Native: { } native })
        {
            throw new NotSupportedException(
                "Dawn presentation requires a window that exposes its native handle.");
        }

        DawnGpuContext? dawn = null;
        ProGpuCompositor? compositor = null;
        try
        {
            using (DawnNativeWindowSource source = CreateDawnWindowSource(native))
            {
                dawn = DawnGpuContext.CreateNativePresentation(source);
                dawn.AttachNativePresentation(
                    source,
                    (uint)Math.Max(1, window.FramebufferSize.X),
                    (uint)Math.Max(1, window.FramebufferSize.Y));
            }

            compositor = new ProGpuCompositor(
                dawn.Context,
                dawn.Context.SwapChainFormat,
                ProGpuWpfIncrementalScenePages.ApplyTo(compositorOptions) ?? ProGpuWpfMultisampling.DefaultOptions);
            return new ProGpuWpfCompositionTarget(
                dawn.Context, compositor, dawn, ownsContext: true, ownsCompositor: true);
        }
        catch
        {
            compositor?.Dispose();
            dawn?.Dispose();
            throw;
        }
    }

    private static DawnNativeWindowSource CreateDawnWindowSource(INativeWindow native)
    {
        if (native.Kind.HasFlag(NativeWindowFlags.Cocoa) && native.Cocoa is { } nsWindow && nsWindow != 0)
        {
            return DawnNativeWindowSource.CreateCocoaWindow(nsWindow);
        }
        if (native.Kind.HasFlag(NativeWindowFlags.Win32) && native.Win32 is { } win32 && win32.Hwnd != 0)
        {
            return DawnNativeWindowSource.CreateWin32(win32.Hwnd);
        }
        if (native.Kind.HasFlag(NativeWindowFlags.Wayland) && native.Wayland is { } wayland && wayland.Surface != 0)
        {
            return DawnNativeWindowSource.CreateWayland(wayland.Display, wayland.Surface);
        }
        if (native.Kind.HasFlag(NativeWindowFlags.X11) && native.X11 is { } x11 && x11.Window != 0)
        {
            return DawnNativeWindowSource.CreateXlib(checked((nint)x11.Window));
        }
        throw new NotSupportedException(
            $"Dawn presentation does not support native window kind {native.Kind}.");
    }

    internal static ProGpuWgpuContext CreateDeviceContext(
        global::ProGPU.Backend.WgpuNativeBackendOptions? requested,
        ProGpuWgpuContext? deviceOwner,
        global::ProGPU.Backend.WgpuDx12CompilerOptions? compiler = null)
    {
        var inherited = requested ?? deviceOwner?.NativeBackendOptions;
        var inheritedCompiler = compiler ?? deviceOwner?.Dx12CompilerOptions;
        if (inheritedCompiler is null)
            return inherited is null
                ? new ProGpuWgpuContext()
                : new ProGpuWgpuContext { NativeBackendOptions = inherited };
        return inherited is null
            ? new ProGpuWgpuContext { Dx12CompilerOptions = inheritedCompiler }
            : new ProGpuWgpuContext
            {
                NativeBackendOptions = inherited,
                Dx12CompilerOptions = inheritedCompiler
            };
    }

    public MediaDrawingContext OpenDrawingContext(uint pixelWidth, uint pixelHeight)
    {
        ThrowIfDisposed();

        return BeginDrawingFrame(pixelWidth, pixelHeight).OpenDrawingContext();
    }

    public ProGpuWpfDrawingFrame BeginDrawingFrame(uint pixelWidth, uint pixelHeight)
    {
        return BeginDrawingFrame(pixelWidth, pixelHeight, clearRetainedWpfVisualRoot: true);
    }

    internal ProGpuWpfDrawingFrame BeginDrawingFrame(
        uint pixelWidth,
        uint pixelHeight,
        bool clearRetainedWpfVisualRoot,
        double retainedRootScale = 1.0)
    {
        return BeginDrawingFrame(
            pixelWidth,
            pixelHeight,
            clearRetainedWpfVisualRoot,
            logicalWidth: 0,
            logicalHeight: 0,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            retainedRootScale);
    }

    internal ProGpuWpfDrawingFrame BeginDrawingFrame(
        uint pixelWidth,
        uint pixelHeight,
        bool clearRetainedWpfVisualRoot,
        uint logicalWidth,
        uint logicalHeight,
        double dpiScaleX,
        double dpiScaleY,
        double retainedRootScale = 1.0)
    {
        ThrowIfDisposed();
        if (clearRetainedWpfVisualRoot)
        {
            _shaderEffectSamplerTextureCache.Clear();
        }

        Viewport3DTextureCache.BeginDrawingFrame();
        return new ProGpuWpfDrawingFrame(
            SceneRootVisual,
            RetainedWpfVisualRoot,
            PopupRetainedWpfVisualRoot,
            RootVisual,
            pixelWidth,
            pixelHeight,
            Context,
            Viewport3DTextureCache,
            clearRetainedWpfVisualRoot,
            RetainedVisualBranchMap,
            logicalWidth,
            logicalHeight,
            dpiScaleX,
            dpiScaleY,
            GpuHitTestOwnerMap,
            retainedRootScale);
    }

    public WpfCompositionDrawingContext OpenCompositionDrawingContext(uint pixelWidth, uint pixelHeight)
    {
        ThrowIfDisposed();
        return BeginDrawingFrame(pixelWidth, pixelHeight).OpenCompositionDrawingContext();
    }

    public WpfCompositionDrawingContext CreateCompositionDrawingContext(MediaDrawingContext drawingContext)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(drawingContext);
        return new WpfCompositionDrawingContext(
            new ProGpuCompositionCommandSink(drawingContext, Context, Viewport3DTextureCache));
    }

    public WpfVisualReplayResult ReplayVisualSubtree(
        object rootVisual,
        uint pixelWidth,
        uint pixelHeight,
        IWpfMilResourceResolver? resources = null,
        IWpfImageSourceAdapter? imageSourceAdapter = null)
        => ReplayVisualSubtree(rootVisual, pixelWidth, pixelHeight, resources, imageSourceAdapter, includePortablePopupRoots: false);

    internal WpfVisualReplayResult ReplayVisualSubtree(
        object rootVisual,
        uint pixelWidth,
        uint pixelHeight,
        IWpfMilResourceResolver? resources,
        IWpfImageSourceAdapter? imageSourceAdapter,
        bool includePortablePopupRoots)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);

        WpfInvalidationTracker.AttachIfChanged(rootVisual);
        ProGpuWpfDrawingFrame drawingFrame = BeginDrawingFrame(pixelWidth, pixelHeight);
        IWpfImageSourceAdapter? activeImageSourceAdapter = CreateFrameImageSourceAdapter(
            imageSourceAdapter ?? WpfImageSourceAdapter, 1f,
            CreateDrawingTargetFrame(drawingFrame));
        using IDisposable? renderDataSinkProviderRegistration = drawingFrame.TryRegisterRenderDataSinkProvider(activeImageSourceAdapter, out IDisposable? registration)
            ? registration
            : null;
        using var sink = drawingFrame.OpenCompositionCommandSink(null);
        return ReplayVisualSubtreeCore(
            rootVisual,
            sink,
            resources,
            activeImageSourceAdapter,
            includePortablePopupRoots: includePortablePopupRoots);
    }

    /// <summary>
    /// Replays <paramref name="rootVisual"/> into the retained scene, as the desktop window host does: only the branches whose
    /// sources changed since the last frame (a new root or size replays it all), then each overlay root above it, in order,
    /// on the frame's popup layer: what a host that shows popups on its own surface (a phone) draws. An overlay is placed at
    /// its X and Y in the frame's logical units and scaled by its Scale.
    /// Each overlay root is tracked for changes until a frame no longer lists it, so <see cref="DetectWpfSourceChanges"/>
    /// reports a change inside a popup as well.
    /// </summary>
    public WpfVisualReplayResult ReplayVisualSubtree(
        object rootVisual,
        uint pixelWidth,
        uint pixelHeight,
        ReadOnlySpan<WpfOverlayRoot> overlays)
    {
        return ReplayVisualSubtree(rootVisual, pixelWidth, pixelHeight, overlays, replayAll: false);
    }

    /// <summary>
    /// As <see cref="ReplayVisualSubtree(object, uint, uint, ReadOnlySpan{WpfOverlayRoot})"/>; <paramref name="replayAll"/>
    /// replays the whole main tree, as a frame with a new root or size does, for content its change tracking does not follow
    /// (a VisualBrush of a visual outside the tree).
    /// </summary>
    public WpfVisualReplayResult ReplayVisualSubtree(
        object rootVisual,
        uint pixelWidth,
        uint pixelHeight,
        ReadOnlySpan<WpfOverlayRoot> overlays,
        bool replayAll)
    {
        return ReplayVisualSubtree(rootVisual, pixelWidth, pixelHeight, rootScale: 1.0, overlays, replayAll);
    }

    /// <summary>
    /// As <see cref="ReplayVisualSubtree(object, uint, uint, ReadOnlySpan{WpfOverlayRoot}, bool)"/>, for a main tree that is laid
    /// out in units of <paramref name="rootScale"/> pixels each, as <see cref="WpfOverlayRoot.Scale"/> is for an overlay: the
    /// device scale of its source, which is not a transform in the tree. The overlays stay in the frame's units.
    /// </summary>
    public WpfVisualReplayResult ReplayVisualSubtree(
        object rootVisual,
        uint pixelWidth,
        uint pixelHeight,
        double rootScale,
        ReadOnlySpan<WpfOverlayRoot> overlays,
        bool replayAll)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);
        if (!double.IsFinite(rootScale) || rootScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rootScale));
        }

        // As the desktop window host does: a clean main tree keeps its retained visuals, a dirty one replays only the
        // branches whose sources changed, and only a new root, a new size or an untargetable change replays it all.
        // The popup layer is rebuilt every frame, so the overlays below are always replayed.
        bool forceFull = replayAll || pixelWidth != _overlayReplayPixelWidth || pixelHeight != _overlayReplayPixelHeight ||
            rootScale != _overlayReplayRootScale;
        bool shouldReplay = forceFull || ShouldReplayVisualSubtree(rootVisual);
        IReadOnlyList<WpfRetainedVisualBranchReplayTarget> dirtyTargets = Array.Empty<WpfRetainedVisualBranchReplayTarget>();
        bool canReplayDirty = shouldReplay && !forceFull &&
            TryPrepareDirtyRetainedVisualBranchReplayTargets(rootVisual, WpfImageSourceAdapter, out dirtyTargets);
        ProGpuWpfDrawingFrame drawingFrame = BeginDrawingFrame(
            pixelWidth, pixelHeight, clearRetainedWpfVisualRoot: shouldReplay && !canReplayDirty, retainedRootScale: rootScale);
        _overlayReplayPixelWidth = pixelWidth;
        _overlayReplayPixelHeight = pixelHeight;
        _overlayReplayRootScale = rootScale;
        IWpfImageSourceAdapter? activeImageSourceAdapter = CreateFrameImageSourceAdapter(
            WpfImageSourceAdapter, 1f,
            CreateDrawingTargetFrame(drawingFrame));
        using IDisposable? renderDataSinkProviderRegistration = drawingFrame.TryRegisterRenderDataSinkProvider(activeImageSourceAdapter, out IDisposable? registration)
            ? registration
            : null;
        WpfVisualReplayResult result;
        if (!shouldReplay)
        {
            result = _overlayReplayLastResult;
        }
        else if (canReplayDirty &&
            TryReplayDirtyRetainedVisualBranches(rootVisual, drawingFrame, dirtyTargets, resources: null,
                activeImageSourceAdapter, out WpfVisualReplayResult branchResult))
        {
            result = branchResult;
        }
        else
        {
            // The retained sink, as the desktop window host and the overlays below use: a flat sink has no visual effect
            // or cache scopes, so an Effect or a BitmapCache on the main surface would be dropped.
            using var sink = new ProGpuRetainedCompositionCommandSink(drawingFrame, Context, Viewport3DTextureCache);
            result = ReplayVisualSubtreeCore(rootVisual, sink, resources: null, activeImageSourceAdapter);
        }

        _overlayReplayLastResult = result;

        _staleOverlayRoots.Clear();
        _staleOverlayRoots.AddRange(_overlayTrackers.Keys);
        foreach (WpfOverlayRoot overlay in overlays)
        {
            if (overlay.RootVisual == null || !double.IsFinite(overlay.Scale) || overlay.Scale <= 0)
            {
                continue;
            }

            _staleOverlayRoots.Remove(overlay.RootVisual);
            if (!_overlayTrackers.TryGetValue(overlay.RootVisual, out WpfVisualInvalidationTracker? tracker))
            {
                tracker = new WpfVisualInvalidationTracker();
                tracker.Invalidated += OnOverlaySourceInvalidated;
                tracker.Attach(overlay.RootVisual);
                _overlayTrackers.Add(overlay.RootVisual, tracker);
            }

            using var sink = new ProGpuRetainedCompositionCommandSink(
                drawingFrame, Context, Viewport3DTextureCache, ProGpuRetainedCompositionLayer.Popup);
            sink.RootVisual.Offset = new Vector2((float)overlay.X, (float)overlay.Y);
            sink.RootVisual.Size = new Vector2((float)Math.Max(0, overlay.Width), (float)Math.Max(0, overlay.Height));
            sink.RootVisual.Transform = Matrix4x4.Identity;
            sink.RootVisual.Scale = new Vector3((float)overlay.Scale, (float)overlay.Scale, 1f);
            sink.RootVisual.RenderTransformOrigin = Vector2.Zero;
            // The overlay root is a popup's own source root: it is drawn, not skipped as a popup nested in the main tree.
            ReplayVisualSubtreeCore(overlay.RootVisual, sink, resources: null, activeImageSourceAdapter,
                trackInvalidationRoot: false, includePortablePopupRoots: true);
            tracker.ConsumeDirty();
        }

        foreach (object staleRoot in _staleOverlayRoots)
        {
            RemoveOverlayTracker(staleRoot);
        }

        _staleOverlayRoots.Clear();

        return result;
    }

    public WpfVisualReplayResult ReplayVisualSubtreeRetained(
        object rootVisual,
        uint pixelWidth,
        uint pixelHeight,
        IWpfMilResourceResolver? resources = null,
        IWpfImageSourceAdapter? imageSourceAdapter = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);

        ProGpuWpfDrawingFrame drawingFrame = BeginDrawingFrame(pixelWidth, pixelHeight);
        IWpfImageSourceAdapter? activeImageSourceAdapter = CreateFrameImageSourceAdapter(
            imageSourceAdapter ?? WpfImageSourceAdapter, 1f,
            CreateDrawingTargetFrame(drawingFrame));
        using IDisposable? renderDataSinkProviderRegistration = drawingFrame.TryRegisterRenderDataSinkProvider(activeImageSourceAdapter, out IDisposable? registration)
            ? registration
            : null;
        using var sink = new ProGpuRetainedCompositionCommandSink(
            drawingFrame,
            Context,
            Viewport3DTextureCache);
        return ReplayVisualSubtreeCore(
            rootVisual,
            sink,
            resources,
            activeImageSourceAdapter);
    }

    public WpfVisualReplayResult ReplayVisualSubtree(
        object rootVisual,
        IWpfCompositionCommandSink sink,
        IWpfMilResourceResolver? resources = null,
        IWpfImageSourceAdapter? imageSourceAdapter = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);
        ArgumentNullException.ThrowIfNull(sink);

        return ReplayVisualSubtreeCore(
            rootVisual,
            sink,
            resources,
            CreateFrameImageSourceAdapter(imageSourceAdapter ?? WpfImageSourceAdapter));
    }

    internal WpfVisualReplayResult ReplayVisualSubtreeUntracked(
        object rootVisual,
        IWpfCompositionCommandSink sink,
        IWpfMilResourceResolver? resources = null,
        IWpfImageSourceAdapter? imageSourceAdapter = null,
        bool includePortablePopupRoots = false)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);
        ArgumentNullException.ThrowIfNull(sink);

        return ReplayVisualSubtreeCore(
            rootVisual,
            sink,
            resources,
            CreateFrameImageSourceAdapter(imageSourceAdapter ?? WpfImageSourceAdapter),
            trackInvalidationRoot: false,
            includePortablePopupRoots);
    }

    internal WpfVisualReplayResult ReplayVisualSubtreeTracked(
        object rootVisual,
        IWpfCompositionCommandSink sink,
        IWpfMilResourceResolver? resources,
        IWpfImageSourceAdapter? imageSourceAdapter,
        bool includePortablePopupRoots)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);
        ArgumentNullException.ThrowIfNull(sink);

        return ReplayVisualSubtreeCore(
            rootVisual,
            sink,
            resources,
            CreateFrameImageSourceAdapter(imageSourceAdapter ?? WpfImageSourceAdapter),
            trackInvalidationRoot: true,
            includePortablePopupRoots);
    }

    public void Render(uint pixelWidth, uint pixelHeight, TextureView* targetView)
    {
        ThrowIfDisposed();

        if (targetView == null)
        {
            throw new ArgumentNullException(nameof(targetView));
        }

        pixelWidth = Math.Max(1, pixelWidth);
        pixelHeight = Math.Max(1, pixelHeight);
        var logicalWidth = ResolveLogicalRenderDimension(SceneRootVisual.Size.X, RootVisual.Size.X, RetainedWpfVisualRoot.Size.X, pixelWidth);
        var logicalHeight = ResolveLogicalRenderDimension(SceneRootVisual.Size.Y, RootVisual.Size.Y, RetainedWpfVisualRoot.Size.Y, pixelHeight);
        var dpiScaleX = pixelWidth / (double)logicalWidth;
        var dpiScaleY = pixelHeight / (double)logicalHeight;
        var dpiScale = (float)((dpiScaleX + dpiScaleY) / 2.0);

        Render(logicalWidth, logicalHeight, pixelWidth, pixelHeight, dpiScale, targetView);
    }

    public void Render(
        uint logicalWidth,
        uint logicalHeight,
        uint pixelWidth,
        uint pixelHeight,
        float dpiScale,
        TextureView* targetView)
    {
        Render(
            logicalWidth,
            logicalHeight,
            pixelWidth,
            pixelHeight,
            ProGpuRenderTargetViewport.Full(pixelWidth, pixelHeight),
            dpiScale,
            targetView);
    }

    public void Render(
        uint logicalWidth,
        uint logicalHeight,
        uint pixelWidth,
        uint pixelHeight,
        ProGpuRenderTargetViewport renderTargetViewport,
        float dpiScale,
        TextureView* targetView)
    {
        ThrowIfDisposed();

        if (targetView == null)
        {
            throw new ArgumentNullException(nameof(targetView));
        }

        logicalWidth = Math.Max(1, logicalWidth);
        logicalHeight = Math.Max(1, logicalHeight);
        pixelWidth = Math.Max(1, pixelWidth);
        pixelHeight = Math.Max(1, pixelHeight);
        var sourceTargetFrame = new WpfShaderEffectTargetFrame(logicalWidth, logicalHeight,
            pixelWidth, pixelHeight, renderTargetViewport);
        // Source replay can precede rendering in explicit target callers. Never
        // use secondary textures captured for a different receiving target.
        if (_frameImageSourceAdapter?.TargetFrame != sourceTargetFrame &&
            !_shaderEffectSamplerTextureCache.HasSourceTargetFrame(sourceTargetFrame))
            throw new InvalidOperationException("Source shader samplers must be replayed for the actual receiving target before rendering.");
        SceneRootVisual.Size = new Vector2(logicalWidth, logicalHeight);
        RetainedWpfVisualRoot.Size = new Vector2(logicalWidth, logicalHeight);
        PopupRetainedWpfVisualRoot.Size = new Vector2(logicalWidth, logicalHeight);
        RootVisual.Size = new Vector2(logicalWidth, logicalHeight);

        // A run-time policy change clears the glyph cache between frames; the
        // atlas generation change makes the compositor rebuild retained text.
        if (_appliedTextRenderingVersion != ProGpuWpfTextRendering.Version)
            _appliedTextRenderingVersion = ProGpuWpfTextRendering.Apply(Compositor);

        using var stage = WpfCompositionEventSource.Begin(WpfCompositionEventSource.Stage.Render, this);
        Compositor.RenderScene(
            SceneRootVisual,
            logicalWidth,
            logicalHeight,
            pixelWidth,
            pixelHeight,
            renderTargetViewport,
            dpiScale,
            targetView);
    }

    // The last frame of the window, when only what changed is drawn into it (ProGpuWpfPartialRedraw).
    private GpuTexture? _keptFrame;

    /// <summary>
    /// Renders the frame a window presents. With <paramref name="keepFrame"/> the frame is drawn over the last one, only
    /// where it differs, and copied to the surface texture, which must accept copies and have the size in pixels.
    /// </summary>
    internal void RenderForPresentation(
        uint logicalWidth,
        uint logicalHeight,
        uint pixelWidth,
        uint pixelHeight,
        ProGpuRenderTargetViewport renderTargetViewport,
        float dpiScale,
        Texture* surfaceTexture,
        TextureView* surfaceView,
        bool keepFrame)
    {
        ThrowIfDisposed();
        if (!keepFrame)
        {
            _keptFrame?.Dispose();
            _keptFrame = null;
            Render(logicalWidth, logicalHeight, pixelWidth, pixelHeight, renderTargetViewport, dpiScale, surfaceView);
            return;
        }

        if (_keptFrame is null || _keptFrame.Width != pixelWidth || _keptFrame.Height != pixelHeight ||
            _keptFrame.Format != Compositor.RenderFormat)
        {
            _keptFrame?.Dispose();
            _keptFrame = null;
            _keptFrame = new GpuTexture(
                Context,
                pixelWidth,
                pixelHeight,
                Compositor.RenderFormat,
                TextureUsage.RenderAttachment | TextureUsage.CopySrc,
                "Last window frame",
                alphaMode: GpuTextureAlphaMode.Premultiplied);
            Compositor.ForgetChangedArea();
        }

        // While everything changes, frame after frame, nothing is compared and the copy would be for nothing.
        bool direct = Compositor.IsRestingFromChangedArea;
        Compositor.DrawChangedAreaOnly = true;
        try
        {
            Render(logicalWidth, logicalHeight, pixelWidth, pixelHeight, renderTargetViewport, dpiScale,
                direct ? surfaceView : _keptFrame.ViewPtr);
        }
        finally
        {
            // A capture or a bitmap drawn by the same compositor has another target.
            Compositor.DrawChangedAreaOnly = false;
        }
        if (!direct)
        {
            CopyToSurface(_keptFrame, surfaceTexture);
        }
    }

    private void CopyToSurface(GpuTexture frame, Texture* surfaceTexture)
    {
        var encoderDescriptor = new CommandEncoderDescriptor();
        CommandEncoder* encoder = Context.Api.DeviceCreateCommandEncoder(Context.Device, &encoderDescriptor);
        var source = new ImageCopyTexture { Texture = frame.TexturePtr, Aspect = TextureAspect.All };
        var destination = new ImageCopyTexture { Texture = surfaceTexture, Aspect = TextureAspect.All };
        var size = new Extent3D { Width = frame.Width, Height = frame.Height, DepthOrArrayLayers = 1 };
        Context.Api.CommandEncoderCopyTextureToTexture(encoder, &source, &destination, &size);
        var commandsDescriptor = new CommandBufferDescriptor();
        CommandBuffer* commands = Context.Api.CommandEncoderFinish(encoder, &commandsDescriptor);
        Context.Submit(1, &commands);
        Context.Api.CommandBufferRelease(commands);
        Context.Api.CommandEncoderRelease(encoder);
    }

    public bool TryHitTestPoint(Vector2 logicalPoint, out ProGpuHitTestResult result)
    {
        ThrowIfDisposed();
        return Compositor.TryHitTestPoint(logicalPoint, out result);
    }

    public bool TryHitTestOwner(Vector2 logicalPoint, out object? owner, out ProGpuHitTestResult result)
    {
        ThrowIfDisposed();
        Span<ProGpuHitTestResult> results = stackalloc ProGpuHitTestResult[1];
        if (!Compositor.TryHitTestPointAll(logicalPoint, results, out int hitCount, out var summary))
        {
            owner = null;
            result = default;
            return false;
        }

        if (TryResolveFirstHitTestOwner(results, hitCount, out owner, out result))
        {
            return true;
        }

        if (ShouldRetryHitTestOwnerResolution(
                resolvedCount: 0,
                requestedCount: 1,
                hitCount,
                summary,
                resultCapacity: 1))
        {
            int expandedCapacity = GetExpandedHitTestResultCapacity(summary, currentCapacity: 1);
            ProGpuHitTestResult[]? rentedExpandedResults = null;
            try
            {
                Span<ProGpuHitTestResult> expandedResults = RentHitTestResults(expandedCapacity, out rentedExpandedResults);
                if (Compositor.TryHitTestPointAll(logicalPoint, expandedResults, out int expandedHitCount, out var expandedSummary))
                {
                    if (TryResolveFirstHitTestOwner(expandedResults, expandedHitCount, out owner, out result))
                    {
                        return true;
                    }

                    summary = expandedSummary;
                }
            }
            finally
            {
                ReturnHitTestResults(rentedExpandedResults);
            }
        }

        owner = null;
        result = summary;
        return false;
    }

    public bool TryHitTestOwners(
        Vector2 logicalPoint,
        Span<object?> owners,
        out int ownerCount,
        out ProGpuHitTestResult summary)
    {
        ThrowIfDisposed();
        ownerCount = 0;
        summary = default;
        if (owners.IsEmpty)
        {
            return false;
        }

        int resultCapacity = GetHitTestResultCapacity(owners.Length);
        ProGpuHitTestResult[]? rentedResults = null;
        Span<ProGpuHitTestResult> results = resultCapacity <= HitTestStackResultLimit
            ? stackalloc ProGpuHitTestResult[resultCapacity]
            : RentHitTestResults(resultCapacity, out rentedResults);
        try
        {
            if (!Compositor.TryHitTestPointAll(logicalPoint, results, out int hitCount, out summary))
            {
                return false;
            }

            ownerCount = CopyHitTestOwners(results, hitCount, owners);
            if (ShouldRetryHitTestOwnerResolution(ownerCount, owners.Length, hitCount, summary, resultCapacity))
            {
                int expandedCapacity = GetExpandedHitTestResultCapacity(summary, resultCapacity);
                if (expandedCapacity > resultCapacity)
                {
                    ProGpuHitTestResult[]? rentedExpandedResults = null;
                    try
                    {
                        Span<ProGpuHitTestResult> expandedResults = RentHitTestResults(expandedCapacity, out rentedExpandedResults);
                        if (Compositor.TryHitTestPointAll(logicalPoint, expandedResults, out int expandedHitCount, out var expandedSummary))
                        {
                            ownerCount = CopyHitTestOwners(expandedResults, expandedHitCount, owners);
                            summary = expandedSummary;
                        }
                    }
                    finally
                    {
                        ReturnHitTestResults(rentedExpandedResults);
                    }
                }
            }

            return true;
        }
        finally
        {
            ReturnHitTestResults(rentedResults);
        }
    }

    public bool TryQueryHitTestBoundsOwners(
        Vector2 logicalMin,
        Vector2 logicalMax,
        Span<object?> owners,
        out int ownerCount,
        out ProGpuHitTestResult summary)
    {
        ThrowIfDisposed();
        ownerCount = 0;
        summary = default;
        if (owners.IsEmpty)
        {
            return false;
        }

        int resultCapacity = GetHitTestResultCapacity(owners.Length);
        ProGpuHitTestResult[]? rentedResults = null;
        Span<ProGpuHitTestResult> results = resultCapacity <= HitTestStackResultLimit
            ? stackalloc ProGpuHitTestResult[resultCapacity]
            : RentHitTestResults(resultCapacity, out rentedResults);
        try
        {
            if (!Compositor.TryQueryHitTestBoundsAll(logicalMin, logicalMax, results, out int hitCount, out summary))
            {
                return false;
            }

            ownerCount = CopyHitTestOwners(results, hitCount, owners);
            if (ShouldRetryHitTestOwnerResolution(ownerCount, owners.Length, hitCount, summary, resultCapacity))
            {
                int expandedCapacity = GetExpandedHitTestResultCapacity(summary, resultCapacity);
                if (expandedCapacity > resultCapacity)
                {
                    ProGpuHitTestResult[]? rentedExpandedResults = null;
                    try
                    {
                        Span<ProGpuHitTestResult> expandedResults = RentHitTestResults(expandedCapacity, out rentedExpandedResults);
                        if (Compositor.TryQueryHitTestBoundsAll(logicalMin, logicalMax, expandedResults, out int expandedHitCount, out var expandedSummary))
                        {
                            ownerCount = CopyHitTestOwners(expandedResults, expandedHitCount, owners);
                            summary = expandedSummary;
                        }
                    }
                    finally
                    {
                        ReturnHitTestResults(rentedExpandedResults);
                    }
                }
            }

            return true;
        }
        finally
        {
            ReturnHitTestResults(rentedResults);
        }
    }

    public bool TryQueryHitTestBoundsCandidates(
        Vector2 logicalMin,
        Vector2 logicalMax,
        Span<object?> candidates,
        out int candidateCount,
        out ProGpuHitTestResult summary)
    {
        ThrowIfDisposed();
        candidateCount = 0;
        summary = default;
        if (candidates.IsEmpty)
        {
            return false;
        }

        int resultCapacity = GetHitTestResultCapacity(candidates.Length);
        ProGpuHitTestResult[]? rentedResults = null;
        Span<ProGpuHitTestResult> results = resultCapacity <= HitTestStackResultLimit
            ? stackalloc ProGpuHitTestResult[resultCapacity]
            : RentHitTestResults(resultCapacity, out rentedResults);
        try
        {
            if (!Compositor.TryQueryHitTestBoundsAll(logicalMin, logicalMax, results, out int hitCount, out summary))
            {
                return false;
            }

            candidateCount = CopyGeometryHitTestCandidates(results, hitCount, candidates);
            if (ShouldRetryHitTestOwnerResolution(candidateCount, candidates.Length, hitCount, summary, resultCapacity))
            {
                int expandedCapacity = GetExpandedHitTestResultCapacity(summary, resultCapacity);
                if (expandedCapacity > resultCapacity)
                {
                    ProGpuHitTestResult[]? rentedExpandedResults = null;
                    try
                    {
                        Span<ProGpuHitTestResult> expandedResults = RentHitTestResults(expandedCapacity, out rentedExpandedResults);
                        if (Compositor.TryQueryHitTestBoundsAll(logicalMin, logicalMax, expandedResults, out int expandedHitCount, out var expandedSummary))
                        {
                            candidateCount = CopyGeometryHitTestCandidates(expandedResults, expandedHitCount, candidates);
                            summary = expandedSummary;
                        }
                    }
                    finally
                    {
                        ReturnHitTestResults(rentedExpandedResults);
                    }
                }
            }

            return true;
        }
        finally
        {
            ReturnHitTestResults(rentedResults);
        }
    }

    public bool TryQueryHitTestEllipseCandidates(
        Vector2 logicalMin,
        Vector2 logicalMax,
        Span<object?> candidates,
        out int candidateCount,
        out ProGpuHitTestResult summary)
    {
        ThrowIfDisposed();
        candidateCount = 0;
        summary = default;
        if (candidates.IsEmpty)
        {
            return false;
        }

        int resultCapacity = GetHitTestResultCapacity(candidates.Length);
        ProGpuHitTestResult[]? rentedResults = null;
        Span<ProGpuHitTestResult> results = resultCapacity <= HitTestStackResultLimit
            ? stackalloc ProGpuHitTestResult[resultCapacity]
            : RentHitTestResults(resultCapacity, out rentedResults);
        try
        {
            if (!Compositor.TryQueryHitTestEllipseAll(logicalMin, logicalMax, results, out int hitCount, out summary))
            {
                return false;
            }

            candidateCount = CopyGeometryHitTestCandidates(results, hitCount, candidates);
            if (ShouldRetryHitTestOwnerResolution(candidateCount, candidates.Length, hitCount, summary, resultCapacity))
            {
                int expandedCapacity = GetExpandedHitTestResultCapacity(summary, resultCapacity);
                if (expandedCapacity > resultCapacity)
                {
                    ProGpuHitTestResult[]? rentedExpandedResults = null;
                    try
                    {
                        Span<ProGpuHitTestResult> expandedResults = RentHitTestResults(expandedCapacity, out rentedExpandedResults);
                        if (Compositor.TryQueryHitTestEllipseAll(logicalMin, logicalMax, expandedResults, out int expandedHitCount, out var expandedSummary))
                        {
                            candidateCount = CopyGeometryHitTestCandidates(expandedResults, expandedHitCount, candidates);
                            summary = expandedSummary;
                        }
                    }
                    finally
                    {
                        ReturnHitTestResults(rentedExpandedResults);
                    }
                }
            }

            return true;
        }
        finally
        {
            ReturnHitTestResults(rentedResults);
        }
    }

    private int CopyHitTestOwners(
        ReadOnlySpan<ProGpuHitTestResult> results,
        int hitCount,
        Span<object?> owners)
    {
        int ownerCount = 0;
        int resultCount = Math.Min(hitCount, results.Length);
        for (int i = 0; i < resultCount && ownerCount < owners.Length; i++)
        {
            if (GpuHitTestOwnerMap.TryGetOwner(results[i].Id, out object? owner) &&
                owner != null &&
                CanBePointerTarget(owner))
            {
                owners[ownerCount++] = owner;
            }
        }

        return ownerCount;
    }

    /// <summary>
    /// IsHitTestVisible=false means the pointer passes straight through in WPF, so such an element
    /// can never be a pointer target. Callers receive owners in a FIXED-SIZE span (64), and the
    /// span is filled in descending Z order, so letting these through does more than add noise: a
    /// stack of purely decorative visuals starves the buffer and every real target behind them is
    /// truncated away, leaving the point with no resolvable target at all. Measured on
    /// OpenDevelop's Uno XAML designer, whose gridline overlay (a Canvas with
    /// IsHitTestVisible=false holding one Line per grid cell) put 61 Lines on top of the design
    /// surface: the owner list came back as exactly 64 entries - 61 Lines plus 3 adorner/auto-hide
    /// visuals - with the entire workbench chain, the design surface control included, cut off, so
    /// no click on the design surface was ever delivered.
    ///
    /// Only IsHitTestVisible is checked, deliberately. IsEnabled and IsVisible are NOT: a disabled
    /// element is still hit-testable in WPF and must keep swallowing input rather than letting it
    /// through to whatever is behind it, and the caller's own normalization already decides what a
    /// disabled hit means (see WpfPortablePresentationSourceBridge.TryNormalizePointerInputOwner).
    /// </summary>
    private static bool CanBePointerTarget(object owner)
    {
        return owner switch
        {
            System.Windows.IPortableVisualOwnerHost host => host.IsPortableHitTestVisible,
            _ => true,
        };
    }

    private bool TryResolveFirstHitTestOwner(
        ReadOnlySpan<ProGpuHitTestResult> results,
        int hitCount,
        out object? owner,
        out ProGpuHitTestResult result)
    {
        int resultCount = Math.Min(hitCount, results.Length);
        for (int i = 0; i < resultCount; i++)
        {
            if (GpuHitTestOwnerMap.TryGetOwner(results[i].Id, out owner) &&
                owner != null)
            {
                result = results[i];
                return true;
            }
        }

        owner = null;
        result = default;
        return false;
    }

    private int CopyGeometryHitTestCandidates(
        ReadOnlySpan<ProGpuHitTestResult> results,
        int hitCount,
        Span<object?> candidates)
    {
        int candidateCount = 0;
        int resultCount = Math.Min(hitCount, results.Length);
        for (int i = 0; i < resultCount && candidateCount < candidates.Length; i++)
        {
            if (GpuHitTestOwnerMap.TryGetOwner(results[i].Id, out object? owner) &&
                owner != null)
            {
                candidates[candidateCount++] = new PortableGeometryHitTestCandidate(
                    owner,
                    results[i].IntersectionDetail);
            }
        }

        return candidateCount;
    }

    private static int GetHitTestResultCapacity(int requestedCount)
    {
        return Math.Min(Math.Max(requestedCount, 1), ProGpuHitTestDeviceIndex.MaxHitResultCount);
    }

    private static int GetExpandedHitTestResultCapacity(ProGpuHitTestResult summary, int currentCapacity)
    {
        uint boundedHitCount = Math.Min(summary.Hit, (uint)ProGpuHitTestDeviceIndex.MaxHitResultCount);
        return boundedHitCount > (uint)currentCapacity
            ? (int)boundedHitCount
            : currentCapacity;
    }

    private static bool ShouldRetryHitTestOwnerResolution(
        int resolvedCount,
        int requestedCount,
        int hitCount,
        ProGpuHitTestResult summary,
        int resultCapacity)
    {
        return resolvedCount < requestedCount &&
            summary.Hit > (uint)hitCount &&
            resultCapacity < ProGpuHitTestDeviceIndex.MaxHitResultCount;
    }

    private static Span<ProGpuHitTestResult> RentHitTestResults(
        int resultCapacity,
        out ProGpuHitTestResult[] rentedResults)
    {
        rentedResults = ArrayPool<ProGpuHitTestResult>.Shared.Rent(resultCapacity);
        return rentedResults.AsSpan(0, resultCapacity);
    }

    private static void ReturnHitTestResults(ProGpuHitTestResult[]? rentedResults)
    {
        if (rentedResults != null)
        {
            ArrayPool<ProGpuHitTestResult>.Shared.Return(rentedResults);
        }
    }

    private static uint ResolveLogicalRenderDimension(
        float sceneRootDimension,
        float flatRootDimension,
        float retainedRootDimension,
        uint pixelDimension)
    {
        if (TryUseLogicalRenderDimension(sceneRootDimension, pixelDimension, out var logicalDimension) ||
            TryUseLogicalRenderDimension(flatRootDimension, pixelDimension, out logicalDimension) ||
            TryUseLogicalRenderDimension(retainedRootDimension, pixelDimension, out logicalDimension))
        {
            return logicalDimension;
        }

        return Math.Max(1u, pixelDimension);
    }

    private static bool TryUseLogicalRenderDimension(float dimension, uint pixelDimension, out uint logicalDimension)
    {
        logicalDimension = 0;
        if (!float.IsFinite(dimension) || dimension <= 0f)
        {
            return false;
        }

        logicalDimension = Math.Max(1u, (uint)MathF.Round(dimension, MidpointRounding.AwayFromZero));
        return logicalDimension <= Math.Max(1u, pixelDimension);
    }

    public bool DetectWpfSourceChanges()
    {
        ThrowIfDisposed();
        using var stage = WpfCompositionEventSource.Begin(WpfCompositionEventSource.Stage.Precompute, this);
        bool stamped = WpfInvalidationTracker.Root is global::ProGPU.Wpf.Interop.IPortableVisualChangeStampSource;
        bool dirty = WpfInvalidationTracker.IsDirty;
        foreach (WpfVisualInvalidationTracker tracker in _overlayTrackers.Values)
        {
            stamped &= tracker.Root is global::ProGPU.Wpf.Interop.IPortableVisualChangeStampSource;
            dirty |= tracker.IsDirty;
        }

        // A root that carries no change stamps is not covered by the count either: read it every time.
        WpfVisualTreePoll poll = stamped
            ? _visualTreePollGate.Next(dirty, global::ProGPU.Wpf.Interop.PortableVisualTreeVersion.Current)
            : WpfVisualTreePoll.WholeTree;
        if (poll == WpfVisualTreePoll.None)
        {
            return false;
        }

        bool changedSubtreesOnly = poll == WpfVisualTreePoll.ChangedSubtrees;
        bool changed = WpfInvalidationTracker.DetectVersionChanges(changedSubtreesOnly);
        foreach (WpfVisualInvalidationTracker tracker in _overlayTrackers.Values)
        {
            changed |= tracker.DetectVersionChanges(changedSubtreesOnly);
        }

        return changed;
    }

    private void OnOverlaySourceInvalidated(object? sender, EventArgs e)
    {
        RootVisual.Invalidate();
        RenderInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveOverlayTracker(object root)
    {
        if (_overlayTrackers.Remove(root, out WpfVisualInvalidationTracker? tracker))
        {
            tracker.Invalidated -= OnOverlaySourceInvalidated;
            tracker.Dispose();
        }
    }

    public bool ShouldReplayVisualSubtree(object rootVisual)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);

        return !ReferenceEquals(WpfInvalidationTracker.Root, rootVisual) ||
               WpfInvalidationTracker.IsDirty;
    }

    internal bool TryPrepareDirtyRetainedVisualBranchReplayTargets(
        object rootVisual,
        IWpfImageSourceAdapter? imageSourceAdapter,
        out IReadOnlyList<WpfRetainedVisualBranchReplayTarget> targets)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);

        if (!ReferenceEquals(WpfInvalidationTracker.Root, rootVisual) ||
            !WpfInvalidationTracker.IsDirty ||
            LastRetainedBranchDirtySourceCount == 0 ||
            LastRetainedBranchInvalidationUsedFallback)
        {
            targets = Array.Empty<WpfRetainedVisualBranchReplayTarget>();
            return false;
        }

        return TryGetDirtyRetainedVisualBranchReplayTargets(imageSourceAdapter, out targets);
    }

    internal bool TryReplayDirtyRetainedVisualBranches(
        object rootVisual,
        ProGpuWpfDrawingFrame drawingFrame,
        IReadOnlyList<WpfRetainedVisualBranchReplayTarget> targets,
        IWpfMilResourceResolver? resources,
        IWpfImageSourceAdapter? imageSourceAdapter,
        out WpfVisualReplayResult result)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(rootVisual);
        ArgumentNullException.ThrowIfNull(drawingFrame);

        result = default;
        if (!ReferenceEquals(WpfInvalidationTracker.Root, rootVisual) ||
            !WpfInvalidationTracker.IsDirty ||
            LastRetainedBranchDirtySourceCount == 0 ||
            LastRetainedBranchInvalidationUsedFallback ||
            targets.Count == 0)
        {
            return false;
        }

        using var currentContext = ProGpuWgpuContext.PushCurrent(Context);
        using var stage = WpfCompositionEventSource.Begin(WpfCompositionEventSource.Stage.ProcessQueue, this);
        IWpfImageSourceAdapter? activeImageSourceAdapter = imageSourceAdapter ?? WpfImageSourceAdapter;
        var replayResult = default(WpfVisualReplayResult);
        Viewport3DTextureCache.BeginFrame();
        _visualReuse ??= new WpfRetainedVisualReuse(RetainedVisualBranchMap);
        _visualReuse.Begin(WpfInvalidationTracker.DirtySourceSet, rootVisual);

        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                var branchVisual = (ProGpuRetainedDrawingVisual)target.Visual;
                _visualReuse.Detach(branchVisual);
                ResetRetainedDrawingVisualBranch(branchVisual, drawingFrame.LogicalWidth, drawingFrame.LogicalHeight);

                using var sink = new ProGpuRetainedCompositionCommandSink(
                    drawingFrame,
                    branchVisual,
                    Context,
                    Viewport3DTextureCache,
                    _visualReuse);
                if (!_visualTreeRenderer.TryReplaySubtreeIntoCurrentRetainedVisual(
                    target.Source,
                    sink,
                    resources,
                    activeImageSourceAdapter,
                    out var branchReplayResult))
                {
                    RetainedWpfVisualRoot.ClearChildren();
                    RetainedVisualBranchMap.Clear();
                    return false;
                }

                replayResult = AddReplayResults(replayResult, branchReplayResult);
            }

            // What changed may now overlap in a half transparent group around it, or no longer.
            for (var i = 0; i < targets.Count; i++)
            {
                for (var visual = targets[i].Visual; visual != null; visual = visual.Parent)
                {
                    (visual as ProGpuRetainedDrawingVisual)?.UpdateOpacityGroup(drawingFrame.DpiScaleX);
                }
            }

            WpfInvalidationTracker.ConsumeDirty();
            RootVisual.Invalidate();
            result = replayResult;
            return true;
        }
        finally
        {
            _visualReuse.End();
            Viewport3DTextureCache.EndFrame(RetainedVisualBranchMap, isPartial: true);
        }
    }

    public void Clear()
    {
        ThrowIfDisposed();
        RootVisual.Context.Clear();
        RetainedWpfVisualRoot.ClearChildren();
        PopupRetainedWpfVisualRoot.ClearChildren();
        RetainedVisualBranchMap.Clear();
        ResetSceneRoot();
        Viewport3DTextureCache.Clear();
        _shaderEffectSamplerTextureCache.Clear();
        SceneRootVisual.Invalidate();
        RootVisual.Invalidate();
        WpfInvalidationTracker.MarkDirty();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        WpfInvalidationTracker.Invalidated -= OnWpfSourceInvalidated;
        WpfInvalidationTracker.Dispose();
        foreach (object overlayRoot in new List<object>(_overlayTrackers.Keys))
        {
            RemoveOverlayTracker(overlayRoot);
        }
        RenderInvalidated = null;
        WpfImageSourceAdapter = null;
        _frameImageSourceAdapter = null;
        _frameImageSourceAdapterSource = null;

        RootVisual.Context.Clear();
        RetainedWpfVisualRoot.ClearChildren();
        PopupRetainedWpfVisualRoot.ClearChildren();
        SceneRootVisual.ClearChildren();
        RetainedVisualBranchMap.Clear();
        GpuHitTestOwnerMap.Clear();

        Viewport3DTextureCache.Dispose();
        _shaderEffectSamplerTextureCache.Dispose();
        _keptFrame?.Dispose();
        _keptFrame = null;

        if (_ownsCompositor)
        {
            Compositor.Dispose();
        }

        if (DawnContext != null)
        {
            DawnContext.Dispose();
        }
        else if (_ownsContext)
        {
            Context.Dispose();
        }

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void OnWpfSourceInvalidated(object? sender, EventArgs e)
    {
        InvalidateRetainedWpfBranchesForDirtySources();
        RootVisual.Invalidate();
        RenderInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void InvalidateRetainedWpfBranchesForDirtySources()
    {
        var result = RetainedVisualBranchMap.InvalidateVisualsForReferenceSources(
            WpfInvalidationTracker.DirtySourceSet,
            WpfInvalidationTracker.LastDirtySource);
        LastRetainedBranchInvalidationCount = result.InvalidatedVisualCount;
        LastRetainedBranchDirtySourceCount = result.DirtySourceCount;
        LastRetainedBranchMappedSourceCount = result.MappedSourceCount;
        LastRetainedBranchUnmappedSourceCount = result.UnmappedSourceCount;
        LastRetainedBranchSharedWithCleanSourceVisualCount = result.SharedWithCleanSourceVisualCount;
        LastRetainedBranchReplayTargetConflictCount = result.ReplayTargetConflictCount;
        LastRetainedBranchInvalidationUsedFallback = !result.CanTargetAllDirtySources;

        if (LastRetainedBranchInvalidationUsedFallback)
        {
            RetainedWpfVisualRoot.Invalidate();
        }
    }

    private WpfVisualReplayResult ReplayVisualSubtreeCore(
        object rootVisual,
        IWpfCompositionCommandSink sink,
        IWpfMilResourceResolver? resources,
        IWpfImageSourceAdapter? imageSourceAdapter,
        bool trackInvalidationRoot = true,
        bool includePortablePopupRoots = false)
    {
        // Pictures belong to the context that draws them, not to that of the window opened last: they go with their context.
        using var currentContext = ProGpuWgpuContext.PushCurrent(Context);
        using var stage = WpfCompositionEventSource.Begin(WpfCompositionEventSource.Stage.ProcessQueue, this);
        if (trackInvalidationRoot)
        {
            WpfInvalidationTracker.AttachIfChanged(rootVisual);
        }

        Viewport3DTextureCache.BeginFrame(isOverlay: !trackInvalidationRoot);

        try
        {
            var result = _visualTreeRenderer.ReplaySubtree(
                rootVisual,
                sink,
                resources,
                imageSourceAdapter,
                includePortablePopupRoots);
            if (trackInvalidationRoot)
            {
                WpfInvalidationTracker.ConsumeDirty();
            }

            RootVisual.Invalidate();
            return result;
        }
        finally
        {
            Viewport3DTextureCache.EndFrame(RetainedVisualBranchMap);
        }
    }

    private bool TryGetDirtyRetainedVisualBranchReplayTargets(
        IWpfImageSourceAdapter? imageSourceAdapter,
        out IReadOnlyList<WpfRetainedVisualBranchReplayTarget> targets)
    {
        targets = RetainedVisualBranchMap.GetReplayTargetsForReferenceSources(
            WpfInvalidationTracker.DirtySourceSet,
            WpfInvalidationTracker.LastDirtySource);
        if (targets.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.Visual is not ProGpuRetainedDrawingVisual branchVisual ||
                !_visualTreeRenderer.CanReplaySubtreeIntoCurrentRetainedVisual(
                    target.Source,
                    imageSourceAdapter))
            {
                targets = Array.Empty<WpfRetainedVisualBranchReplayTarget>();
                return false;
            }
        }

        return true;
    }

    internal static void ResetRetainedDrawingVisualBranch(
        ProGpuRetainedDrawingVisual visual,
        uint pixelWidth,
        uint pixelHeight)
    {
        visual.Context.Clear();
        if (visual is ProGpuIncrementalRetainedDrawingVisual)
        {
            // An incremental scene page is keyed by the visual's content version; the branch is
            // recorded again into this same visual, so the old page must not match it.
            visual.Invalidate();
        }
        visual.ClearChildren();
        visual.Offset = Vector2.Zero;
        visual.Size = new Vector2(pixelWidth, pixelHeight);
        visual.IsVisible = true;
        visual.Opacity = 1f;
        visual.Transform = Matrix4x4.Identity;
        visual.CacheAsLayer = false;
        visual.LayerCacheRenderScale = 1f;
        visual.LayerCacheSnapsToDevicePixels = false;
        visual.Scale = Vector3.One;
        visual.Rotation = 0f;
        visual.CenterPoint = Vector3.Zero;
        visual.RenderTransformOrigin = new Vector2(0.5f, 0.5f);
        visual.ClipBounds = null;
        visual.OuterClipBounds = null;
        visual.HasSourceLayer = false;
        visual.DrawsPlacedLayer = false;
        visual.Effect = null;
        visual.EffectContentBounds = null;
    }

    internal IWpfImageSourceAdapter? CreateFrameImageSourceAdapter(IWpfImageSourceAdapter? imageSourceAdapter, float dpiScale = 1f)
    {
        ThrowIfDisposed();
        if (!float.IsFinite(dpiScale) || dpiScale <= 0) throw new ArgumentOutOfRangeException(nameof(dpiScale));
        // Tracked/untracked replay may already carry this target's immutable
        // adapter. Preserve it rather than wrapping it in an unbound DPI-1 frame.
        if (imageSourceAdapter is WpfShaderEffectSamplerImageSourceAdapter existing &&
            existing.UsesCache(_shaderEffectSamplerTextureCache)) return existing;
        return CreateFrameImageSourceAdapterCore(imageSourceAdapter, dpiScale, null);
    }

    internal IWpfImageSourceAdapter? CreateFrameImageSourceAdapter(IWpfImageSourceAdapter? imageSourceAdapter,
        float dpiScale, WpfShaderEffectTargetFrame targetFrame)
    {
        ThrowIfDisposed();
        if (!targetFrame.TryGetPixelsPerUnit(out _)) throw new ArgumentOutOfRangeException(nameof(targetFrame));
        // An explicit new target replaces this cache's old frame wrapper. The
        // old wrapper must not overwrite the new mapping in an inner callback.
        while (imageSourceAdapter is WpfShaderEffectSamplerImageSourceAdapter existing &&
            existing.UsesCache(_shaderEffectSamplerTextureCache)) imageSourceAdapter = existing.SourceAdapter;
        return CreateFrameImageSourceAdapterCore(imageSourceAdapter, dpiScale, targetFrame);
    }

    private static WpfShaderEffectTargetFrame CreateDrawingTargetFrame(ProGpuWpfDrawingFrame frame) =>
        // These overloads explicitly record in pixel coordinates. Their target
        // is not a guessed window DPI or a previous compositor frame.
        new(frame.PixelWidth, frame.PixelHeight, frame.PixelWidth, frame.PixelHeight,
            ProGpuRenderTargetViewport.Full(frame.PixelWidth, frame.PixelHeight));

    private IWpfImageSourceAdapter? CreateFrameImageSourceAdapterCore(IWpfImageSourceAdapter? imageSourceAdapter,
        float dpiScale, WpfShaderEffectTargetFrame? targetFrame)
    {
        if (!float.IsFinite(dpiScale) || dpiScale <= 0) throw new ArgumentOutOfRangeException(nameof(dpiScale));
        _cacheRasterPolicySource.BeginFrame();
        if (_shaderEffectSamplerTextureCache.HasRawCacheSamplers &&
            !_shaderEffectSamplerTextureCache.HasRawCachePolicy(_cacheRasterPolicySource.CaptureFrame()))
        {
            WpfInvalidationTracker.MarkDirty();
            LastRetainedBranchInvalidationUsedFallback = true;
        }
        if (_frameImageSourceAdapter == null ||
            !ReferenceEquals(_frameImageSourceAdapterSource, imageSourceAdapter) ||
            _frameImageSourceAdapter.DpiScale != dpiScale ||
            _frameImageSourceAdapter.TargetFrame != targetFrame ||
            _frameHostContentScale != Compositor.HostContentScale)
        {
            // Target projection/viewport can change even when semantic DPI is
            // unchanged. Rebuild all affected source sampler/effect generations.
            bool hadAdapter = _frameImageSourceAdapter != null;
            _frameImageSourceAdapterSource = imageSourceAdapter;
            _frameHostContentScale = Compositor.HostContentScale; // sampler textures are sized with it
            _frameImageSourceAdapter = targetFrame is { } actualFrame
                ? new WpfShaderEffectSamplerImageSourceAdapter(imageSourceAdapter,
                    _shaderEffectSamplerTextureCache, dpiScale, actualFrame)
                : new WpfShaderEffectSamplerImageSourceAdapter(imageSourceAdapter,
                    _shaderEffectSamplerTextureCache, dpiScale);
            if (hadAdapter)
            {
                WpfInvalidationTracker.MarkDirty();
                // MarkDirty may coalesce with an already dirty source. Its
                // narrower branch list cannot describe this frame-wide change.
                LastRetainedBranchInvalidationUsedFallback = true;
            }
        }

        return _frameImageSourceAdapter;
    }

    private static WpfVisualReplayResult AddReplayResults(
        WpfVisualReplayResult left,
        WpfVisualReplayResult right)
    {
        return new WpfVisualReplayResult(
            left.VisualCount + right.VisualCount,
            left.ContentCount + right.ContentCount,
            left.ChildEdgeCount + right.ChildEdgeCount,
            left.UnsupportedContentCount + right.UnsupportedContentCount,
            left.UnsupportedVisualStateCount + right.UnsupportedVisualStateCount,
            new WpfMilDecodeResult(
                left.RenderData.RecordCount + right.RenderData.RecordCount,
                left.RenderData.AppliedCount + right.RenderData.AppliedCount,
                left.RenderData.SkippedCount + right.RenderData.SkippedCount,
                left.RenderData.UnsupportedCount + right.RenderData.UnsupportedCount));
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    private void ResetSceneRoot()
    {
        SceneRootVisual.ClearChildren();
        SceneRootVisual.AddChild(RetainedWpfVisualRoot);
        SceneRootVisual.AddChild(RootVisual);
        SceneRootVisual.AddChild(PopupRetainedWpfVisualRoot);
    }
}

/// <summary>
/// A root drawn above the main tree by <see cref="ProGpuWpfCompositionTarget.ReplayVisualSubtree(object, uint, uint, ReadOnlySpan{WpfOverlayRoot})"/>:
/// a popup shown on its owner's surface. X, Y, Width and Height are in the frame's logical units; Scale maps the root's own units to them.
/// </summary>
public readonly record struct WpfOverlayRoot(object RootVisual, double X, double Y, double Width, double Height, double Scale);
