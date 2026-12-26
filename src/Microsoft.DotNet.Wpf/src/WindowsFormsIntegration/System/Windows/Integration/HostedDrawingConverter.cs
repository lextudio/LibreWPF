// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable disable

extern alias ProGpuGraphics;

using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Text;

// The unit tests compile this file next to a global using of System.Drawing.
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;

// PresentationCore, whose internals this assembly sees, has types with the names of ProGPU's paths as well.
using V = ProGpuGraphics::ProGPU.Vector;

namespace System.Windows.Forms.Integration
{
    /// <summary>
    ///     Turns what hosted controls have painted (LibreWinForms records it as ProGPU commands) into WPF drawing calls.
    ///     The native Windows renderer draws those itself: it cannot read a ProGPU texture, and ProGPU would first have
    ///     to compile its shaders, which takes seconds on a machine without a graphics card.
    /// </summary>
    internal static class HostedDrawingConverter
    {
        // Pictures of controls are mostly icons that never change; Generation counts the changes of a texture.
        private sealed record TextureImage(uint Generation, BitmapSource Image);

        private static readonly ConditionalWeakTable<GpuTexture, TextureImage> s_images = new();
        private static readonly ConditionalWeakTable<TtfFont, Dictionary<StyleSimulations, GlyphTypeface>> s_typefaces = new();

        /// <summary>
        ///     Null when the painting needs something WPF drawing cannot express (another blend mode, an image effect,
        ///     a mesh); the caller then has ProGPU paint it.
        /// </summary>
        internal static DrawingGroup TryConvert(ProGPU.Scene.DrawingContext painting)
        {
            var drawing = new DrawingGroup();
            int open = 0;
            bool replaces = false;
            using System.Windows.Media.DrawingContext target = drawing.Open();
            foreach (RenderCommand command in painting.Commands)
            {
                switch (command.Type)
                {
                    case RenderCommandType.PopClip:
                    case RenderCommandType.PopGeometryClip:
                    case RenderCommandType.PopOpacity:
                        target.Pop();
                        open--;
                        continue;
                    case RenderCommandType.PushOpacity:
                        target.PushOpacity(command.FontSize);
                        open++;
                        continue;
                    case RenderCommandType.PushClip:
                        target.PushClip(new RectangleGeometry(ToRect(command.Rect), 0, 0, ToTransform(command.Transform)));
                        open++;
                        continue;
                    case RenderCommandType.PushGeometryClip:
                        if (ToGeometry(command.Path) is not { } clip)
                        {
                            return null;
                        }

                        clip.Transform = ToTransform(command.Transform);
                        target.PushClip(clip);
                        open++;
                        continue;
                    // Replacing what lies below is the same as painting over it as long as the brush is opaque.
                    case RenderCommandType.PushBlendMode when command.IntParam is (int)GpuBlendMode.Src or (int)GpuBlendMode.SrcOver:
                        replaces = command.IntParam == (int)GpuBlendMode.Src;
                        continue;
                    case RenderCommandType.PopBlendMode:
                        replaces = false;
                        continue;
                }

                if (replaces && !(command.Pen == null && command.Brush is V.SolidColorBrush { Opacity: 1, Color.W: 1 }))
                {
                    return null;
                }

                Transform transform = ToTransform(command.Transform);
                if (transform != null)
                {
                    target.PushTransform(transform);
                }

                if (!Draw(target, command))
                {
                    return null;
                }

                if (transform != null)
                {
                    target.Pop();
                }
            }

            for (; open > 0; open--)
            {
                target.Pop();
            }

            return drawing;
        }

        private static bool Draw(System.Windows.Media.DrawingContext target, in RenderCommand command)
        {
            Brush brush = null;
            if (command.Type != RenderCommandType.DrawTexture && command.Brush != null && (brush = ToBrush(command.Brush)) == null)
            {
                return false;
            }

            Pen pen = null;
            if (command.Pen != null && (pen = ToPen(command.Pen, command.Transform)) == null)
            {
                return false;
            }

            switch (command.Type)
            {
                case RenderCommandType.DrawRect:
                    target.DrawRectangle(brush, pen, ToRect(command.Rect));
                    return true;
                case RenderCommandType.DrawEllipse:
                    target.DrawEllipse(brush, pen, ToPoint(command.Position2), command.RadiusX, command.RadiusY);
                    return true;
                case RenderCommandType.DrawCircle:
                    target.DrawEllipse(brush, pen, ToPoint(command.Position2), command.RadiusX, command.RadiusX);
                    return true;
                case RenderCommandType.DrawLine:
                    target.DrawLine(pen, ToPoint(command.Position), ToPoint(command.Position2));
                    return true;
                case RenderCommandType.DrawPath:
                    if (ToGeometry(command.Path) is not { } geometry)
                    {
                        return false;
                    }

                    target.DrawGeometry(brush, pen, geometry);
                    return true;
                case RenderCommandType.DrawText:
                    return DrawText(target, command, brush);
                case RenderCommandType.DrawGlyphRun:
                    return DrawGlyphs(target, command, brush, command.Font, command.GlyphIndices, command.GlyphPositions,
                        command.GlyphRangeStart, command.GlyphRangeCount);
                case RenderCommandType.DrawTexture:
                    return DrawTexture(target, command);
                default:
                    return false;
            }
        }

