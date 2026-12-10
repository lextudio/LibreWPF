// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;
using System.Windows.Media.Media3D;

namespace System.Windows.Media;

// The managed replacements of the native geometry utilities. They are called directly, so these tests also run where MIL is present.
public class PortableGeometryMathTests
{
    private const double Tolerance = 0.001;

    private static Pen Pen(double thickness, PenLineJoin join = PenLineJoin.Round, PenLineCap cap = PenLineCap.Round, params double[] dashes) =>
        new(Brushes.Black, thickness)
        {
            LineJoin = join, StartLineCap = cap, EndLineCap = cap, DashCap = cap,
            DashStyle = dashes.Length == 0 ? DashStyles.Solid : new DashStyle(dashes, 0),
        };

    private static PathGeometry Widen(Geometry geometry, Pen pen) =>
        PortableGeometryMath.Widen(geometry.GetPathGeometryData(), pen, Tolerance, ToleranceType.Absolute);

    private static List<Point[]> Polygons(PathGeometry geometry) => geometry.Figures.Select(figure =>
    {
        var points = new List<Point> { figure.StartPoint };
        foreach (PathSegment segment in figure.Segments)
        {
            points.AddRange(segment is PolyLineSegment lines ? lines.Points : [((LineSegment)segment).Point]);
        }

        return points.ToArray();
    }).ToList();

    private static int Winding(List<Point[]> polygons, Point point)
    {
        int winding = 0;
        foreach (Point[] polygon in polygons)
        {
            for (int i = 0; i < polygon.Length; i++)
            {
                Point a = polygon[i], b = polygon[(i + 1) % polygon.Length];
                if (a.Y <= point.Y != b.Y <= point.Y)
                {
                    double side = Vector.CrossProduct(b - a, point - a);
                    winding += a.Y <= point.Y ? (side > 0 ? 1 : 0) : (side < 0 ? -1 : 0);
                }
            }
        }

        return winding;
    }

    private static double Distance(List<Point[]> lines, bool isClosed, Point point)
    {
        double distance = double.PositiveInfinity;
        foreach (Point[] line in lines)
        {
            for (int i = 0; i < line.Length - (isClosed ? 0 : 1); i++)
            {
                Vector edge = line[(i + 1) % line.Length] - line[i];
                double t = edge.LengthSquared > 0 ? Math.Clamp((point - line[i]) * edge / edge.LengthSquared, 0, 1) : 0;
                distance = Math.Min(distance, (point - (line[i] + (edge * t))).Length);
            }
        }

        return distance;
    }

    private static double CoveredArea(PathGeometry geometry, Rect bounds, double step = 0.05)
    {
        List<Point[]> polygons = Polygons(geometry);
        int covered = 0;
        for (double y = bounds.Top + (step / 2); y < bounds.Bottom; y += step)
        {
            for (double x = bounds.Left + (step / 2); x < bounds.Right; x += step)
            {
                covered += Winding(polygons, new Point(x, y)) != 0 ? 1 : 0;
            }
        }

        return covered * step * step;
    }

    // ---- Flatten ---------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Flatten_KeepsTheCurveWithinTheTolerance_AndTheFlags()
    {
        var geometry = new PathGeometry(
            [
                new PathFigure(new Point(0, 0),
                    [
                        new BezierSegment(new Point(0, 100), new Point(100, 100), new Point(100, 0), isStroked: false),
                        new ArcSegment(new Point(200, 0), new Size(50, 50), 0, false, SweepDirection.Clockwise, isStroked: true),
                        new QuadraticBezierSegment(new Point(250, 50), new Point(300, 0), isStroked: true),
                    ], closed: true) { IsFilled = false },
            ], FillRule.Nonzero, new ScaleTransform(2, 2));
        PathGeometry flat = PortableGeometryMath.Flatten(geometry.GetPathGeometryData(), 0.1, ToleranceType.Absolute);

        PathFigure figure = Assert.Single(flat.Figures);
        Assert.Equal(FillRule.Nonzero, flat.FillRule);
        Assert.True(figure.IsClosed);
        Assert.False(figure.IsFilled);
        Assert.False(figure.Segments[0].IsStroked);
        Assert.True(figure.Segments[^1].IsStroked);
        Assert.True(flat.Transform == null || flat.Transform.Value.IsIdentity);
        Assert.Equal(new Point(600, 0), Polygons(flat)[0][^1]);

        List<Point[]> lines = Polygons(flat);
        Assert.InRange(lines[0].Length, 10, 200);
        for (double angle = 0.05; angle < Math.PI; angle += 0.1)
        {
            // Clockwise with y down from (200, 0) to (400, 0): over the top.
            Assert.InRange(Distance(lines, false, new Point(300 - (100 * Math.Cos(angle)), -100 * Math.Sin(angle))), 0, 0.13);
        }
    }

