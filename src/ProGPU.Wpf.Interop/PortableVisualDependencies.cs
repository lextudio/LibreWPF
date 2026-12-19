namespace ProGPU.Wpf.Interop;

/// <summary>
/// The objects a visual's own state refers to, for a caller that follows references and needs nothing else.
/// </summary>
/// <remarks>
/// <see cref="IPortableVisualStateSource"/> answers with a new <see cref="PortableVisualState"/> and boxes five
/// enum values into it. The renderer's subscription walk asks every visual of the window on every frame and
/// reads only these references, so that was most of what the walk allocated. This answer allocates nothing.
/// </remarks>
public interface IPortableVisualDependencySource
{
    void GetPortableVisualDependencies(out PortableVisualDependencies dependencies);
}

/// <summary>The same references <see cref="PortableVisualState"/> carries; null where the visual has none.</summary>
public readonly struct PortableVisualDependencies
{
    public PortableVisualDependencies(
        object? transform,
        object? clip,
        object? opacityMask,
        object? effect,
        object? bitmapEffect,
        object? bitmapEffectInput,
        object? cacheMode)
    {
        Transform = transform;
        Clip = clip;
        OpacityMask = opacityMask;
        Effect = effect;
        BitmapEffect = bitmapEffect;
        BitmapEffectInput = bitmapEffectInput;
        CacheMode = cacheMode;
    }

    public object? Transform { get; }

    public object? Clip { get; }

    public object? OpacityMask { get; }

    public object? Effect { get; }

    public object? BitmapEffect { get; }

    public object? BitmapEffectInput { get; }

    public object? CacheMode { get; }
}

/// <summary>
/// The layout clip <see cref="PortableVisualLayoutState.LayoutClip"/> carries, without the state object around it.
/// </summary>
public interface IPortableVisualLayoutClipSource
{
    object? GetPortableVisualLayoutClip();
}
