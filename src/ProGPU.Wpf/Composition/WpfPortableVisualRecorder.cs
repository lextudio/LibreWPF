using System.Numerics;
using System.Runtime.CompilerServices;
using System.Windows.Media.ProGPU.Composition.Mil;
using ProGPU.Wpf.Interop;
using ProGpuWgpuContext = global::ProGPU.Backend.WgpuContext;

namespace System.Windows.Media.ProGPU.Composition;

/// <summary>
/// <see cref="IPortableVisualRecorder"/>: replays the visual subtree into the commands of a drawing that another framework
/// records, on the device that draws it. The flat sink keeps the drawing order between the two frameworks.
/// </summary>
internal sealed class WpfPortableVisualRecorder : IPortableVisualRecorder
{
    private static readonly WpfPortableVisualRecorder s_default = new();

    // The textures of 3D content, for each recorded tree and the device that they belong to.
    private static readonly ConditionalWeakTable<object, Viewports> s_viewports = new();

    private static readonly WpfRetainedVisualBranchMap s_noBranches = new(); // never filled

    private readonly WpfVisualTreeRenderer _renderer = new();
    private readonly WpfBitmapSourceImageAdapter _images = new();

    internal static void EnsureRegistered() => PortableWpfServiceRegistry.EnsureVisualRecorder(s_default);

    public bool TryRecord(object visual, object nativeDrawingContext, Matrix4x4 transform)
    {
        ArgumentNullException.ThrowIfNull(visual);
        if (nativeDrawingContext is not global::ProGPU.Scene.DrawingContext drawing)
        {
            return false;
        }

        ProGpuWgpuContext? context = ProGpuWgpuContext.Current is { IsDisposed: false } current ? current : null;
        WpfViewport3DTextureCache? viewports = context == null ? null
            : s_viewports.GetValue(visual, static _ => new Viewports()).For(context);
        viewports?.BeginFrame();
        using var sink = new ProGpuCompositionCommandSink(drawing, context, viewports);
        ((IWpfNativeTransformCommandSink)sink).PushNativeTransform(transform);
        _renderer.ReplaySubtree(visual, sink, resources: null, _images, includePortablePopupRoots: true);
        sink.Pop();
        // What this recording did not use has left the tree.
        viewports?.EndFrame(s_noBranches);
        return true;
    }

    private sealed class Viewports
    {
        private ProGpuWgpuContext? _context;
        private WpfViewport3DTextureCache? _cache;

        internal WpfViewport3DTextureCache For(ProGpuWgpuContext context)
        {
            if (!ReferenceEquals(_context, context))
            {
                _cache?.Dispose();
                _cache = new WpfViewport3DTextureCache(context);
                _context = context;
            }

            return _cache!;
        }
    }
}