    [Fact]
    public void Flatten_OfACoordinateThatIsNotANumber_IsEmpty()
    {
        var geometry = new PathGeometry([new PathFigure(new Point(0, 0), [new LineSegment(new Point(double.NaN, 1), true)], false)]);
        Assert.Empty(PortableGeometryMath.Flatten(geometry.GetPathGeometryData(), 0.1, ToleranceType.Absolute).Figures);
        Assert.Empty(Widen(geometry, Pen(1)).Figures);
    }

    // ---- Length ----------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(-1, 0, 0, 1, 0)]
    [InlineData(0, 0, 0, 1, 0)]
    [InlineData(0.25, 10, 0, 1, 0)]
    [InlineData(0.5, 10, 10, 0, 1)]
    [InlineData(0.625, 5, 10, -1, 0)]
    [InlineData(1, 0, 0, 0, -1)]
    [InlineData(2, 0, 0, 0, -1)]
    public void PointAtLength_OfASquare(double fraction, double x, double y, double tangentX, double tangentY)
    {
        var square = new PathGeometry([new PathFigure(new Point(0, 0), [new PolyLineSegment([new(10, 0), new(10, 10), new(0, 10)], true)], true)]);
        PortableGeometryMath.GetPointAtLengthFraction(square.GetPathGeometryData(), fraction, out Point point, out Point tangent);

        Assert.Equal(x, point.X, 6);
        Assert.Equal(y, point.Y, 6);
        Assert.Equal(tangentX, tangent.X, 6);
        Assert.Equal(tangentY, tangent.Y, 6);
    }

    [Fact]
    public void PointAtLength_MovesEvenlyAlongACurve_AndAcrossFigures()
    {
        // The speed of this curve varies, and the velocity at its start is zero.
        var curve = new PathGeometry([new PathFigure(new Point(0, 0), [new BezierSegment(new Point(0, 0), new Point(100, 0), new Point(100, 100), true)], false)]);
        var points = new List<Point>();
        for (int i = 0; i <= 100; i++)
        {
            PortableGeometryMath.GetPointAtLengthFraction(curve.GetPathGeometryData(), i / 100.0, out Point point, out Point tangent);
            points.Add(point);
            Assert.Equal(1, ((Vector)tangent).Length, 6);
        }

        double[] steps = points.Zip(points.Skip(1), (a, b) => (b - a).Length).ToArray();
        Assert.InRange(steps.Max() - steps.Min(), 0, 0.01 * steps.Average());

        var two = new PathGeometry(
            [
                new PathFigure(new Point(0, 0), [new LineSegment(new Point(10, 0), true)], false),
                new PathFigure(new Point(50, 50), [new LineSegment(new Point(50, 80), true)], false),
            ]);
        PortableGeometryMath.GetPointAtLengthFraction(two.GetPathGeometryData(), 0.5, out Point across, out Point direction);
        Assert.Equal(new Point(50, 60), across);
        Assert.Equal(new Point(0, 1), direction);
    }

    [Fact]
    public void PointAtLength_OfAFigureWithoutLength_Throws()
    {
        var point = new PathGeometry([new PathFigure(new Point(5, 5), [new LineSegment(new Point(5, 5), true)], false)]);
        Assert.Throws<ArgumentException>(() => PortableGeometryMath.GetPointAtLengthFraction(point.GetPathGeometryData(), 0.5, out _, out _));
    }

    // ---- Widen -----------------------------------------------------------------------------------------------------------------------------------