        private static bool DrawText(System.Windows.Media.DrawingContext target, in RenderCommand command, Brush brush)
        {
            if (command.Rotation != 0)
            {
                return false;
            }

            var layout = new TextLayout(command.Text, command.Font, command.FontSize,
                command.Rect.Width > 0 ? command.Rect.Width : float.PositiveInfinity, command.TextAlignment,
                shapingOptions: command.TextShapingOptions);
            for (int start = 0; start < layout.Glyphs.Count;)
            {
                TtfFont font = layout.Glyphs[start].Font;
                int end = start + 1;
                while (end < layout.Glyphs.Count && ReferenceEquals(font, layout.Glyphs[end].Font))
                {
                    end++;
                }

                var glyphs = new ushort[end - start];
                var positions = new Vector2[glyphs.Length];
                for (int i = 0; i < glyphs.Length; i++)
                {
                    glyphs[i] = layout.Glyphs[start + i].GlyphIndex;
                    positions[i] = layout.Glyphs[start + i].Position;
                }

                if (!DrawGlyphs(target, command, brush, font, glyphs, positions, 0, glyphs.Length))
                {
                    return false;
                }

                start = end;
            }

            return true;
        }

        private static bool DrawGlyphs(System.Windows.Media.DrawingContext target, in RenderCommand command, Brush brush,
            TtfFont font, ushort[] glyphs, Vector2[] positions, int start, int count)
        {
            if (count == 0)
            {
                return true;
            }

            if (command.HasFontTransform || command.TextRenderingMode == ProGPU.Scene.TextRenderingMode.Aliased)
            {
                return false;
            }

            StyleSimulations simulations = (command.IsBold ? StyleSimulations.BoldSimulation : 0)
                | (command.IsItalic ? StyleSimulations.ItalicSimulation : 0);
            if (GetTypeface(font, simulations) is { } typeface)
            {
                var indices = new ushort[count];
                var advances = new double[count];
                var offsets = new Point[count];
                Vector2 first = positions[start];
                for (int i = 0; i < count; i++)
                {
                    indices[i] = glyphs[start + i];
                    Vector2 position = positions[start + i] - first;
                    offsets[i] = new Point(position.X, -position.Y);
                }

                target.DrawGlyphRun(brush, new GlyphRun(typeface, 0, false, command.FontSize, 1f, indices,
                    ToPoint(command.Position + first), advances, offsets, null, null, null, null, null));
                return true;
            }

            // A font that did not come from a file: its outlines, with the italic slant and the bold copy ProGPU draws.
            float scale = command.FontSize / font.UnitsPerEm;
            for (int i = start; i < start + count; i++)
            {
                if (font.GetGlyphOutline(glyphs[i]) is not { } outline)
                {
                    continue;
                }

                Vector2 origin = command.Position + positions[i];
                for (int pass = command.IsBold ? 1 : 0; pass >= 0; pass--)
                {
                    if (ToGeometry(outline) is not { } geometry)
                    {
                        return false;
                    }

                    geometry.Transform = new MatrixTransform(scale, 0, (command.IsItalic ? 0.22 : 0) * scale, -scale,
                        origin.X + pass * 0.035 * command.FontSize, origin.Y);
                    target.DrawGeometry(brush, null, geometry);
                }
            }

            return true;
        }

        private static GlyphTypeface GetTypeface(TtfFont font, StyleSimulations simulations)
        {
            if (font.FilePath == null || font.IsVariableFont || font.HasColorGlyphs || font.HasBitmapGlyphs)
            {
                return null;
            }

            Dictionary<StyleSimulations, GlyphTypeface> typefaces = s_typefaces.GetOrCreateValue(font);
            if (!typefaces.TryGetValue(simulations, out GlyphTypeface typeface))
            {
                try
                {
                    var file = new UriBuilder(new Uri(font.FilePath));
                    if (font.FaceIndex > 0)
                    {
                        file.Fragment = font.FaceIndex.ToString(Globalization.CultureInfo.InvariantCulture);
                    }

                    typeface = new GlyphTypeface(file.Uri, simulations);
                }
                catch (Exception e) when (e is IO.IOException or FormatException or NotSupportedException or UnauthorizedAccessException)
                {
                }

                typefaces.Add(simulations, typeface);
            }

            return typeface;
        }

