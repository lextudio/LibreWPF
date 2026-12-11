using System;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Text;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

// Within the namespace: WPF has types of the same names there.
using CubicBezierSegment = global::ProGPU.Vector.CubicBezierSegment;
using LineSegment = global::ProGPU.Vector.LineSegment;
using PathFigure = global::ProGPU.Vector.PathFigure;
using PathGeometry = global::ProGPU.Vector.PathGeometry;
using PathSegment = global::ProGPU.Vector.PathSegment;
using QuadraticBezierSegment = global::ProGPU.Vector.QuadraticBezierSegment;

/// <summary>
/// A small picture drawn by the processor, for the parts of a window's frame: they change rarely, and a surface of
/// their own on the graphics card would cost more than it draws.
/// </summary>
internal sealed class WaylandPicture
{
    internal WaylandPicture(int width, int height)
    {
        Width = width;
        Height = height;
        Pixels = new uint[width * height];
    }

    internal int Width { get; }
    internal int Height { get; }

    /// <summary>Premultiplied 0xAARRGGBB, which is <c>WL_SHM_FORMAT_ARGB8888</c>.</summary>
    internal uint[] Pixels { get; }

    internal void Blend(int x, int y, uint color, float coverage)
    {
        float alpha = (color >> 24) / 255f * Math.Clamp(coverage, 0, 1);
        if (alpha <= 0)
        {
            return;
        }

        ref uint pixel = ref Pixels[y * Width + x];
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            float source = shift == 24 ? 255 : (color >> shift) & 0xff;
            float value = source * alpha + ((pixel >> shift) & 0xff) * (1 - alpha);
            result |= (uint)Math.Clamp((int)(value + 0.5f), 0, 255) << shift;
        }