    // With round joins and caps a stroke is exactly what lies within half the thickness of the path.
    [Theory]
    [InlineData("M0,0 L10,0 L10,10 L2,3", false, 2)]
    [InlineData("M0,0 L10,0 L0,1 L10,2", false, 3)]
    [InlineData("M0,0 L10,0 L10,10 L0,10 Z", true, 2)]
    [InlineData("M0,0 L10,0 L10,10 L0,10 Z", true, 30)]
    [InlineData("M0,0 L10,10 L10,0 L0,10 Z", true, 3)]
    [InlineData("M0,0 L10,0 L4,0", false, 2)]
    [InlineData("M0,0 C20,0 -10,10 10,10", false, 8)]
    [InlineData("M0,5 C0,-2 10,-2 10,5 C10,12 0,12 0,5 Z", true, 4)]
    public void Widen_WithRoundJoins_CoversWhatIsNearThePath(string path, bool isClosed, double thickness)
    {
        Geometry geometry = Geometry.Parse(path);
        List<Point[]> line = Polygons(PortableGeometryMath.Flatten(geometry.GetPathGeometryData(), Tolerance, ToleranceType.Absolute));
        PathGeometry widened = Widen(geometry, Pen(thickness));
        List<Point[]> polygons = Polygons(widened);
        Assert.Equal(FillRule.Nonzero, widened.FillRule);

        for (double y = -20.013; y < 32; y += 0.37)
        {
            for (double x = -20.017; x < 32; x += 0.41)
            {
                double distance = Distance(line, isClosed, new Point(x, y)) - (thickness / 2);
                if (Math.Abs(distance) > 0.01)
                {
                    Assert.True(Winding(polygons, new Point(x, y)) != 0 == distance < 0, $"({x}, {y}) is {distance} from the edge");
                }
            }
        }
    }

    [Theory]
    [InlineData(PenLineCap.Flat, 20)]
    [InlineData(PenLineCap.Square, 24)]
    [InlineData(PenLineCap.Triangle, 22)]
    [InlineData(PenLineCap.Round, 20 + Math.PI)]
    public void Widen_DrawsTheCaps(PenLineCap cap, double area)
    {
        PathGeometry widened = Widen(new LineGeometry(new Point(0, 0), new Point(10, 0)), Pen(2, cap: cap));
        Assert.InRange(CoveredArea(widened, new Rect(-2, -2, 14, 4)), area - 0.1, area + 0.1);
    }

    [Theory]
    [InlineData(PenLineJoin.Bevel, 10, 39.5)]
    [InlineData(PenLineJoin.Miter, 10, 40)]
    // Cut at the distance of half the thickness from the corner: the triangle beyond it has the height sqrt(2) - 1.
    [InlineData(PenLineJoin.Miter, 1, 40 - 0.17157)]
    public void Widen_DrawsTheJoins(PenLineJoin join, double miterLimit, double area)
    {
        Pen pen = Pen(2, join, PenLineCap.Flat);
        pen.MiterLimit = miterLimit;
        PathGeometry widened = Widen(Geometry.Parse("M0,0 L10,0 L10,10"), pen);
        Assert.InRange(CoveredArea(widened, new Rect(-2, -2, 15, 15), 0.02), area - 0.04, area + 0.04);
    }

    [Fact]
    public void Widen_OfARectangle_IsAFrameWithMiteredCorners()
    {
        PathGeometry frame = Widen(new RectangleGeometry(new Rect(0, 0, 10, 10)), Pen(2, PenLineJoin.Miter, PenLineCap.Flat));
        List<Point[]> polygons = Polygons(frame);
        Assert.Equal(new Rect(-1, -1, 12, 12), new Rect(new Point(polygons.Min(p => p.Min(q => q.X)), polygons.Min(p => p.Min(q => q.Y))),
            new Point(polygons.Max(p => p.Max(q => q.X)), polygons.Max(p => p.Max(q => q.Y)))));
        Assert.Equal(0, Winding(polygons, new Point(5, 5)));
        Assert.NotEqual(0, Winding(polygons, new Point(-0.9, -0.9)));
        Assert.NotEqual(0, Winding(polygons, new Point(0.9, 5)));
    }