        private static bool DrawTexture(System.Windows.Media.DrawingContext target, in RenderCommand command)
        {
            GpuTexture texture = command.Texture;
            if (texture == null || command.HasImageEffect || command.HasTextureDestinationQuad || command.TexturePatches != null
                || command.RasterOperation.IsEnabled || command.Rect.IsEmpty)
            {
                return false;
            }

            BitmapSource image = GetImage(texture);
            if (image == null)
            {
                return false;
            }

            Rect rect = ToRect(command.Rect);
            Rect source = command.SrcRect.IsEmpty ? new Rect(0, 0, image.PixelWidth, image.PixelHeight) : ToRect(command.SrcRect);
            bool whole = source == new Rect(0, 0, image.PixelWidth, image.PixelHeight);
            if (command.HasTextureOpacity)
            {
                target.PushOpacity(command.TextureOpacity);
            }

            if (whole)
            {
                target.DrawImage(image, rect);
            }
            else
            {
                double x = rect.Width / source.Width, y = rect.Height / source.Height;
                target.PushClip(new RectangleGeometry(rect));
                target.DrawImage(image, new Rect(rect.X - source.X * x, rect.Y - source.Y * y, image.PixelWidth * x, image.PixelHeight * y));
                target.Pop();
            }

            if (command.HasTextureOpacity)
            {
                target.Pop();
            }

            return true;
        }

        private static BitmapSource GetImage(GpuTexture texture)
        {
            if (s_images.TryGetValue(texture, out TextureImage known) && known.Generation == texture.Generation)
            {
                return known.Image;
            }

            if (ReadPixels(texture) is not { } pixels)
            {
                return null;
            }

            int width = (int)texture.Width;
            BitmapSource image = BitmapSource.Create(width, (int)texture.Height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
            image.Freeze();
            s_images.AddOrUpdate(texture, new TextureImage(texture.Generation, image));
            return image;
        }

        /// <summary>The pixels of a texture as WPF's Pbgra32; null for a format that no control paints.</summary>
        internal static byte[] ReadPixels(GpuTexture texture)
        {
            if (texture.Format != Silk.NET.WebGPU.TextureFormat.Rgba8Unorm || texture.DepthOrArrayLayers != 1)
            {
                return null;
            }

            byte[] pixels = texture.ReadPixels();
            bool straight = texture.AlphaMode == GpuTextureAlphaMode.Straight;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int alpha = straight ? pixels[i + 3] : 255;
                byte red = (byte)((pixels[i] * alpha + 127) / 255);
                pixels[i + 1] = (byte)((pixels[i + 1] * alpha + 127) / 255);
                pixels[i] = (byte)((pixels[i + 2] * alpha + 127) / 255);
                pixels[i + 2] = red;
            }

            return pixels;
        }

        private static Brush ToBrush(V.Brush source)
        {
            Brush brush = source switch
            {
                V.SolidColorBrush solid => new SolidColorBrush(ToColor(solid.Color)),
                V.LinearGradientBrush { SpreadMethod: not V.GradientSpreadMethod.Decal } linear => new LinearGradientBrush(ToStops(linear.Stops),
                    ToPoint(linear.StartPoint), ToPoint(linear.EndPoint))
                {
                    MappingMode = BrushMappingMode.Absolute,
                    SpreadMethod = (GradientSpreadMethod)linear.SpreadMethod,
                    ColorInterpolationMode = linear.ColorInterpolationMode == V.GradientColorInterpolationMode.ScRgbLinearInterpolation
                        ? ColorInterpolationMode.ScRgbLinearInterpolation : ColorInterpolationMode.SRgbLinearInterpolation,
                },
                V.TilePatternBrush pattern => ToPattern(pattern),
                _ => null,
            };
            if (brush == null)
            {
                return null;
            }

            if (source is V.LinearGradientBrush gradient && !gradient.CoordinateTransform.IsIdentity)
            {
                // ProGPU keeps the way from the drawing to the gradient, WPF wants the way back.
                if (!Matrix4x4.Invert(gradient.CoordinateTransform, out Matrix4x4 back))
                {
                    return null;
                }

                brush.Transform = ToTransform(back) ?? Transform.Identity;
            }

            brush.Opacity = source.Opacity;
            brush.Freeze();
            return brush;
        }

        private static ImageBrush ToPattern(V.TilePatternBrush pattern)
        {
            var pixels = new uint[64];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color color = ToColor(pattern.IsForegroundPixel(i & 7, i >> 3) ? pattern.ForegroundColor : pattern.BackgroundColor);
                pixels[i] = (uint)(color.A << 24 | color.R << 16 | color.G << 8 | color.B);
            }

