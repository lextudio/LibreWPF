using System.Numerics;

namespace ProGPU.Wpf.Interop;

/// <summary>
/// Writes a WPF visual subtree into the drawing of another UI framework that draws with ProGPU as well (what
/// <c>ElementHost</c> needs in a Windows Forms form).
/// </summary>
public interface IPortableVisualRecorder
{
    /// <summary>
    /// Adds what <paramref name="visual"/> (a <c>System.Windows.Media.Visual</c>) draws now to
    /// <paramref name="nativeDrawingContext"/> (a <c>ProGPU.Scene.DrawingContext</c>; both are passed as
    /// <see cref="object"/> so that this assembly references neither). The layout has to be up to date.
    /// <paramref name="transform"/> takes the units of the visual to those of the drawing. Nothing is retained.
    /// </summary>
    /// <returns><see langword="false"/> when the drawing is not one of ProGPU; then nothing was added.</returns>
    bool TryRecord(object visual, object nativeDrawingContext, Matrix4x4 transform);
}

public static partial class PortableWpfServiceRegistry
{
    private static readonly PortableDefaultServiceSlot<IPortableVisualRecorder> s_visualRecorder = new();

    public static bool TryGetVisualRecorder(out IPortableVisualRecorder service)
    {
        service = s_visualRecorder.Current!;
        return service != null;
    }

    /// <summary>Replaces the explicit override; disposal reveals the installed default, if any.</summary>
    public static IDisposable RegisterVisualRecorder(IPortableVisualRecorder service) => s_visualRecorder.Register(service);

    /// <summary>Installs a default without overriding an explicit provider; performs no native work.</summary>
    public static void EnsureVisualRecorder(IPortableVisualRecorder service) => s_visualRecorder.EnsureDefault(service);
}