    [Fact]
    public void Widen_DrawsDashesInMultiplesOfTheThickness()
    {
        // 2 on, 1 off, at thickness 2: on from 0 to 4, 6 to 10, 12 to 16 and so on.
        List<Point[]> dashes = Polygons(Widen(new LineGeometry(new Point(0, 0), new Point(20, 0)), Pen(2, cap: PenLineCap.Flat, dashes: [2, 1])));
        Assert.Equal(4, dashes.Count);
        for (double x = 0.5; x < 20; x++)
        {
            Assert.Equal(x % 6 < 4, Winding(dashes, new Point(x, 0.3)) != 0);
        }

        // Dashes without length are dots with round caps, and nothing with flat ones.
        Assert.Equal(5, Widen(new LineGeometry(new Point(0, 0), new Point(20, 0)), Pen(2, dashes: [0, 2])).Figures.Count);
        Assert.Empty(Widen(new LineGeometry(new Point(0, 0), new Point(20, 0)), Pen(2, cap: PenLineCap.Flat, dashes: [0, 2])).Figures);

        // Around a square of 40: the last dash, from 36, goes on into the first, so its corner is joined.
        PathGeometry square = Widen(new RectangleGeometry(new Rect(0, 0, 10, 10)), Pen(2, PenLineJoin.Miter, PenLineCap.Flat, 2, 1));
        Assert.Equal(6, square.Figures.Count);
        Assert.NotEqual(0, Winding(Polygons(square), new Point(-0.9, -0.9)));
    }

    [Fact]
    public void Widen_LeavesOutGaps_AndDrawsADotForAFigureWithoutLength()
    {
        var gap = new PathGeometry(
            [new PathFigure(new Point(0, 0), [new LineSegment(new Point(10, 0), true), new LineSegment(new Point(10, 10), false)], closed: true)]);
        List<Point[]> polygons = Polygons(Widen(gap, Pen(2, PenLineJoin.Miter, PenLineCap.Flat)));
        Assert.Single(polygons);
        Assert.Equal(0, Winding(polygons, new Point(10.5, 5)));
        Assert.NotEqual(0, Winding(polygons, new Point(5, 5)));
        Assert.NotEqual(0, Winding(polygons, new Point(5, 0.5)));

        var dot = new PathGeometry([new PathFigure(new Point(5, 5), [new LineSegment(new Point(5, 5), true)], false)]);
        Assert.InRange(CoveredArea(Widen(dot, Pen(2)), new Rect(3, 3, 4, 4)), Math.PI - 0.05, Math.PI + 0.05);
        Assert.Empty(Widen(dot, Pen(2, cap: PenLineCap.Flat)).Figures);
        Assert.Empty(Widen(dot, Pen(0)).Figures);
    }

    // ---- Outline and area ------------------------------------------------------------------------------------------------------------------------

