namespace ProGPU.Wpf.Interop;

/// <summary>A step of a glyph outline. MoveTo and LineTo take one point, QuadraticTo two, CubicTo three, Close none.</summary>
public enum PortableGlyphOutlineVerb : byte
{
    MoveTo,
    LineTo,
    QuadraticTo,
    CubicTo,
    Close,
}

/// <summary>
/// Glyph outlines from the portable font engine, for renderers that draw text as geometry (the Windows MIL
/// path has no DirectWrite font face for a portable font). Coordinates are font design units, y axis up.
/// </summary>
public interface IPortableGlyphOutlineProvider
{
    /// <summary>
    /// Appends the outline of one glyph: a verb per step and its points as x, y pairs. False when the glyph
    /// has no outline (a space, or a glyph the engine cannot read).
    /// </summary>
    bool TryGetGlyphOutline(PortableTextFont font, ushort glyphIndex, List<PortableGlyphOutlineVerb> verbs, List<float> points);
}

public static partial class PortableWpfServiceRegistry
{
    private static readonly PortableDefaultServiceSlot<IPortableGlyphOutlineProvider> s_glyphOutlineProvider = new();

    public static bool TryGetGlyphOutlineProvider(out IPortableGlyphOutlineProvider service)
    {
        service = s_glyphOutlineProvider.Current!;
        return service != null;
    }

    /// <summary>Replaces the explicit override; disposal reveals the installed default, if any.</summary>
    public static IDisposable RegisterGlyphOutlineProvider(IPortableGlyphOutlineProvider service) => s_glyphOutlineProvider.Register(service);

    /// <summary>Installs a default without overriding an explicit provider; performs no font work.</summary>
    public static void EnsureGlyphOutlineProvider(IPortableGlyphOutlineProvider service) => s_glyphOutlineProvider.EnsureDefault(service);
}
