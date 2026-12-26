// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

extern alias ProGpuGraphics;

using System.IO;
using System.Numerics;
using System.Windows.Media;
using ProGPU.Scene;
using ProGPU.Text;

using V = ProGpuGraphics::ProGPU.Vector;

namespace System.Windows.Forms.Integration;

public sealed class HostedDrawingConverterTests
{
    private static readonly V.SolidColorBrush s_red = new(new Vector4(1, 0, 0, 1));

    [Fact]
    public void TryConvert_KeepsWhatAControlPaints()
    {
        var font = new TtfFont(Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "Inter-Medium.ttf"));
        var clip = new V.PathGeometry { IsCombined = true, Op = 1, PathA = Box(0, 0, 50, 50), PathB = Box(20, 20, 50, 50) };
        var painting = new ProGPU.Scene.DrawingContext();
        painting.PushClip(new ProGPU.Scene.Rect(0, 0, 100, 100));
        painting.DrawRectangle(s_red, null, new ProGPU.Scene.Rect(1, 2, 3, 4), Matrix4x4.CreateTranslation(10, 20, 0));
        painting.DrawPath(null, new V.Pen(s_red, 2), Box(5, 5, 10, 10));
        painting.DrawGlyphRun([font.GetGlyphIndex('A'), font.GetGlyphIndex('B')], [new Vector2(2, 0), new Vector2(12, 3)], font, 16, s_red, new Vector2(30, 40));
        painting.PopClip();
        painting.PushGeometryClip(clip);
        painting.DrawRectangle(s_red, null, new ProGPU.Scene.Rect(0, 0, 100, 100));
        painting.PopGeometryClip();

        DrawingGroup drawing = HostedDrawingConverter.TryConvert(painting);

        drawing.Children.Should().HaveCount(2);
        var first = (DrawingGroup)drawing.Children[0];
        first.ClipGeometry.Should().BeOfType<RectangleGeometry>().Which.Rect.Should().Be(new Rect(0, 0, 100, 100));
        var moved = (DrawingGroup)first.Children[0];
        moved.Transform.Value.Should().Be(new Matrix(1, 0, 0, 1, 10, 20));
        var rectangle = (GeometryDrawing)moved.Children[0];
        ((RectangleGeometry)rectangle.Geometry).Rect.Should().Be(new Rect(1, 2, 3, 4));
        ((SolidColorBrush)rectangle.Brush).Color.Should().Be(Colors.Red);
        var path = (GeometryDrawing)first.Children[1];
        path.Brush.Should().BeNull();
        path.Pen.Thickness.Should().Be(2);
        GlyphRun text = ((GlyphRunDrawing)first.Children[2]).GlyphRun;
        text.BaselineOrigin.Should().Be(new Point(32, 40));
        text.GlyphOffsets.Should().Equal(new Point(0, 0), new Point(10, -3));
        text.FontRenderingEmSize.Should().Be(16);
        ((DrawingGroup)drawing.Children[1]).ClipGeometry.Should().BeOfType<CombinedGeometry>()
            .Which.GeometryCombineMode.Should().Be(GeometryCombineMode.Intersect);
    }

    [Fact]
    public void TryConvert_LeavesWhatWpfCannotDrawToProGpu()
    {
        var painting = new ProGPU.Scene.DrawingContext();
        painting.DrawRectangle(s_red, null, new ProGPU.Scene.Rect(0, 0, 10, 10));
        painting.Commands.Add(new RenderCommand { Type = RenderCommandType.DrawVertexMesh });

        HostedDrawingConverter.TryConvert(painting).Should().BeNull();
    }

    private static V.PathGeometry Box(float x, float y, float width, float height)
    {
        var figure = new V.PathFigure(new Vector2(x, y), isClosed: true);
        figure.Segments.Add(new V.LineSegment(new Vector2(x + width, y)));
        figure.Segments.Add(new V.LineSegment(new Vector2(x + width, y + height)));
        figure.Segments.Add(new V.LineSegment(new Vector2(x, y + height)));
        var path = new V.PathGeometry();
        path.Figures.Add(figure);
        return path;
    }
}