    // Triangles, stars, holes, shared edges, horizontal edges, contours that cross themselves several times, and touching corners.
    [Theory]
    [InlineData("M0,0 L10,0 L5,8 Z", 1)]
    [InlineData("M0,0 L10,0 L10,10 L0,10 Z M2,2 L8,2 L8,8 L2,8 Z M4,4 L6,4 L6,6 L4,6 Z", 3)]
    [InlineData("F1 M0,0 L10,0 L10,10 L0,10 Z M5,5 L15,5 L15,15 L5,15 Z", 1)]
    [InlineData("F0 M0,0 L10,0 L10,10 L0,10 Z M5,5 L15,5 L15,15 L5,15 Z", -1)]
    [InlineData("F1 M0,0 L10,0 L10,10 L0,10 Z M10,0 L20,0 L20,10 L10,10 Z", 1)]
    [InlineData("F0 M5,0 L8,10 L0,4 L10,4 L2,10 Z", -1)]
    [InlineData("F1 M5,0 L8,10 L0,4 L10,4 L2,10 Z", 1)]
    [InlineData("M0,0 L3,9 L6,0 L9,9 L12,0 L12,12 L0,12 Z", 1)]
    [InlineData("M0,12 L3,3 L6,12 L9,3 L12,12 L12,0 L0,0 Z", 1)]
    [InlineData("M0,0 L10,10 L10,0 L0,10 Z", -1)]
    [InlineData("M5,0 C20,10 -10,10 5,20 C15,5 -5,5 5,0 Z", -1)]
    public void Outline_CoversTheSameRegion_WithBothFillRules(string path, int contours)
    {
        Geometry geometry = Geometry.Parse(path);
        Geometry.PathGeometryData data = geometry.GetPathGeometryData();
        List<Point[]> source = Polygons(PortableGeometryMath.Flatten(data, Tolerance, ToleranceType.Absolute));
        PathGeometry outline = PortableGeometryMath.Outline(data, Tolerance, ToleranceType.Absolute);
        List<Point[]> polygons = Polygons(outline);
        if (contours > 0)
        {
            Assert.Equal(contours, polygons.Count);
        }

        for (double y = -1.013; y < 21; y += 0.171)
        {
            for (double x = -6.017; x < 21; x += 0.193)
            {
                int before = Winding(source, new Point(x, y));
                bool isFilled = data.FillRule == FillRule.EvenOdd ? (before & 1) != 0 : before != 0;
                Assert.Equal(isFilled ? 1 : 0, Winding(polygons, new Point(x, y)));
            }
        }

        Assert.Equal(PortableGeometryMath.GetArea(data, Tolerance, ToleranceType.Absolute),
            PortableGeometryMath.GetArea(outline.GetPathGeometryData(), Tolerance, ToleranceType.Absolute), 6);
    }

    [Fact]
    public void Outline_OfManyRandomCrossings_IsClosedAndSimple()
    {
        var random = new Random(5);
        for (int run = 0; run < 60; run++)
        {
            // Small whole numbers give many shared corners, overlapping edges and crossings at one point.
            int range = run % 2 == 0 ? 8 : 1000;
            var points = new PointCollection();
            for (int i = 0; i < 24; i++)
            {
                points.Add(new Point(random.Next(range), random.Next(range)));
            }

            FillRule rule = run % 4 < 2 ? FillRule.EvenOdd : FillRule.Nonzero;
            var geometry = new PathGeometry([new PathFigure(new Point(0, 0), [new PolyLineSegment(points, true)], true)], rule, null);
            List<Point[]> source = Polygons(geometry);
            List<Point[]> polygons = Polygons(PortableGeometryMath.Outline(geometry.GetPathGeometryData(), 0, ToleranceType.Absolute));
            for (int i = 0; i < 400; i++)
            {
                var point = new Point(random.NextDouble() * range, random.NextDouble() * range);
                int before = Winding(source, point);
                bool isFilled = rule == FillRule.EvenOdd ? (before & 1) != 0 : before != 0;
                Assert.Equal(isFilled ? 1 : 0, Winding(polygons, point));
            }
        }
    }

    [Theory]
    [InlineData(GeometryCombineMode.Union)]
    [InlineData(GeometryCombineMode.Intersect)]
    [InlineData(GeometryCombineMode.Xor)]
    [InlineData(GeometryCombineMode.Exclude)]
    public void Combine_OfContoursThatCrossThemselves_CoversTheRightRegion(GeometryCombineMode mode)
    {
        var random = new Random(11);
        for (int run = 0; run < 30; run++)
        {
            int range = run % 2 == 0 ? 8 : 1000;
            PathGeometry Scribble(FillRule rule)
            {
                var points = new PointCollection();
                for (int i = 0; i < 14; i++)
                {
                    points.Add(new Point(random.Next(range), random.Next(range)));
                }

                return new PathGeometry([new PathFigure(new Point(0, 0), [new PolyLineSegment(points, true)], true)], rule, null);
            }

            PathGeometry first = Scribble(run % 4 < 2 ? FillRule.EvenOdd : FillRule.Nonzero), second = Scribble(run % 3 == 0 ? FillRule.EvenOdd : FillRule.Nonzero);
            List<Point[]> firstPolygons = Polygons(first), secondPolygons = Polygons(second);
            List<Point[]> polygons = Polygons(PortableGeometryMath.Combine(
                first.GetPathGeometryData(), second.GetPathGeometryData(), mode, new Matrix(2, 0, 0, 2, 5, 7), 0, ToleranceType.Absolute));
            bool IsFilled(PathGeometry geometry, List<Point[]> source, Point point)
            {
                int winding = Winding(source, point);
                return geometry.FillRule == FillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
            }

            for (int i = 0; i < 300; i++)
            {
                var point = new Point(random.NextDouble() * range, random.NextDouble() * range);
                bool inFirst = IsFilled(first, firstPolygons, point), inSecond = IsFilled(second, secondPolygons, point);
                bool expected = mode switch
                {
                    GeometryCombineMode.Union => inFirst || inSecond,
                    GeometryCombineMode.Intersect => inFirst && inSecond,
                    GeometryCombineMode.Xor => inFirst != inSecond,
                    _ => inFirst && !inSecond,
                };
                Assert.Equal(expected ? 1 : 0, Winding(polygons, new Point((point.X * 2) + 5, (point.Y * 2) + 7)));
            }
        }
    }

