using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.ProGPU.Composition.Mil;
using MediaBrush = System.Windows.Media.Brush;
using MediaDrawingContext = System.Windows.Media.DrawingContext;
using MediaFormattedText = System.Windows.Media.FormattedText;
using MediaGeometry = System.Windows.Media.Geometry;
using MediaGlyphRun = System.Windows.Media.GlyphRun;
using MediaImageSource = System.Windows.Media.ImageSource;
using MediaPen = System.Windows.Media.Pen;
using MediaTransform = System.Windows.Media.Transform;
using PortableGeometryPath = ProGPU.Wpf.Interop.PortableGeometryPath;
using PortableMediaPlayerFrame = ProGPU.Wpf.Interop.PortableMediaPlayerFrame;
using ProGpuContainerVisual = global::ProGPU.Scene.ContainerVisual;
using ProGpuDrawingContext = global::ProGPU.Scene.DrawingContext;
using ProGpuEffectBase = global::ProGPU.Scene.EffectBase;

namespace System.Windows.Media.ProGPU.Composition;

internal enum ProGpuRetainedCompositionLayer
{
    Main,
    Popup
}

internal sealed class ProGpuRetainedCompositionCommandSink :
    IWpfCompositionCommandSink,
    IWpfViewport3DCommandSink,
    IWpfVisualEffectCommandSink,
    IWpfVisualCacheCommandSink,
    IWpfDrawingCacheCommandSink,
    IWpfNativeVisualEffectCommandSink,
    IWpfNativeVisualCacheCommandSink,
    IWpfNativeDrawingCacheCommandSink,
    IWpfRetainedVisualBranchSink,
    IWpfRetainedVisualStateSink,
    IWpfNativeTransformCommandSink,
    IWpfNativePrimitiveCommandSink,
    IWpfNativeVideoCommandSink,
    IWpfRepeatedImageCommandSink,
    IWpfNativeClipCommandSink,
    IWpfNativeGeometryCommandSink,
    IWpfHitTestOwnerScopeCommandSink,
    IWpfImageHitTestScopeCommandSink,
    IWpfSourceRectangleHitTestScopeCommandSink,
    IWpfPointHitRegionCommandSink,
    IWpfBitmapCacheBrushCommandSink,
    IWpfProGpuSceneDrawingContextSource
{
    private enum ScopeKind
    {
        Delegate,
        VisualEffect,
        VisualCache,
        DrawingCache
    }

    private enum VisualScopeKind
    {
        Root,
        SourceOwner,
        Effect,
        Cache
    }

    private ProGpuCompositionCommandSink.SmallValueStack<ScopeKind> _scopeStack;
    private ProGpuCompositionCommandSink.SmallValueStack<VisualScope> _visualScopes;
    private readonly ProGpuWpfDrawingFrame _drawingFrame;
    private readonly WpfRetainedVisualReuse? _reuse;
    private bool _isClosed;

    public ProGpuRetainedCompositionCommandSink(
        ProGpuWpfDrawingFrame drawingFrame,
        global::ProGPU.Backend.WgpuContext? context,
        WpfViewport3DTextureCache? viewport3DTextureCache)
        : this(
            drawingFrame,
            context,
            viewport3DTextureCache,
            ProGpuRetainedCompositionLayer.Main)
    {
    }

    internal ProGpuRetainedCompositionCommandSink(
        ProGpuWpfDrawingFrame drawingFrame,
        global::ProGPU.Backend.WgpuContext? context,
        WpfViewport3DTextureCache? viewport3DTextureCache,
        ProGpuRetainedCompositionLayer layer)
    {
        ArgumentNullException.ThrowIfNull(drawingFrame);
        _drawingFrame = drawingFrame;

        RootVisual = ProGpuRetainedDrawingVisual.Create();
        RootVisual.Size = new Vector2(drawingFrame.LogicalWidth, drawingFrame.LogicalHeight);

        bool added = layer == ProGpuRetainedCompositionLayer.Popup
            ? drawingFrame.AddPopupRetainedWpfVisual(RootVisual)
            : drawingFrame.AddRetainedWpfVisual(RootVisual);
        if (!added)
        {
            throw new InvalidOperationException("The drawing frame does not expose a retained WPF visual root.");
        }

        _visualScopes.Push(new VisualScope(drawingFrame, RootVisual, context, viewport3DTextureCache, VisualScopeKind.Root, 0));
    }

    internal ProGpuRetainedCompositionCommandSink(
        ProGpuWpfDrawingFrame drawingFrame,
        ProGpuRetainedDrawingVisual rootVisual,
        global::ProGPU.Backend.WgpuContext? context,
        WpfViewport3DTextureCache? viewport3DTextureCache,
        WpfRetainedVisualReuse? reuse = null)
    {
        ArgumentNullException.ThrowIfNull(drawingFrame);
        ArgumentNullException.ThrowIfNull(rootVisual);

        _drawingFrame = drawingFrame;
        _reuse = reuse;
        RootVisual = rootVisual;
        _visualScopes.Push(new VisualScope(drawingFrame, RootVisual, context, viewport3DTextureCache, VisualScopeKind.Root, 0));
    }

    public MediaDrawingContext? DrawingContext => Current.DrawingContext;

    bool IWpfProGpuSceneDrawingContextSource.TryGetProGpuSceneDrawingContext(
        out global::ProGPU.Scene.DrawingContext? drawingContext)
    {
        return ((IWpfProGpuSceneDrawingContextSource)this)
            .TryGetProGpuSceneDrawingContextState(out drawingContext, out _);
    }

    bool IWpfProGpuSceneDrawingContextSource.TryGetProGpuSceneDrawingContextState(
        out global::ProGPU.Scene.DrawingContext? drawingContext,
        out Matrix4x4 transform)
    {
        if (_isClosed || _visualScopes.Count == 0)
        {
            drawingContext = null;
            transform = Matrix4x4.Identity;
            return false;
        }

        return ((IWpfProGpuSceneDrawingContextSource)_visualScopes.Peek().Sink)
            .TryGetProGpuSceneDrawingContextState(out drawingContext, out transform);
    }

    internal ProGpuRetainedDrawingVisual RootVisual { get; }

    public bool PushNativeEllipseClip(WpfReplayPoint center, double radiusX, double radiusY)
    {
        ThrowIfClosed();
        if (!((IWpfNativeGeometryCommandSink)Current.Sink).PushNativeEllipseClip(center, radiusX, radiusY)) return false;
        _scopeStack.Push(ScopeKind.Delegate);
        return true;
    }

    public bool PushNativeRoundedRectangleClip(WpfReplayRect bounds, double radiusX, double radiusY)
    {
        ThrowIfClosed();
        if (!((IWpfNativeGeometryCommandSink)Current.Sink).PushNativeRoundedRectangleClip(bounds, radiusX, radiusY)) return false;
        _scopeStack.Push(ScopeKind.Delegate);
        return true;
    }

    void IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushSource(
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushSource(source, imageSourceAdapter);
    }

    bool IWpfBitmapCacheBrushCommandSink.PushBitmapCacheBrushOpacityMask(
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source, WpfReplayRect bounds,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        if (!((IWpfBitmapCacheBrushCommandSink)Current.Sink).PushBitmapCacheBrushOpacityMask(source, bounds, imageSourceAdapter)) return false;
        _scopeStack.Push(ScopeKind.Delegate);
        return true;
    }

    bool IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushGlyphRun(
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source, object glyphRun,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        return ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushGlyphRun(source, glyphRun, imageSourceAdapter);
    }

    bool IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushLine(
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source,
        in global::ProGPU.Wpf.Interop.PortablePenState pen, WpfReplayPoint start, WpfReplayPoint end,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        return ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushLine(source, pen, start, end, imageSourceAdapter);
    }

    bool IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushRectangleStroke(
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source,
        in global::ProGPU.Wpf.Interop.PortablePenState pen, WpfReplayRect rectangle,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        return ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushRectangleStroke(source, pen, rectangle, imageSourceAdapter);
    }

    WpfDrawingReplayStatus IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushPathGeometry(object? fill,
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source,
        in global::ProGPU.Wpf.Interop.PortablePenState pen, global::ProGPU.Vector.PathGeometry geometry,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        return ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushPathGeometry(fill, source, pen, geometry, imageSourceAdapter);
    }

    WpfDrawingReplayStatus IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushPathGeometry(object? fill,
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source,
        in global::ProGPU.Wpf.Interop.PortablePenState pen, MediaGeometry geometry,
        Func<object?, MediaImageSource?>? imageSourceAdapter)
    {
        ThrowIfClosed();
        return ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushPathGeometry(fill, source, pen, geometry, imageSourceAdapter);
    }

    WpfDrawingReplayStatus IWpfBitmapCacheBrushCommandSink.DrawBitmapCacheBrushPrimitiveGeometry(object? fill,
        global::ProGPU.Wpf.Interop.IPortableBitmapCacheBrushSource source,
        in global::ProGPU.Wpf.Interop.PortablePenState pen,
        in global::ProGPU.Wpf.Interop.PortablePrimitiveGeometry geometry,
        Func<object?, MediaImageSource?>? imageSourceAdapter, bool snapShape)
    {
        ThrowIfClosed();
        return ((IWpfBitmapCacheBrushCommandSink)Current.Sink).DrawBitmapCacheBrushPrimitiveGeometry(
            fill, source, pen, geometry, imageSourceAdapter, snapShape);
    }

    public void RegisterVisualOwner(object sourceVisual)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(sourceVisual);

        _drawingFrame.RegisterRetainedWpfVisualOwner(sourceVisual, Current.Visual);
    }

    public void RegisterVisualDependency(object dependency)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(dependency);

        _drawingFrame.RegisterRetainedWpfVisualDependency(dependency, Current.Visual);
    }

    public bool PushVisualOwner(object sourceVisual)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(sourceVisual);

        var ownerVisual = ProGpuRetainedDrawingVisual.Create();
        ownerVisual.SourceOwner = sourceVisual;

        Current.Visual.AddChild(ownerVisual);
        int hitTestOwnerId = _drawingFrame.GetOrCreateHitTestOwnerId(sourceVisual);
        ownerVisual.HitTestId = hitTestOwnerId;
        _visualScopes.Push(new VisualScope(
            _drawingFrame,
            ownerVisual,
            Current.Context,
            Current.Viewport3DTextureCache,
            VisualScopeKind.SourceOwner,
            _scopeStack.Count,
            hitTestOwnerId));
        _drawingFrame.RegisterRetainedWpfVisualOwner(sourceVisual, ownerVisual);
        return true;
    }

    public bool TryReuseVisualOwner(object sourceVisual)
    {
        ThrowIfClosed();
        if (_reuse == null || !_reuse.TryTake(sourceVisual, out var visual))
        {
            return false;
        }

        Current.Visual.AddChild(visual);
        return true;
    }

    public void PopVisualOwner()
    {
        ThrowIfClosed();

        if (_visualScopes.Count <= 1)
        {
            throw new InvalidOperationException("There is no retained source owner visual scope to pop.");
        }

        var current = Current;
        if (current.ScopeKind != VisualScopeKind.SourceOwner)
        {
            throw new InvalidOperationException("The current retained visual scope is not a source owner scope.");
        }

        if (_scopeStack.Count < current.ScopeStackDepth)
        {
            throw new InvalidOperationException("Cannot pop a retained source owner visual scope after its parent drawing scopes changed.");
        }

        while (_scopeStack.Count > current.ScopeStackDepth)
        {
            Pop();
        }

        PopVisualScope();
        // Everything below it has been recorded.
        current.Visual.UpdateOpacityGroup(_drawingFrame.DpiScaleX);
    }

    bool IWpfHitTestOwnerScopeCommandSink.PushHitTestOwner(object sourceVisual)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(sourceVisual);

        _drawingFrame.RegisterRetainedWpfVisualOwner(sourceVisual, Current.Visual);
        return ((IWpfHitTestOwnerScopeCommandSink)Current.Sink).PushHitTestOwner(sourceVisual);
    }

    void IWpfHitTestOwnerScopeCommandSink.PopHitTestOwner()
    {
        ThrowIfClosed();
        ((IWpfHitTestOwnerScopeCommandSink)Current.Sink).PopHitTestOwner();
    }

    public void ApplyVisualState(in WpfRetainedVisualState state)
    {
        ThrowIfClosed();

        if (!TryGetEffectSourceTranslation(state.Effect, state.ContentBounds, out var sourceTranslation))
            throw new InvalidOperationException("The source effect capture does not match its retained content frame.");

        var visual = Current.Visual;
        visual.IsVisible = state.IsVisible;
        visual.Offset = state.Offset;
        if (state.Size.HasValue)
        {
            visual.Size = state.Size.Value;
        }

        visual.Transform = state.Transform;
        visual.Opacity = state.Opacity;
        visual.ClipBounds = state.ClipBounds.HasValue
            ? ToNativeRect(state.ClipBounds.Value)
            : null;
        visual.OuterClipBounds = state.OuterClipBounds.HasValue
            ? ToNativeRect(state.OuterClipBounds.Value)
            : null;
        visual.OpacityMask = state.OpacityMask != null && state.OpacityMaskBounds.HasValue
            ? ToNativeBrush(state.OpacityMask, state.OpacityMaskBounds.Value)
            : null;
        visual.OpacityMaskBounds = state.OpacityMask != null && state.OpacityMaskBounds.HasValue
            ? ToNativeRect(state.OpacityMaskBounds.Value)
            : null;
        if (ProGpuOpacityGroup.TryGetUniformMask(visual.OpacityMask, out float alpha))
        {
            visual.Opacity *= alpha;
            visual.OpacityMask = null;
            visual.OpacityMaskBounds = null;
        }

        visual.Effect = state.Effect;
        visual.EffectSourceTranslation = sourceTranslation;
        visual.HasSourceLayer = state.Effect != null || state.CacheAsLayer;
        visual.CacheAsLayer = state.CacheAsLayer;
        ApplyLayerCache(visual, state.CacheAsLayer ? state.LayerCache : null);
    }

    // A WPF BitmapCache renders at the display scale times RenderAtScale and, with SnapsToDevicePixels, lands on whole
    // device pixels. Without settings the layer is a default cache (scale 1, not snapped).
    private static void ApplyLayerCache(ProGpuRetainedDrawingVisual visual, global::ProGPU.Wpf.Interop.PortableBitmapCache? cache)
    {
        visual.LayerCacheRenderScale = cache is { } settings && double.IsFinite(settings.RenderAtScale)
            ? (float)settings.RenderAtScale
            : 1f;
        visual.LayerCacheSnapsToDevicePixels = cache is { SnapsToDevicePixels: true };
    }

    private static bool TryGetEffectSourceTranslation(ProGpuEffectBase? effect, WpfReplayRect? bounds,
        out Vector2? translation)
    {
        translation = null;
        if (effect is not global::ProGPU.Scene.WpfShaderEffect { SourceCapture: { } source }) return true;
        if (!source.IsValid || bounds is not { } original ||
            source != new global::ProGPU.Scene.ShaderEffectSourceCapture(
                original.X, original.Y, original.Width, original.Height,
                source.PaddingTop, source.PaddingBottom, source.PaddingLeft, source.PaddingRight))
            return false;

        // These are the actual translations applied to recorded content by
        // PushRetainedVisualStateContentTransform and PushVisualScope. This is
        // provenance, not a second padding/extent/UV calculation.
        translation = original.X == 0 && original.Y == 0
            ? Vector2.Zero
            : new Vector2((float)-original.X, (float)-original.Y);
        return true;
    }

    private static global::ProGPU.Vector.Brush? ToNativeBrush(MediaBrush brush, WpfReplayRect bounds)
    {
        return WpfResourceResolver.AdaptNativeBrush(brush, bounds, out _);
    }

    private static global::ProGPU.Scene.Rect ToNativeRect(WpfReplayRect bounds)
    {
        return new global::ProGPU.Scene.Rect(
            (float)bounds.X,
            (float)bounds.Y,
            (float)bounds.Width,
            (float)bounds.Height);
    }

    private VisualScope Current
    {
        get
        {
            ThrowIfClosed();
            return _visualScopes.Peek();
        }
    }

    public void DrawLine(MediaPen? pen, Point point0, Point point1)
    {
        Current.Sink.DrawLine(pen, point0, point1);
    }

    public void DrawNativeLine(MediaPen? pen, WpfReplayPoint point0, WpfReplayPoint point1)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeLine(pen, point0, point1);
    }

    public void DrawRectangle(MediaBrush? brush, MediaPen? pen, Rect rectangle)
    {
        Current.Sink.DrawRectangle(brush, pen, rectangle);
    }

    public void DrawNativeRectangle(MediaBrush? brush, MediaPen? pen, WpfReplayRect rectangle)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeRectangle(brush, pen, rectangle);
    }

    public void DrawRoundedRectangle(MediaBrush? brush, MediaPen? pen, Rect rectangle, double radiusX, double radiusY)
    {
        Current.Sink.DrawRoundedRectangle(brush, pen, rectangle, radiusX, radiusY);
    }

    public void DrawNativeRoundedRectangle(MediaBrush? brush, MediaPen? pen, WpfReplayRect rectangle, double radiusX, double radiusY)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeRoundedRectangle(brush, pen, rectangle, radiusX, radiusY);
    }

    public void DrawEllipse(MediaBrush? brush, MediaPen? pen, Point center, double radiusX, double radiusY)
    {
        Current.Sink.DrawEllipse(brush, pen, center, radiusX, radiusY);
    }

    public void DrawNativeEllipse(MediaBrush? brush, MediaPen? pen, WpfReplayPoint center, double radiusX, double radiusY)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeEllipse(brush, pen, center, radiusX, radiusY);
    }

    public void DrawGeometry(MediaBrush? brush, MediaPen? pen, MediaGeometry geometry)
    {
        Current.Sink.DrawGeometry(brush, pen, geometry);
    }

    public bool DrawNativeGeometry(MediaBrush? brush, MediaPen? pen, PortableGeometryPath geometry)
    {
        return Current.Sink is IWpfNativeGeometryCommandSink nativeSink
            && nativeSink.DrawNativeGeometry(brush, pen, geometry);
    }

    public bool DrawNativeGeometry(MediaBrush? brush, MediaPen? pen, MediaGeometry geometry)
    {
        return Current.Sink is IWpfNativeGeometryCommandSink nativeSink
            && nativeSink.DrawNativeGeometry(brush, pen, geometry);
    }

    public void DrawImage(MediaImageSource imageSource, Rect rectangle)
    {
        Current.Sink.DrawImage(imageSource, rectangle);
    }

    public void DrawNativeImage(MediaImageSource imageSource, WpfReplayRect rectangle)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeImage(imageSource, rectangle);
    }

    public void DrawImage(MediaImageSource imageSource, Rect rectangle, Rect sourceRectangle)
    {
        Current.Sink.DrawImage(imageSource, rectangle, sourceRectangle);
    }

    public void DrawNativeImage(MediaImageSource imageSource, WpfReplayRect rectangle, WpfReplayRect sourceRectangle)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeImage(imageSource, rectangle, sourceRectangle);
    }

    public bool SupportsRepeatedLinearImages => ((IWpfRepeatedImageCommandSink)Current.Sink).SupportsRepeatedLinearImages;

    public bool TryDrawRepeatedImage(MediaImageSource imageSource, Rect rectangle, bool mirrorX, bool mirrorY)
    {
        return ((IWpfRepeatedImageCommandSink)Current.Sink).TryDrawRepeatedImage(
            imageSource, rectangle, mirrorX, mirrorY);
    }

    public bool DrawNativeVideo(
        PortableMediaPlayerFrame frame,
        WpfReplayRect rectangle)
    {
        return Current.Sink is IWpfNativeVideoCommandSink videoSink &&
            videoSink.DrawNativeVideo(frame, rectangle);
    }

    public void DrawText(MediaFormattedText formattedText, Point origin)
    {
        Current.Sink.DrawText(formattedText, origin);
    }

    public void DrawGlyphRun(MediaBrush? foregroundBrush, MediaGlyphRun glyphRun)
    {
        Current.Sink.DrawGlyphRun(foregroundBrush, glyphRun);
    }

    public void DrawNativeGlyphRun(MediaBrush? foregroundBrush, object glyphRun)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).DrawNativeGlyphRun(foregroundBrush, glyphRun);
    }

    public bool DrawViewport3D(object viewportVisual)
    {
        return Current.Sink.DrawViewport3D(viewportVisual);
    }

    public void PushClip(MediaGeometry clipGeometry)
    {
        Current.Sink.PushClip(clipGeometry);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public bool PushNativeGeometryClip(PortableGeometryPath clipGeometry)
    {
        if (Current.Sink is not IWpfNativeGeometryCommandSink nativeSink
            || !nativeSink.PushNativeGeometryClip(clipGeometry))
        {
            return false;
        }

        _scopeStack.Push(ScopeKind.Delegate);
        return true;
    }

    public bool PushNativeGeometryClip(MediaGeometry clipGeometry)
    {
        if (Current.Sink is not IWpfNativeGeometryCommandSink nativeSink
            || !nativeSink.PushNativeGeometryClip(clipGeometry))
        {
            return false;
        }

        _scopeStack.Push(ScopeKind.Delegate);
        return true;
    }

    public bool PushNativeGeometryClip(global::ProGPU.Vector.PathGeometry clipGeometry)
    {
        if (Current.Sink is not IWpfNativeGeometryCommandSink nativeSink
            || !nativeSink.PushNativeGeometryClip(clipGeometry)) return false;
        _scopeStack.Push(ScopeKind.Delegate);
        return true;
    }

    public void PushOpacity(double opacity)
    {
        Current.Sink.PushOpacity(opacity);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushOpacityMask(MediaBrush? opacityMask, Rect bounds)
    {
        Current.Sink.PushOpacityMask(opacityMask, bounds);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushNativeOpacityMask(MediaBrush? opacityMask, WpfReplayRect bounds)
    {
        ((IWpfNativePrimitiveCommandSink)Current.Sink).PushNativeOpacityMask(opacityMask, bounds);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushNativeClip(WpfReplayRect bounds)
    {
        ((IWpfNativeClipCommandSink)Current.Sink).PushNativeClip(bounds);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushImageHitTestScope(WpfReplayRect destination)
    {
        ((IWpfImageHitTestScopeCommandSink)Current.Sink).PushImageHitTestScope(destination);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushSourceRectangleHitTestScope(WpfReplayRect rectangle)
    {
        ((IWpfSourceRectangleHitTestScopeCommandSink)Current.Sink).PushSourceRectangleHitTestScope(rectangle);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushPointHitRegion(WpfReplayRect rectangle, bool isEmpty = false) =>
        ((IWpfPointHitRegionCommandSink)Current.Sink).PushPointHitRegion(rectangle, isEmpty);

    public void PopPointHitRegion() =>
        ((IWpfPointHitRegionCommandSink)Current.Sink).PopPointHitRegion();

    public void PushTransform(MediaTransform transform)
    {
        Current.Sink.PushTransform(transform);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushNativeTransform(Matrix4x4 transform)
    {
        Current.Sink.PushNativeTransform(transform);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushNoOpScope()
    {
        Current.Sink.PushNoOpScope();
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushGuidelineSet()
    {
        Current.Sink.PushGuidelineSet();
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushGuidelineSet(object? guidelines)
    {
        Current.Sink.PushGuidelineSet(guidelines);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushGuidelineY1(double coordinate)
    {
        Current.Sink.PushGuidelineY1(coordinate);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushGuidelineY2(double leadingCoordinate, double offsetToDrivenCoordinate)
    {
        Current.Sink.PushGuidelineY2(leadingCoordinate, offsetToDrivenCoordinate);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushBitmapScalingMode(object? bitmapScalingMode)
    {
        Current.Sink.PushBitmapScalingMode(bitmapScalingMode);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushEdgeMode(object? edgeMode)
    {
        Current.Sink.PushEdgeMode(edgeMode);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushTextRenderingMode(object? textRenderingMode)
    {
        Current.Sink.PushTextRenderingMode(textRenderingMode);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public void PushTextHintingMode(object? textHintingMode)
    {
        Current.Sink.PushTextHintingMode(textHintingMode);
        _scopeStack.Push(ScopeKind.Delegate);
    }

    public bool PushVisualEffect(ProGpuEffectBase effect)
    {
        return PushNativeVisualEffect(effect, bounds: null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool PushVisualEffect(ProGpuEffectBase effect, Rect? bounds)
    {
        return PushNativeVisualEffect(effect, ToReplayRect(bounds));
    }

    public bool PushNativeVisualEffect(ProGpuEffectBase effect, WpfReplayRect? bounds)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(effect);

        if (!TryGetEffectSourceTranslation(effect, bounds, out var sourceTranslation)) return false;
        var effectBounds = NormalizeBounds(bounds);
        var effectVisual = new ProGpuRetainedDrawingVisual
        {
            Effect = effect,
            EffectSourceTranslation = sourceTranslation,
            Offset = new Vector2((float)effectBounds.X, (float)effectBounds.Y),
            Size = new Vector2((float)effectBounds.Width, (float)effectBounds.Height)
        };

        PushVisualScope(effectVisual, effectBounds, ScopeKind.VisualEffect);
        return true;
    }

    public bool PushVisualCache(Rect? bounds = null)
    {
        return PushNativeCacheVisual(ToReplayRect(bounds), ScopeKind.VisualCache);
    }

    public bool PushDrawingCache(Rect? bounds = null)
    {
        return PushNativeCacheVisual(ToReplayRect(bounds), ScopeKind.DrawingCache);
    }

    public bool PushNativeVisualCache(WpfReplayRect? bounds = null, global::ProGPU.Wpf.Interop.PortableBitmapCache? cache = null)
    {
        return PushNativeCacheVisual(bounds, ScopeKind.VisualCache, cache);
    }

    public bool PushNativeDrawingCache(WpfReplayRect? bounds = null)
    {
        return PushNativeCacheVisual(bounds, ScopeKind.DrawingCache);
    }

    private bool PushNativeCacheVisual(WpfReplayRect? bounds, ScopeKind scopeKind,
        global::ProGPU.Wpf.Interop.PortableBitmapCache? cache = null)
    {
        ThrowIfClosed();
        var cacheBounds = NormalizeBounds(bounds);
        var cacheVisual = new ProGpuRetainedDrawingVisual
        {
            CacheAsLayer = true,
            Offset = new Vector2((float)cacheBounds.X, (float)cacheBounds.Y),
            Size = new Vector2((float)cacheBounds.Width, (float)cacheBounds.Height)
        };
        ApplyLayerCache(cacheVisual, cache);

        PushVisualScope(cacheVisual, cacheBounds, scopeKind);
        return true;
    }

    public void Pop()
    {
        ThrowIfClosed();

        if (_scopeStack.Count == 0)
        {
            Current.Sink.Pop();
            return;
        }

        var scopeKind = _scopeStack.Pop();
        if (scopeKind == ScopeKind.Delegate)
        {
            Current.Sink.Pop();
            return;
        }

        PopVisualScope();
    }

    public void Close()
    {
        if (_isClosed)
        {
            return;
        }

        while (_scopeStack.Count > 0)
        {
            Pop();
        }

        while (_visualScopes.Count > 0)
        {
            _visualScopes.Pop().Dispose();
        }

        _scopeStack.Dispose();
        _visualScopes.Dispose();
        _isClosed = true;
    }

    public void Dispose()
    {
        Close();
    }

    private WpfReplayRect NormalizeBounds(WpfReplayRect? bounds)
    {
        if (bounds.HasValue
            && double.IsFinite(bounds.Value.X)
            && double.IsFinite(bounds.Value.Y)
            && double.IsFinite(bounds.Value.Width)
            && double.IsFinite(bounds.Value.Height)
            && bounds.Value.Width > 0
            && bounds.Value.Height > 0)
        {
            return bounds.Value;
        }

        var rootSize = _visualScopes.Count > 0
            ? _visualScopes.Peek().Visual.Size
            : Vector2.One;
        return new WpfReplayRect(0, 0, Math.Max(1, rootSize.X), Math.Max(1, rootSize.Y));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WpfReplayRect? ToReplayRect(Rect? bounds)
    {
        if (!bounds.HasValue)
        {
            return null;
        }

        var value = bounds.Value;
        return new WpfReplayRect(value.X, value.Y, value.Width, value.Height);
    }

    private void PushVisualScope(ProGpuRetainedDrawingVisual visual, WpfReplayRect bounds, ScopeKind scopeKind)
    {
        // The scope's content was positioned by the transforms already pushed into the current sink (a flattened
        // replay pushes each visual's offset and transform there, such as a popup root's DPI scale). The new child
        // visual is composed by its own local transform, not by that sink, so it takes the sink's transform here;
        // otherwise an effect or cache scope draws unscaled at its bounds. Local transform is Transform * T(Offset)
        // and the child's origin is bounds.TopLeft in sink space, so Transform = T(b) * sink * T(-b).
        if (((IWpfProGpuSceneDrawingContextSource)Current.Sink).TryGetProGpuSceneDrawingContextState(
                out _, out Matrix4x4 sinkTransform) &&
            !sinkTransform.IsIdentity)
        {
            visual.Transform =
                Matrix4x4.CreateTranslation((float)bounds.X, (float)bounds.Y, 0f) *
                sinkTransform *
                Matrix4x4.CreateTranslation((float)-bounds.X, (float)-bounds.Y, 0f);
        }

        Current.Visual.AddChild(visual);

        var visualScopeKind = scopeKind == ScopeKind.VisualEffect ? VisualScopeKind.Effect : VisualScopeKind.Cache;
        var hitTestId = Current.HitTestId;
        visual.HitTestId = hitTestId;
        var scope = new VisualScope(_drawingFrame, visual, Current.Context, Current.Viewport3DTextureCache, visualScopeKind, _scopeStack.Count, hitTestId);
        if (bounds.X != 0 || bounds.Y != 0)
        {
            scope.Sink.PushNativeTransform(Matrix4x4.CreateTranslation((float)-bounds.X, (float)-bounds.Y, 0f));
            scope.HasBoundsTransform = true;
        }

        _visualScopes.Push(scope);
        _scopeStack.Push(scopeKind);
    }

    private void PopVisualScope()
    {
        if (_visualScopes.Count <= 1)
        {
            return;
        }

        var scope = _visualScopes.Pop();
        if (scope.HasBoundsTransform)
        {
            scope.Sink.Pop();
        }

        scope.Dispose();
    }

    private void ThrowIfClosed()
    {
        if (_isClosed)
        {
            throw new ObjectDisposedException(nameof(ProGpuRetainedCompositionCommandSink));
        }
    }

    private sealed class VisualScope : IDisposable
    {
        public VisualScope(
            ProGpuWpfDrawingFrame drawingFrame,
            ProGpuRetainedDrawingVisual visual,
            global::ProGPU.Backend.WgpuContext? context,
            WpfViewport3DTextureCache? viewport3DTextureCache,
            VisualScopeKind scopeKind,
            int scopeStackDepth,
            int hitTestId = 0)
        {
            ArgumentNullException.ThrowIfNull(drawingFrame);
            Visual = visual;
            Context = context;
            Viewport3DTextureCache = viewport3DTextureCache;
            ScopeKind = scopeKind;
            ScopeStackDepth = scopeStackDepth;
            HitTestId = hitTestId;
            Sink = new ProGpuCompositionCommandSink(
                visual.Context,
                context,
                viewport3DTextureCache,
                hitTestId: hitTestId,
                hitTestOwnerMap: drawingFrame.HitTestOwnerMap)
            {
                OwnerVisual = visual,
                DpiScale = drawingFrame.DpiScaleX
            };
        }

        public ProGpuRetainedDrawingVisual Visual { get; }

        public global::ProGPU.Backend.WgpuContext? Context { get; }

        public WpfViewport3DTextureCache? Viewport3DTextureCache { get; }

        public VisualScopeKind ScopeKind { get; }

        public int ScopeStackDepth { get; }

        public int HitTestId { get; }

        public MediaDrawingContext? DrawingContext => Sink.DrawingContext;

        public ProGpuCompositionCommandSink Sink { get; }

        public bool HasBoundsTransform { get; set; }

        public void Dispose()
        {
            Sink.Dispose();
        }
    }
}

internal class ProGpuRetainedDrawingVisual : ProGpuContainerVisual,
    global::ProGPU.Scene.ISourceGeometryHitTestCommands
{
    /// <summary>
    /// Creates the visual a source owner (or a retained root) records into: an
    /// <see cref="ProGpuIncrementalRetainedDrawingVisual"/> when
    /// <see cref="ProGpuWpfIncrementalScenePages.IsEnabled"/>, otherwise this type.
    /// Effect and layer-cache visuals keep this type in both modes.
    /// </summary>
    internal static ProGpuRetainedDrawingVisual Create() =>
        ProGpuWpfIncrementalScenePages.IsEnabled
            ? new ProGpuIncrementalRetainedDrawingVisual()
            : new ProGpuRetainedDrawingVisual();

    public ProGpuDrawingContext Context { get; } = new();

    /// <summary>The source visual this one was made for; null for a root, an effect or a cache.</summary>
    internal object? SourceOwner { get; set; }

    public ProGpuDrawingContext SourceHitTestCommands => Context;

    // The effect that stands for the layer of a half transparent group. It stays with the visual, whose texture is kept
    // from frame to frame while only the opacity changes.
    private global::ProGPU.Scene.EffectBase? _opacityGroup;

    /// <summary>The source has an effect or a cache of its own, which is a layer already.</summary>
    internal bool HasSourceLayer { get; set; }

    /// <summary>A layer of a half transparent group was recorded among the commands of this visual.</summary>
    internal bool DrawsPlacedLayer { get; set; }

    /// <summary>
    /// This visual or one below it has the layer of a half transparent group. Such a layer lies on the pixels of the screen,
    /// so it is right only where it was recorded.
    /// </summary>
    internal bool HasPlacedLayer { get; private set; }

    private static bool FindPlacedLayer(ProGpuRetainedDrawingVisual visual)
    {
        if (visual.DrawsPlacedLayer || visual._opacityGroup != null && ReferenceEquals(visual.Effect, visual._opacityGroup))
        {
            return true;
        }

        var children = visual.Children;
        for (var i = 0; i < children.Count; i++)
        {
            // The visual of an effect or a cache has no source, and nothing has looked below it yet.
            if (children[i] is ProGpuRetainedDrawingVisual child &&
                (child.SourceOwner != null ? child.HasPlacedLayer : FindPlacedLayer(child)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gives the visual a layer when it is half transparent and draws in it overlap, or takes it away.</summary>
    internal void UpdateOpacityGroup(double dpiScale)
    {
        if (HasSourceLayer)
        {
            HasPlacedLayer = FindPlacedLayer(this);
            return;
        }

        global::ProGPU.Scene.Rect? layer = IsVisible && (Opacity is > 0f and < 1f || OpacityMask != null || OpacityMaskPicture != null)
            ? ProGpuOpacityGroup.FindLayer(this, dpiScale)
            : null;
        Effect = layer.HasValue ? _opacityGroup ??= ProGpuOpacityGroup.CreateLayerEffect() : null;
        EffectContentBounds = layer;
        HasPlacedLayer = FindPlacedLayer(this);
    }

    // Original Visual point/region traversal ignores opacity masks, while
    // retaining geometry clips and effect mapping. This implements the shared
    // optional source contract when rebuilt against its qualified producer;
    // older pinned Scene binaries do not acquire that interface dispatch.
    public bool SourceOpacityMaskPreservesHitGeometry => true;

    public override void OnRender(ProGpuDrawingContext context)
    {
        context.Append(Context);
    }
}

/// <summary>
/// A retained visual whose recorded <see cref="ProGpuRetainedDrawingVisual.Context"/> the compositor
/// reads directly and may keep as an incremental scene page while the visual's content version is
/// unchanged. Used only when <see cref="ProGpuWpfIncrementalScenePages.IsEnabled"/>. Whoever records
/// into an existing instance again must call <see cref="global::ProGPU.Scene.Visual.Invalidate"/>.
/// </summary>
internal sealed class ProGpuIncrementalRetainedDrawingVisual : ProGpuRetainedDrawingVisual,
    global::ProGPU.Scene.IIncrementalRenderCommandCache
{
    public bool HasRenderCommands => Context.Commands.Count != 0;

    public int RenderCommandCount => Context.Commands.Count;

    public ProGpuDrawingContext GetOrUpdateRenderCommandCache() => Context;

    public global::ProGPU.Scene.RenderCommand GetRenderCommand(int index) =>
        Context.Commands[index];
}
