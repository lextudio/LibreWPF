using ProGPU.Wpf.Interop;
using ProGpuCubicBezierSegment = global::ProGPU.Vector.CubicBezierSegment;
using ProGpuLineSegment = global::ProGPU.Vector.LineSegment;
using ProGpuPathGeometry = global::ProGPU.Vector.PathGeometry;
using ProGpuQuadraticBezierSegment = global::ProGPU.Vector.QuadraticBezierSegment;

namespace System.Windows.Media.ProGPU.Composition;

// Glyph outlines for renderers that draw portable text as geometry (the Windows MIL path).
internal sealed partial class WpfPortableTextFormatting : IPortableGlyphOutlineProvider
{
    internal static void EnsureGlyphOutlineProviderRegistered() => PortableWpfServiceRegistry.EnsureGlyphOutlineProvider(Default);

    public bool TryGetGlyphOutline(PortableTextFont font, ushort glyphIndex, List<PortableGlyphOutlineVerb> verbs, List<float> points)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(verbs);
        ArgumentNullException.ThrowIfNull(points);

        ProGpuPathGeometry outline = _fonts.GetValue(font, static f => new(f)).RenderFont.GetGlyphOutline(glyphIndex);
        if (outline == null)
        {
            return false;
        }

        int startVerbs = verbs.Count;
        foreach (global::ProGPU.Vector.PathFigure figure in outline.Figures)
        {
            verbs.Add(PortableGlyphOutlineVerb.MoveTo);
            points.Add(figure.StartPoint.X);
            points.Add(figure.StartPoint.Y);

            foreach (global::ProGPU.Vector.PathSegment segment in figure.Segments)
            {
                switch (segment)
                {
                    case ProGpuLineSegment line:
                        verbs.Add(PortableGlyphOutlineVerb.LineTo);
                        points.Add(line.Point.X);
                        points.Add(line.Point.Y);
                        break;
                    case ProGpuQuadraticBezierSegment quad:
                        verbs.Add(PortableGlyphOutlineVerb.QuadraticTo);
                        points.Add(quad.ControlPoint.X);
                        points.Add(quad.ControlPoint.Y);
                        points.Add(quad.Point.X);
                        points.Add(quad.Point.Y);
                        break;
                    case ProGpuCubicBezierSegment cubic:
                        verbs.Add(PortableGlyphOutlineVerb.CubicTo);
                        points.Add(cubic.ControlPoint1.X);
                        points.Add(cubic.ControlPoint1.Y);
                        points.Add(cubic.ControlPoint2.X);
                        points.Add(cubic.ControlPoint2.Y);
                        points.Add(cubic.Point.X);
                        points.Add(cubic.Point.Y);
                        break;
                    default:
                        // Font outlines are lines and Bezier curves only; anything else is skipped.
                        break;
                }
            }

            verbs.Add(PortableGlyphOutlineVerb.Close);
        }

        return verbs.Count > startVerbs;
    }
}