    [Theory]
    [InlineData("F0 M0,0 L10,0 L10,10 L0,10 Z", 100)]
    [InlineData("F0 M0,0 L10,0 L10,10 L0,10 Z M2,2 L8,2 L8,8 L2,8 Z", 64)]
    [InlineData("F1 M0,0 L10,0 L10,10 L0,10 Z M2,2 L8,2 L8,8 L2,8 Z", 100)]
    [InlineData("F1 M0,0 L10,0 L10,10 L0,10 Z M2,2 L2,8 L8,8 L8,2 Z", 64)]
    [InlineData("F1 M0,0 L10,0 L10,10 L0,10 Z M5,5 L15,5 L15,15 L5,15 Z", 175)]
    [InlineData("F0 M0,0 L10,0 L10,10 L0,10 Z M5,5 L15,5 L15,15 L5,15 Z", 150)]
    [InlineData("M0,0 L10,10 L10,0 L0,10 Z", 50)]
    [InlineData("M0,0 L10,0", 0)]
    [InlineData("M10,0 A10,10 0 1 1 -10,0 A10,10 0 1 1 10,0 Z", 314.2469)] // the curves of an arc are outside the circle by up to 0.03%
    public void Area_FollowsTheFillRule(string path, double area)
    {
        Geometry geometry = Geometry.Parse(path);
        Assert.Equal(area, PortableGeometryMath.GetArea(geometry.GetPathGeometryData(), 0.00001, ToleranceType.Absolute), 2);
    }

    [Fact]
    public void Area_LeavesOutFiguresThatAreNotFilled_AndUsesTheTransform()
    {
        PathFigure square = new(new Point(0, 0), [new PolyLineSegment([new(10, 0), new(10, 10), new(0, 10)], true)], false);
        PathFigure hollow = square.Clone();
        hollow.IsFilled = false;
        var geometry = new PathGeometry([square, hollow], FillRule.EvenOdd, new ScaleTransform(2, 3));
        Assert.Equal(600, PortableGeometryMath.GetArea(geometry.GetPathGeometryData(), 0.01, ToleranceType.Absolute), 9);
    }

    [Fact]
    public void Area_OfAWidenedCircle_IsThatOfTheRing()
    {
        PathGeometry ring = Widen(new EllipseGeometry(new Point(0, 0), 10, 10), Pen(4));
        Assert.Equal(Math.PI * ((12 * 12) - (8 * 8)), PortableGeometryMath.GetArea(ring.GetPathGeometryData(), Tolerance, ToleranceType.Absolute), 0.1);

        // The inner side does not cross itself, since the offset lines of the short edges meet.
        Assert.Equal(1, Math.Abs(Winding(Polygons(ring), new Point(8.5, 0.01))));
        Assert.Equal(0, Winding(Polygons(ring), new Point(7.9, 0.01)));
    }

