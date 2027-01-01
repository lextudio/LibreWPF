using System;
using System.Numerics;
using System.Runtime.ExceptionServices;
using ProGPU.Scene;

namespace System.Windows.Media.ProGPU.Composition;

public sealed partial class ProGpuCompositionCommandSink
{
    private SmallValueStack<OpacityGroupScope> _opacityGroups;

    /// <summary>The visual whose commands are recorded; it tells where the recording lies on the screen.</summary>
    internal global::ProGPU.Scene.Visual? OwnerVisual { get; init; }

    internal double DpiScale { get; init; } = 1d;

    // What follows a pushed opacity or mask is recorded apart, until Pop knows whether it needs a layer.
    private void BeginOpacityGroup()
    {
        // The fallback of a WPF drawing context writes to that context itself, so nothing can be kept apart there.
        if (ActiveMediaDrawingContext != null)
        {
            _opacityGroups.Push(default);
            return;
        }

        var recorder = new GpuPictureRecorder();
        global::ProGPU.Scene.DrawingContext child = recorder.BeginRecording(default);
        _opacityGroups.Push(new OpacityGroupScope(NativeContext, child, recorder));
        NativeContext = child;
    }

    private void EndOpacityGroup()
    {
        OpacityGroupScope scope = _opacityGroups.Pop();
        if (scope.Parent is not { } parent)
        {
            return;
        }

        NativeContext = parent;
        GpuPicture? content = null;
        Exception? failure = null;
        try
        {
            // The commands carry the transform of the recording, so the layer has none of its own.
            Matrix4x4 world = OwnerVisual?.GetGlobalTransformMatrix() ?? Matrix4x4.Identity;
            if (ProGpuOpacityGroup.FindLayer(scope.Child, world, DpiScale) is { } layer)
            {
                content = scope.Recorder.EndRecording();
                if (OwnerVisual is ProGpuRetainedDrawingVisual owner)
                {
                    owner.DrawsPlacedLayer = true;
                }

                DrawEffectVisual(parent, content, ProGpuOpacityGroup.CreateLayerEffect(), layer, Matrix4x4.Identity);
            }
            else if (scope.Child.Commands.Count != 0)
            {
                parent.Append(scope.Child);
            }
        }
        catch (Exception error) { failure = error; }
        try { scope.Child.Clear(); }
        catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        try { content?.Dispose(); }
        catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    // Only after a failure in between: the scopes were never popped, so their content is not drawn.
    private void AbortOpacityGroups()
    {
        Exception? failure = null;
        while (_opacityGroups.Count != 0)
        {
            OpacityGroupScope scope = _opacityGroups.Pop();
            if (scope.Parent is not { } parent) continue;
            NativeContext = parent;
            try { scope.Child.Clear(); }
            catch (Exception error) { RecordEffectCleanupFailure(ref failure, error); }
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private readonly record struct OpacityGroupScope(
        global::ProGPU.Scene.DrawingContext Parent,
        global::ProGPU.Scene.DrawingContext Child,
        GpuPictureRecorder Recorder);
}