            var brush = new ImageBrush(BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgra32, null, pixels, 32))
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(pattern.Origin.X, pattern.Origin.Y, 8, 8),
                Stretch = Stretch.Fill,
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.NearestNeighbor);
            return brush;
        }

        private static GradientStopCollection ToStops(V.GradientStop[] stops)
        {
            var result = new GradientStopCollection(stops.Length);
            foreach (V.GradientStop stop in stops)
            {
                result.Add(new GradientStop(ToColor(stop.Color), stop.Offset));
            }

            return result;
        }

        private static Pen ToPen(V.Pen source, in Matrix4x4 transform)
        {
            if (ToBrush(source.Brush) is not { } brush)
            {
                return null;
            }

            double thickness = source.IsHairline ? 1 : source.Thickness;
            if ((source.IsHairline || source.IsFixed) && ToTransform(transform) is { } scaled)
            {
                // These widths do not grow with the drawing.
                double scale = Math.Sqrt(Math.Abs(scaled.Value.Determinant));
                thickness = scale > 0 ? thickness / scale : 0;
            }

            var pen = new Pen(brush, Math.Max(0, thickness))
            {
                LineJoin = source.LineJoin switch
                {
                    V.PenLineJoin.Bevel => PenLineJoin.Bevel,
                    V.PenLineJoin.Round => PenLineJoin.Round,
                    _ => PenLineJoin.Miter,
                },
                MiterLimit = Math.Max(1, source.MiterLimit),
                StartLineCap = (PenLineCap)source.StartLineCap,
                EndLineCap = (PenLineCap)source.EndLineCap,
                DashCap = (PenLineCap)source.DashCap,
            };
            if (source.HasDashPattern)
            {
                pen.DashStyle = new DashStyle(source.DashArray, source.DashOffset);
            }

            pen.Freeze();
            return pen;
        }

        private static Geometry ToGeometry(V.PathGeometry source)
        {
            if (source == null)
            {
                return null;
            }

            if (source.IsCombined)
            {
                Geometry first = ToGeometry(source.PathA), second = ToGeometry(source.PathB);
                return first == null || second == null ? null : source.Op switch
                {
                    0 => new CombinedGeometry(GeometryCombineMode.Exclude, first, second),
                    1 => new CombinedGeometry(GeometryCombineMode.Intersect, first, second),
                    2 => new CombinedGeometry(GeometryCombineMode.Union, first, second),
                    3 => new CombinedGeometry(GeometryCombineMode.Xor, first, second),
                    4 => new CombinedGeometry(GeometryCombineMode.Exclude, second, first),
                    _ => null,
                };
            }

            var geometry = new StreamGeometry
            {
                FillRule = source.FillRule == V.FillRule.EvenOdd ? FillRule.EvenOdd : FillRule.Nonzero,
            };
            using StreamGeometryContext target = geometry.Open();
            foreach (V.PathFigure figure in source.Figures)
            {
                target.BeginFigure(ToPoint(figure.StartPoint), figure.IsFilled, figure.IsClosed);
                foreach (V.PathSegment segment in figure.Segments)
                {
                    bool stroked = segment.IsStroked, smooth = segment.IsSmoothJoin;
                    switch (segment)
                    {
                        case V.LineSegment line:
                            target.LineTo(ToPoint(line.Point), stroked, smooth);
                            break;
                        case V.QuadraticBezierSegment curve:
                            target.QuadraticBezierTo(ToPoint(curve.ControlPoint), ToPoint(curve.Point), stroked, smooth);
                            break;
                        case V.CubicBezierSegment curve:
                            target.BezierTo(ToPoint(curve.ControlPoint1), ToPoint(curve.ControlPoint2), ToPoint(curve.Point), stroked, smooth);
                            break;
                        case V.ArcSegment arc:
                            target.ArcTo(ToPoint(arc.Point), new Size(Math.Abs(arc.Size.X), Math.Abs(arc.Size.Y)), arc.RotationAngle, arc.IsLargeArc,
                                arc.SweepDirection == V.SweepDirection.Clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                                stroked, smooth);
                            break;
                        default:
                            return null;
                    }
                }
            }

            return geometry;
        }

        private static Transform ToTransform(in Matrix4x4 m) =>
            // A command without a transform carries zeros.
            m == default || m.IsIdentity ? null : new MatrixTransform(m.M11, m.M12, m.M21, m.M22, m.M41, m.M42);

        private static Point ToPoint(Vector2 point) => new(point.X, point.Y);

        private static Rect ToRect(ProGPU.Scene.Rect rect) => new(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height));

        private static Color ToColor(Vector4 color)
        {
            return Color.FromArgb(ToByte(color.W), ToByte(color.X), ToByte(color.Y), ToByte(color.Z));

            static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
        }
    }
}