    // ---- Arc -------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, SweepDirection.Clockwise, 1)]
    [InlineData(true, SweepDirection.Clockwise, 3)]
    [InlineData(false, SweepDirection.Counterclockwise, 1)]
    [InlineData(true, SweepDirection.Counterclockwise, 3)]
    public void Arc_FollowsTheEllipse(bool isLargeArc, SweepDirection direction, int pieces)
    {
        // Quarter of a circle of 10 from (10, 0) to (0, 10): around the origin for clockwise small and the opposite large arc.
        Point start = new(10, 0), end = new(0, 10);
        Span<Point> points = stackalloc Point[12];
        Assert.Equal(pieces, PortableGeometryMath.ArcToBezier(start, new Size(10, 10), 30, isLargeArc, direction, end, points));

        Point center = isLargeArc != (direction == SweepDirection.Clockwise) ? new Point(0, 0) : new Point(10, 10);
        Point from = start;
        double turned = 0;
        for (int i = 0; i < pieces; i++)
        {
            Point middle = new(
                (from.X + (3 * points[3 * i].X) + (3 * points[(3 * i) + 1].X) + points[(3 * i) + 2].X) / 8,
                (from.Y + (3 * points[3 * i].Y) + (3 * points[(3 * i) + 1].Y) + points[(3 * i) + 2].Y) / 8);
            Assert.Equal(10, (middle - center).Length, 2);
            turned += Vector.AngleBetween(from - center, points[(3 * i) + 2] - center);
            from = points[(3 * i) + 2];
        }

        Assert.Equal(end, from);
        Assert.Equal((isLargeArc ? 270 : 90) * (direction == SweepDirection.Clockwise ? 1 : -1), turned, 6);
    }

    [Fact]
    public void Arc_WithoutRadiusOrChord_AndOneThatIsTooSmall()
    {
        Span<Point> points = stackalloc Point[12];
        Assert.Equal(-1, PortableGeometryMath.ArcToBezier(new Point(1, 1), new Size(5, 5), 0, false, SweepDirection.Clockwise, new Point(1, 1), points));
        Assert.Equal(0, PortableGeometryMath.ArcToBezier(new Point(0, 0), new Size(0, 5), 0, false, SweepDirection.Clockwise, new Point(4, 0), points));
        Assert.Equal(new Point(4, 0), points[0]);

        // Enlarged to a half circle of radius 2.
        Assert.Equal(2, PortableGeometryMath.ArcToBezier(new Point(0, 0), new Size(1, 1), 0, false, SweepDirection.Clockwise, new Point(4, 0), points));
        Assert.Equal(2, points[2].X, 9);
        Assert.Equal(-2, points[2].Y, 9);
    }

    [Fact]
    public void Arc_InATransformedFigure_IsConverted()
    {
        var geometry = new PathGeometry([new PathFigure(new Point(10, 0), [new ArcSegment(new Point(0, 10), new Size(10, 10), 0, false, SweepDirection.Clockwise, true)], false)]);
        var group = new GeometryGroup { Children = { geometry }, Transform = new ScaleTransform(2, 3) };
        PathFigure figure = Assert.Single(group.GetAsPathGeometry().Figures);
        Assert.Equal(new Point(20, 0), figure.StartPoint);
        Assert.Equal(new Point(0, 30), Assert.IsType<BezierSegment>(Assert.Single(figure.Segments)).Point3);
    }

    // ---- 3D --------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ProjectBounds_ProjectsTheBox_AndCutsItAtTheCamera()
    {
        // A camera at z = 0 that looks along +z, near plane at 1 and far plane at 101, 100 units per unit of x / z.
        var camera = new Matrix3D(100, 0, 0, 0, 0, 100, 0, 0, 0, 0, 1.01, 1, 0, 0, -1.01, 0);
        var box = new Rect3D(-1, -1, 2, 2, 2, 8);
        Rect bounds = MILUtilities.ProjectBounds(ref camera, ref box);
        Assert.Equal(-50, bounds.Left, 3);
        Assert.Equal(50, bounds.Bottom, 3);

        // Reaches behind the camera: only what is in front of the near plane counts.
        box = new Rect3D(-1, -1, -5, 2, 2, 15);
        bounds = MILUtilities.ProjectBounds(ref camera, ref box);
        Assert.InRange(bounds.Right, 100, 100.1);

        box = new Rect3D(-1, -1, -5, 2, 2, 1);
        Assert.Equal(Rect.Empty, MILUtilities.ProjectBounds(ref camera, ref box));
    }
}
