namespace ProGPU.Wpf.Interop;

public interface IPortableVideoDrawingStateSource
{
    bool TryGetPortableVideoDrawingState(out PortableVideoDrawingState state);
}

/// <summary>What a VideoDrawing draws.</summary>
/// <param name="Player">The player whose picture is drawn, an <see cref="IPortableMediaPlayerSource"/>, or null.</param>
/// <param name="Rect">Where it is drawn, or null if that is empty or not finite.</param>
public readonly record struct PortableVideoDrawingState(object? Player, PortableRect? Rect);
