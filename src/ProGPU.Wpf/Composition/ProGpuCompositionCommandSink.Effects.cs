using System;
using System.Numerics;
using System.Runtime.ExceptionServices;
using ProGPU.Scene;

namespace System.Windows.Media.ProGPU.Composition;

public sealed partial class ProGpuCompositionCommandSink
{
    private SmallValueStack<OwnedEffectScope> _ownedEffectScopes;

    bool IWpfOwnedShaderEffectCommandSink.PushOwnedShaderEffect(
        OwnedShaderEffectSource source, WpfReplayRect bounds)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(source);
        ShaderEffectSourceCapture capture = source.SourceCapture;
        if (source.SourceTranslation != Vector2.Zero ||
            !SameSourceCoordinate(capture.X, bounds.X) ||
            !SameSourceCoordinate(capture.Y, bounds.Y) ||
            !SameSourceCoordinate(capture.Width, bounds.Width) ||
            !SameSourceCoordinate(capture.Height, bounds.Height))
            return false;

        PushEffectScope(source, null, bounds);
        return true;
    }

    // A blur or a drop shadow reads nothing but its own parameters, so a recording can own it. Other effects borrow
    // textures and keep going through PushOwnedShaderEffect.
    bool IWpfNativeVisualEffectCommandSink.PushNativeVisualEffect(EffectBase effect, WpfReplayRect? bounds)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(effect);
        if (effect is not (BlurEffect or DropShadowEffect { OpacityMaskVisual: null }) ||
            bounds is not { } value ||
            !double.IsFinite(value.X) || !double.IsFinite(value.Y) ||
            !double.IsFinite(value.Width) || !double.IsFinite(value.Height) ||
            value.Width < 0 || value.Height < 0)
            return false;

        PushEffectScope(null, effect, value);
        return true;
    }

    private void PushEffectScope(OwnedShaderEffectSource? source, EffectBase? effect, WpfReplayRect bounds)
    {
        var recorder = new GpuPictureRecorder();
        var child = recorder.BeginRecording(new global::ProGPU.Scene.Rect(
            (float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height));
        var scope = new OwnedEffectScope(NativeContext, child, recorder, source, effect, bounds, _transformStack.Peek());
        bool scopePushed = false;
        bool transformPushed = false;
        try
        {
            _ownedEffectScopes.Push(scope);
            scopePushed = true;
            _transformStack.Push(Matrix4x4.Identity);
            transformPushed = true;
            _pushStack.Push(PushKind.OwnedShaderEffect);
        }
        catch
        {
            if (transformPushed) _transformStack.Pop();
            if (scopePushed) _ownedEffectScopes.Pop();
            // No caller ownership has transferred and the fresh child has no resources.
            child.Clear();
            throw;
        }

        // Original source coordinates remain unrebased in this picture. The
        // producer owns capture translation, target preparation and retirement.
        NativeContext = child;
    }

    private void PopOwnedShaderEffect()
    {
        OwnedEffectScope scope = _ownedEffectScopes.Pop();
        NativeContext = scope.Parent;
        _transformStack.Pop();
        GpuPicture? content = null;
        Exception? failure = null;
        try
        {
            content = scope.Recorder.EndRecording();
            // Retains independent source/content leases before releasing the
            // caller references below; parent scopes and ordering stay intact.
            if (scope.Source is { } source)
                scope.Parent.DrawOwnedShaderEffect(content, source, scope.ParentTransform);
            else
                DrawOwnedVisualEffect(scope, content);
        }
        catch (Exception error) { failure = error; }
        try { scope.Child.Clear(); }
        catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        try { content?.Dispose(); }
        catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        try { scope.Source?.Dispose(); }
        catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void DrawOwnedVisualEffect(in OwnedEffectScope scope, GpuPicture content) =>
        DrawEffectVisual(scope.Parent, content, scope.Effect!,
            new global::ProGPU.Scene.Rect((float)scope.Bounds.X, (float)scope.Bounds.Y,
                (float)scope.Bounds.Width, (float)scope.Bounds.Height), scope.ParentTransform);

    private static void DrawEffectVisual(global::ProGPU.Scene.DrawingContext target, GpuPicture content, EffectBase effect,
        global::ProGPU.Scene.Rect bounds, Matrix4x4 transform)
    {
        // This type gives its commands to the hit test, so input meets what is drawn in it and not its bounds.
        var visual = new ProGpuRetainedDrawingVisual
        {
            Effect = effect,
            EffectContentBounds = bounds,
            Size = bounds.Size
        };
        var owner = new OwnedEffectVisual(visual);
        try
        {
            visual.Context.DrawPicture(content);
            target.RetainResource(owner);
        }
        catch { owner.Dispose(); throw; }
        target.DrawVisual(visual, transform);
    }

    private sealed class OwnedEffectVisual(ProGpuRetainedDrawingVisual visual) : IDisposable
    {
        public void Dispose() => visual.Context.Clear();
    }

    private void AbortOwnedShaderEffects()
    {
        Exception? failure = null;
        while (_ownedEffectScopes.Count != 0)
        {
            OwnedEffectScope scope = _ownedEffectScopes.Pop();
            NativeContext = scope.Parent;
            try { scope.Child.Clear(); }
            catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
            try { scope.Source?.Dispose(); }
            catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static bool SameSourceCoordinate(double left, double right) =>
        BitConverter.DoubleToInt64Bits(left) == BitConverter.DoubleToInt64Bits(right);

    private static void RecordEffectCleanupFailure(ref Exception? failure, Exception error)
    {
        if (failure == null) failure = error;
        else
        {
            try { failure.Data["OwnedShaderEffectCleanup"] = error; }
            catch { /* Cleanup diagnostics must not replace the original failure. */ }
        }
    }

    private readonly record struct OwnedEffectScope(
        global::ProGPU.Scene.DrawingContext Parent,
        global::ProGPU.Scene.DrawingContext Child,
        GpuPictureRecorder Recorder,
        OwnedShaderEffectSource? Source,
        EffectBase? Effect,
        WpfReplayRect Bounds,
        Matrix4x4 ParentTransform);
}