        pixel = result;
    }

    /// <summary>
    /// Fills closed polygons with exact area coverage. Contours of opposite direction cut holes; overlapping ones of
    /// the same direction do not add up.
    /// </summary>
    internal void Fill(IEnumerable<IReadOnlyList<Vector2>> polygons, uint color)
    {
        // For each pixel, how much the coverage changes from its left neighbour to it.
        int stride = Width + 2;
        var changes = new float[stride * Height];
        foreach (IReadOnlyList<Vector2> polygon in polygons)
        {
            for (int i = 0; i < polygon.Count; i++)
            {
                AddEdge(changes, stride, polygon[i], polygon[(i + 1) % polygon.Count]);
            }
        }

        for (int y = 0; y < Height; y++)
        {
            float sum = 0;
            for (int x = 0; x < Width; x++)
            {
                sum += changes[y * stride + x];
                if (Math.Abs(sum) > 1f / 512)
                {
                    Blend(x, y, color, Math.Abs(sum));
                }
            }
        }
    }

    private void AddEdge(float[] changes, int stride, Vector2 from, Vector2 to)
    {
        if (from.Y == to.Y)
        {
            return;
        }

        float direction = 1;
        if (from.Y > to.Y)
        {
            (from, to) = (to, from);
            direction = -1;
        }

        float slope = (to.X - from.X) / (to.Y - from.Y);
        for (int row = Math.Max(0, (int)MathF.Floor(from.Y)); row < Math.Min(Height, (int)MathF.Ceiling(to.Y)); row++)
        {
            float top = Math.Max(row, from.Y);
            float bottom = Math.Min(row + 1, to.Y);
            float height = (bottom - top) * direction;
            // What is left of the picture covers it from the first column on, what is right of it not at all.
            float a = Math.Clamp(from.X + (top - from.Y) * slope, 0, Width);
            float b = Math.Clamp(from.X + (bottom - from.Y) * slope, 0, Width);
            (float left, float right) = a < b ? (a, b) : (b, a);
            int first = (int)left;
            int last = (int)right;
            int start = row * stride;
            if (first == last)
            {
                float covered = height * (1 - ((left + right) / 2 - first));
                changes[start + first] += covered;
                changes[start + first + 1] += height - covered;
                continue;
            }

            // The covered area of the pixels up to each column, whose differences are the changes.
            float perUnit = height / (right - left);
            float before = 0;
            for (int column = first; column <= last; column++)
            {
                float l = Math.Max(left, column);
                float r = Math.Min(right, column + 1);
                float crossed = (r - l) * perUnit;
                float area = perUnit * (l - left) + crossed * (column + 1 - (l + r) / 2);
                changes[start + column] += area - before;
                before = area;
            }

            changes[start + last + 1] += height - before;
        }
    }

    internal static Vector2[] Rectangle(float x, float y, float width, float height, bool hole = false)
    {
        Vector2[] points = [new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)];
        if (hole)
        {
            Array.Reverse(points);
        }

        return points;
    }

    internal static Vector2[] Circle(Vector2 center, float radius)
    {
        var points = new Vector2[32];
        for (int i = 0; i < points.Length; i++)
        {
            (float sin, float cos) = MathF.SinCos(i * MathF.Tau / points.Length);
            points[i] = center + new Vector2(cos, sin) * radius;
        }

        return points;
    }

    internal static Vector2[] Line(Vector2 from, Vector2 to, float thickness)
    {
        Vector2 side = Vector2.Normalize(new Vector2(from.Y - to.Y, to.X - from.X)) * (thickness / 2);
        return [from + side, to + side, to - side, from - side];
    }

    /// <summary>Draws one line of text centred in the given space, shortened when it does not fit.</summary>
    internal void DrawText(string text, TtfFont font, float size, float left, float right, float middle, uint color)
    {
        float space = right - left;
        if (space < size || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        text = text.ReplaceLineEndings(" ");
        var layout = new TextLayout(text, font, size);
        for (int length = text.Length; layout.MeasuredSize.X > space;)
        {
            length = Math.Min(length - 1, (int)(length * space / layout.MeasuredSize.X));
            if (length <= 0)
            {
                return;
            }

            if (char.IsHighSurrogate(text[length - 1]))
            {
                length--;
            }

            layout = new TextLayout(text[..length].TrimEnd() + "…", font, size);
        }

        // Centred by the height of capitals, as the eye does; fonts differ in what they leave above and below.
        PathGeometry capital = TextOutlineGeometry.Create(new TextLayout("H", font, size), default);
        float offset = capital.TryGetBounds(out Vector2 min, out Vector2 max)
            ? middle - (min.Y + max.Y) / 2
            : middle - size / 2;
        var origin = new Vector2(MathF.Round(left + (space - layout.MeasuredSize.X) / 2), MathF.Round(offset));
        Fill(Flatten(TextOutlineGeometry.Create(layout, origin)), color);
    }

    private static IEnumerable<IReadOnlyList<Vector2>> Flatten(PathGeometry geometry)
    {
        const int steps = 6;
        foreach (PathFigure figure in geometry.Figures)
        {
            var points = new List<Vector2> { figure.StartPoint };
            foreach (PathSegment segment in figure.Segments)
            {
                Vector2 start = points[^1];
                switch (segment)
                {
                    case LineSegment line:
                        points.Add(line.Point);
                        break;
                    case QuadraticBezierSegment curve:
                        for (int i = 1; i <= steps; i++)
                        {
                            float t = i / (float)steps;
                            points.Add(Vector2.Lerp(
                                Vector2.Lerp(start, curve.ControlPoint, t),
                                Vector2.Lerp(curve.ControlPoint, curve.Point, t), t));
                        }

                        break;
                    case CubicBezierSegment curve:
                        for (int i = 1; i <= steps; i++)
                        {
                            float t = i / (float)steps;
                            Vector2 middle = Vector2.Lerp(curve.ControlPoint1, curve.ControlPoint2, t);
                            points.Add(Vector2.Lerp(
                                Vector2.Lerp(Vector2.Lerp(start, curve.ControlPoint1, t), middle, t),
                                Vector2.Lerp(middle, Vector2.Lerp(curve.ControlPoint2, curve.Point, t), t), t));
                        }

                        break;
                }
            }

            yield return points;
        }
    }
}
