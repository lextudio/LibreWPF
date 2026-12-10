// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using MS.Internal;

namespace System.Windows.Media;

/// <summary>
/// The geometry utilities of the native MIL that need no boolean operation, in managed code: flattening, stroke contours, length along a path,
/// and arcs as Bezier curves. The rules are those of WpfGfx/core/geometry. A path with NaN or infinite coordinates gives an empty result, as there.
/// </summary>
internal static class PortableGeometryMath
{
    private const double Fuzz = 1e-6;
    private const double FuzzDouble = 1e-12;
    private const int MaximumPiecesPerCurve = 4096;
    private const int MaximumDashesPerStroke = 100_000;

    // ---- Reading ---------------------------------------------------------------------------------------------------------------------------------

    private readonly record struct Segment(Point Point1, Point Point2, Point Point3, bool IsCurve, bool IsStroked, bool IsSmoothJoin)
    {
        internal Point End => IsCurve ? Point3 : Point1;
    }

    private sealed class Figure
    {
        internal Point Start;
        internal bool IsFilled;
        internal bool IsClosed;
        internal readonly List<Segment> Segments = [];
    }

    /// <summary>Reads path data as lines and cubic curves, after the transform of the geometry.</summary>
    private sealed class FigureReader : CapacityStreamGeometryContext
    {
        private readonly Matrix _matrix;
        private Figure _figure;
        private Point _current; // not transformed

        internal FigureReader(Matrix matrix)
        {
            _matrix = matrix;
        }

        internal List<Figure> Figures { get; } = [];

        public override void BeginFigure(Point startPoint, bool isFilled, bool isClosed)
        {
            _current = startPoint;
            _figure = new Figure { Start = _matrix.Transform(startPoint), IsFilled = isFilled, IsClosed = isClosed };
            Figures.Add(_figure);
        }

        internal override void SetClosedState(bool closed) => _figure.IsClosed = closed;

        public override void LineTo(Point point, bool isStroked, bool isSmoothJoin)
        {
            _figure.Segments.Add(new Segment(_matrix.Transform(point), default, default, false, isStroked, isSmoothJoin));
            _current = point;
        }

        public override void BezierTo(Point point1, Point point2, Point point3, bool isStroked, bool isSmoothJoin)
        {
            _figure.Segments.Add(new Segment(
                _matrix.Transform(point1), _matrix.Transform(point2), _matrix.Transform(point3), true, isStroked, isSmoothJoin));
            _current = point3;
        }

        public override void QuadraticBezierTo(Point point1, Point point2, bool isStroked, bool isSmoothJoin) =>
            BezierTo(_current + ((point1 - _current) * 2 / 3), point2 + ((point1 - point2) * 2 / 3), point2, isStroked, isSmoothJoin);

        public override void PolyLineTo(IList<Point> points, bool isStroked, bool isSmoothJoin)
        {
            foreach (Point point in points)
            {
                LineTo(point, isStroked, isSmoothJoin);
            }
        }

        public override void PolyQuadraticBezierTo(IList<Point> points, bool isStroked, bool isSmoothJoin)
        {
            for (int i = 0; i + 1 < points.Count; i += 2)
            {
                QuadraticBezierTo(points[i], points[i + 1], isStroked, isSmoothJoin);
            }
        }

        public override void PolyBezierTo(IList<Point> points, bool isStroked, bool isSmoothJoin)
        {
            for (int i = 0; i + 2 < points.Count; i += 3)
            {
                BezierTo(points[i], points[i + 1], points[i + 2], isStroked, isSmoothJoin);
            }
        }

        public override void ArcTo(
            Point point, Size size, double rotationAngle, bool isLargeArc, SweepDirection sweepDirection, bool isStroked, bool isSmoothJoin)
        {
            Span<Point> points = stackalloc Point[12];
            int count = ArcToBezier(_current, size, rotationAngle, isLargeArc, sweepDirection, point, points);
            if (count == 0)
            {
                LineTo(point, isStroked, isSmoothJoin);
            }

            for (int i = 0; i < count; i++)
            {
                BezierTo(points[3 * i], points[(3 * i) + 1], points[(3 * i) + 2], isStroked, isSmoothJoin || i < count - 1);
            }

            _current = point;
        }
    }

    private static List<Figure> Read(Geometry.PathGeometryData data)
    {
        var reader = new FigureReader(Composition.CompositionResourceManager.MilMatrix3x2DToMatrix(ref data.Matrix));
        PathGeometry.ParsePathGeometryData(data, reader);
        return reader.Figures;
    }

    /// <summary>The tolerance in the units of the figures; false if a coordinate is not a number.</summary>
    private static bool TryGetAbsoluteTolerance(List<Figure> figures, double inflation, double tolerance, ToleranceType type, out double absolute)
    {
        double left = double.PositiveInfinity, top = double.PositiveInfinity, right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        bool isFinite = true;
        void Include(Point point)
        {
            isFinite &= double.IsFinite(point.X) && double.IsFinite(point.Y);
            left = Math.Min(left, point.X);
            top = Math.Min(top, point.Y);
            right = Math.Max(right, point.X);
            bottom = Math.Max(bottom, point.Y);
        }

        foreach (Figure figure in figures)
        {
            Include(figure.Start);
            foreach (Segment segment in figure.Segments)
            {
                Include(segment.Point1);
                if (segment.IsCurve)
                {
                    Include(segment.Point2);
                    Include(segment.Point3);
                }
            }
        }

        absolute = 0;
        if (figures.Count == 0 || !isFinite || double.IsNaN(tolerance))
        {
            return false;
        }

        double extent = Math.Max(right - left, bottom - top) + (2 * inflation);
        absolute = type == ToleranceType.Relative ? Math.Max(tolerance, FuzzDouble) * extent : Math.Max(tolerance, extent * FuzzDouble);
        return true;
    }

    // ---- Flatten ---------------------------------------------------------------------------------------------------------------------------------

    internal static PathGeometry Flatten(Geometry.PathGeometryData data, double tolerance, ToleranceType type)
    {
        List<Figure> figures = Read(data);
        var result = new PathGeometry { FillRule = data.FillRule };
        if (!TryGetAbsoluteTolerance(figures, 0, tolerance, type, out double absolute))
        {
            return result;
        }

        foreach (Figure source in figures)
        {
            var target = new PathFigure { StartPoint = source.Start, IsFilled = source.IsFilled, IsClosed = source.IsClosed };
            Point current = source.Start;
            foreach (Segment segment in source.Segments)
            {
                if (segment.IsCurve)
                {
                    var points = new PointCollection();
                    AddCurvePoints(current, segment, absolute, points);

                    // The joins inside the curve are smooth, the one at its end is as it was.
                    Point last = points[points.Count - 1];
                    points.RemoveAt(points.Count - 1);
                    if (points.Count > 0)
                    {
                        target.Segments.Add(new PolyLineSegment(points, segment.IsStroked, isSmoothJoin: true));
                    }

                    target.Segments.Add(new LineSegment(last, segment.IsStroked, segment.IsSmoothJoin));
                }
                else
                {
                    target.Segments.Add(new LineSegment(segment.Point1, segment.IsStroked, segment.IsSmoothJoin));
                }

                current = segment.End;
            }

            result.Figures.Add(target);
        }

        return result;
    }

    // A chord over 1/n of the parameter is at most |B''| / (8 n^2) away from the curve.
    private static void AddCurvePoints(Point start, in Segment curve, double tolerance, ICollection<Point> points)
    {
        double bend = 6 * Math.Max(
            ((start - curve.Point1) + (curve.Point2 - curve.Point1)).Length, ((curve.Point1 - curve.Point2) + (curve.Point3 - curve.Point2)).Length);
        double wanted = Math.Ceiling(Math.Sqrt(bend / (8 * tolerance)));
        int pieces = wanted > 1 ? (int)Math.Min(wanted, MaximumPiecesPerCurve) : 1;
        for (int i = 1; i < pieces; i++)
        {
            points.Add(CurvePoint(start, curve, (double)i / pieces));
        }

        points.Add(curve.Point3);
    }

    private static Point CurvePoint(Point start, in Segment curve, double t)
    {
        double s = 1 - t;
        double a = s * s * s, b = 3 * s * s * t, c = 3 * s * t * t, d = t * t * t;
        return new Point(
            (a * start.X) + (b * curve.Point1.X) + (c * curve.Point2.X) + (d * curve.Point3.X),
            (a * start.Y) + (b * curve.Point1.Y) + (c * curve.Point2.Y) + (d * curve.Point3.Y));
    }

    // ---- Length ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The point at a fraction of the length of all figures, one after the other, and the unit tangent there.</summary>
    internal static void GetPointAtLengthFraction(Geometry.PathGeometryData data, double fraction, out Point point, out Point tangent)
    {
        var pieces = new List<(Point Start, Segment Segment, double Length)>();
        double total = 0;
        void Add(Point start, Segment segment)
        {
            double length = segment.IsCurve ? CurveLength(start, segment, 0, 1) : (segment.Point1 - start).Length;
            if (length >= Fuzz)
            {
                pieces.Add((start, segment, length));
                total += length;
            }
        }

        foreach (Figure figure in Read(data))
        {
            Point current = figure.Start;
            foreach (Segment segment in figure.Segments)
            {
                Add(current, segment);
                current = segment.End;
            }

            if (figure.IsClosed && figure.Segments.Count > 0)
            {
                Add(current, new Segment(figure.Start, default, default, false, true, false));
            }
        }

        if (pieces.Count == 0)
        {
            HRESULT.Check(MS.Win32.NativeMethods.E_INVALIDARG);
        }

        double rest = fraction > 0 ? Math.Min(fraction, 1) * total : 0;
        int index = 0;
        while (index < pieces.Count - 1 && rest > pieces[index].Length)
        {
            rest -= pieces[index].Length;
            index++;
        }

        (Point from, Segment piece, double pieceLength) = pieces[index];
        Vector direction;
        if (piece.IsCurve)
        {
            double t = CurveParameterAtLength(from, piece, rest, pieceLength);
            point = CurvePoint(from, piece, t);
            direction = CurveVelocity(from, piece, t);

            // The velocity is zero where a control point lies on the end point; the direction next to it is the limit.
            if (direction.Length < Fuzz * pieceLength)
            {
                direction = t < 0.5
                    ? CurvePoint(from, piece, Math.Min(1, t + 1e-4)) - point
                    : point - CurvePoint(from, piece, Math.Max(0, t - 1e-4));
            }
        }
        else
        {
            direction = piece.Point1 - from;
            point = from + (direction * Math.Min(1, rest / pieceLength));
        }

        direction.Normalize();
        tangent = new Point(direction.X, direction.Y);
    }

    private static Vector CurveVelocity(Point start, in Segment curve, double t)
    {
        double s = 1 - t;
        return ((curve.Point1 - start) * (3 * s * s)) + ((curve.Point2 - curve.Point1) * (6 * s * t)) + ((curve.Point3 - curve.Point2) * (3 * t * t));
    }

    // Gauss-Legendre with five samples on each of eight spans.
    private static double CurveLength(Point start, in Segment curve, double from, double to)
    {
        ReadOnlySpan<double> positions = [0, 0.5384693101056831, 0.9061798459386640];
        ReadOnlySpan<double> weights = [0.5688888888888889, 0.4786286704993665, 0.2369268850561891];
        const int Spans = 8;
        double half = (to - from) / (2 * Spans);
        double sum = 0;
        for (int span = 0; span < Spans; span++)
        {
            double middle = from + (((2 * span) + 1) * half);
            sum += weights[0] * CurveVelocity(start, curve, middle).Length;
            for (int i = 1; i < positions.Length; i++)
            {
                sum += weights[i] * (CurveVelocity(start, curve, middle - (positions[i] * half)).Length +
                    CurveVelocity(start, curve, middle + (positions[i] * half)).Length);
            }
        }

        return sum * half;
    }

    // Newton's method, kept inside a shrinking interval because the speed can be close to zero.
    private static double CurveParameterAtLength(Point start, in Segment curve, double length, double curveLength)
    {
        if (length <= 0)
        {
            return 0;
        }

        if (length >= curveLength)
        {
            return 1;
        }

        double low = 0, high = 1, t = length / curveLength;
        for (int i = 0; i < 40; i++)
        {
            double error = CurveLength(start, curve, 0, t) - length;
            if (Math.Abs(error) <= curveLength * 1e-9)
            {
                break;
            }

            if (error > 0)
            {
                high = t;
            }
            else
            {
                low = t;
            }

            double speed = CurveVelocity(start, curve, t).Length;
            double next = speed > 0 ? t - (error / speed) : double.NaN;
            t = next > low && next < high ? next : (low + high) / 2;
        }

        return t;
    }

    // ---- Widen -----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The contour of the stroke, to be filled with the Nonzero rule. Each contour is the sum of one positively oriented piece per edge, join and cap,
    /// so the filled region is exactly the stroke although a contour may cross itself at inner corners.
    /// </summary>
    internal static PathGeometry Widen(Geometry.PathGeometryData data, Pen pen, double tolerance, ToleranceType type)
    {
        List<Figure> figures = Read(data);
        var result = new PathGeometry { FillRule = FillRule.Nonzero };
        double radius = Math.Abs(pen.Thickness) / 2;
        if (!(radius > 0) || !double.IsFinite(radius) || !TryGetAbsoluteTolerance(figures, radius, tolerance, type, out double absolute))
        {
            return result;
        }

        var stroker = new Stroker(pen, radius, absolute, result);
        foreach (Figure figure in figures)
        {
            stroker.Add(figure);
        }

        return result;
    }

    /// <summary>One line of a flattened figure. IsSmoothJoin is for the corner at its end.</summary>
    private readonly record struct Edge(Point Start, Point End, Vector Direction, double Length, bool IsStroked, bool IsSmoothJoin);

    private sealed class Stroker
    {
        private readonly double _radius;
        private readonly double _tolerance;
        private readonly double _miterLimit;
        private readonly PenLineJoin _join;
        private readonly PenLineCap _startCap;
        private readonly PenLineCap _endCap;
        private readonly PenLineCap _dashCap;
        private readonly double[] _dashes;
        private readonly double _dashLength;
        private readonly double _dashOffset;
        private readonly PathGeometry _result;

        internal Stroker(Pen pen, double radius, double tolerance, PathGeometry result)
        {
            _radius = radius;
            _tolerance = tolerance;
            _miterLimit = Math.Max(1, pen.MiterLimit);
            _join = pen.LineJoin;
            _startCap = pen.StartLineCap;
            _endCap = pen.EndLineCap;
            _dashCap = pen.DashCap;
            _result = result;

            if (pen.DashStyle?.Dashes is { Count: > 0 } dashes)
            {
                // An odd number of lengths is used twice, so that dashes and gaps alternate.
                _dashes = new double[dashes.Count * (1 + (dashes.Count & 1))];
                for (int i = 0; i < _dashes.Length; i++)
                {
                    _dashes[i] = Math.Max(0, dashes[i % dashes.Count] * radius * 2);
                    _dashLength += _dashes[i];
                }

                _dashOffset = pen.DashStyle.Offset * radius * 2;
                if (!(_dashLength > 0) || !double.IsFinite(_dashLength) || !double.IsFinite(_dashOffset))
                {
                    _dashes = null;
                }
            }
        }

        internal void Add(Figure figure)
        {
            List<Edge> edges = Flatten(figure);
            if (edges.Count == 0)
            {
                // A figure without length is a dot, if it has a stroked segment at all.
                if (figure.Segments.Exists(segment => segment.IsStroked))
                {
                    var right = new Vector(1, 0);
                    AddDot(figure.Start, right, figure.IsClosed ? PenLineCap.Round : _startCap, figure.IsClosed ? PenLineCap.Round : _endCap);
                }

                return;
            }

            int firstGap = edges.FindIndex(edge => !edge.IsStroked);
            if (firstGap < 0)
            {
                AddDashes(edges, figure.IsClosed, _startCap, _endCap);
                return;
            }

            if (figure.IsClosed)
            {
                // Start behind a gap, so that the stroke through the start point is one piece.
                edges = [.. edges.GetRange(firstGap, edges.Count - firstGap), .. edges.GetRange(0, firstGap)];
            }

            for (int i = 0; i < edges.Count; i++)
            {
                int end = i;
                while (end < edges.Count && edges[end].IsStroked)
                {
                    end++;
                }

                if (end > i)
                {
                    AddDashes(edges.GetRange(i, end - i), false,
                        i == 0 && !figure.IsClosed ? _startCap : _dashCap,
                        end == edges.Count && !figure.IsClosed ? _endCap : _dashCap);
                    i = end;
                }
            }
        }

        private List<Edge> Flatten(Figure figure)
        {
            var edges = new List<Edge>();
            Point current = figure.Start;
            void AddEdge(Point end, bool isStroked, bool isSmoothJoin)
            {
                Vector direction = end - current;
                double length = direction.Length;
                if (length > Fuzz * _radius && length > 0)
                {
                    edges.Add(new Edge(current, end, direction / length, length, isStroked, isSmoothJoin));
                    current = end;
                }
            }

            var points = new List<Point>();
            foreach (Segment segment in figure.Segments)
            {
                if (!segment.IsCurve)
                {
                    AddEdge(segment.Point1, segment.IsStroked, segment.IsSmoothJoin);
                    continue;
                }

                points.Clear();
                AddCurvePoints(current, segment, _tolerance, points);
                for (int i = 0; i < points.Count; i++)
                {
                    AddEdge(points[i], segment.IsStroked, segment.IsSmoothJoin || i < points.Count - 1);
                }
            }

            if (figure.IsClosed)
            {
                AddEdge(figure.Start, isStroked: true, isSmoothJoin: false);
            }

            return edges;
        }

        // The dashes begin anew in each stroke, as in the native widener.
        private void AddDashes(List<Edge> edges, bool isClosed, PenLineCap startCap, PenLineCap endCap)
        {
            double total = 0;
            foreach (Edge edge in edges)
            {
                total += edge.Length;
            }

            if (_dashes == null || total / _dashLength * _dashes.Length > MaximumDashesPerStroke)
            {
                AddStroke(edges, isClosed, startCap, endCap);
                return;
            }

            double offset = _dashOffset % _dashLength;
            offset = offset < 0 ? offset + _dashLength : offset;
            int dash = 0;
            while (dash < _dashes.Length - 1 && offset > 0 && offset >= _dashes[dash])
            {
                offset -= _dashes[dash++];
            }

            double rest = Math.Max(0, _dashes[dash] - offset);
            bool startsOnDash = (dash & 1) == 0;
            var strokes = new List<(List<Edge> Edges, Point Start, Vector Direction)>();
            List<Edge> stroke = null;
            if (startsOnDash)
            {
                strokes.Add((stroke = [], edges[0].Start, edges[0].Direction));
            }

            foreach (Edge edge in edges)
            {
                double position = 0;
                while (edge.Length - position > rest)
                {
                    double end = position + rest;
                    Point point = edge.Start + (edge.Direction * end);
                    if (stroke != null && rest > 0)
                    {
                        stroke.Add(edge with { Start = edge.Start + (edge.Direction * position), End = point, Length = rest, IsSmoothJoin = false });
                    }

                    position = end;
                    dash = (dash + 1) % _dashes.Length;
                    rest = _dashes[dash];
                    stroke = null;
                    if ((dash & 1) == 0)
                    {
                        strokes.Add((stroke = [], point, edge.Direction));
                    }
                }

                rest -= edge.Length - position;
                if (stroke != null && edge.Length > position)
                {
                    stroke.Add(edge with { Start = edge.Start + (edge.Direction * position), Length = edge.Length - position });
                }
            }

            bool endsOnDash = stroke != null;
            if (isClosed && startsOnDash && endsOnDash)
            {
                if (strokes.Count == 1)
                {
                    AddStroke(edges, true, startCap, endCap);
                    return;
                }

                // The last dash goes on into the first one.
                stroke.AddRange(strokes[0].Edges);
                strokes.RemoveAt(0);
            }

            for (int i = 0; i < strokes.Count; i++)
            {
                PenLineCap start = !isClosed && startsOnDash && i == 0 ? startCap : _dashCap;
                PenLineCap end = !isClosed && endsOnDash && i == strokes.Count - 1 ? endCap : _dashCap;
                if (strokes[i].Edges.Count == 0)
                {
                    AddDot(strokes[i].Start, strokes[i].Direction, start, end);
                }
                else
                {
                    AddStroke(strokes[i].Edges, false, start, end);
                }
            }
        }

        private void AddStroke(List<Edge> edges, bool isClosed, PenLineCap startCap, PenLineCap endCap)
        {
            // The side to the left of the direction, with y down, and the other one.
            List<Point> left = Offset(edges, isClosed, 1);
            List<Point> right = Offset(edges, isClosed, -1);
            right.Reverse();
            if (isClosed)
            {
                AddFigure(left);
                AddFigure(right);
                return;
            }

            AddCap(left, edges[^1].End, edges[^1].Direction, endCap);
            left.AddRange(right);
            AddCap(left, edges[0].Start, -edges[0].Direction, startCap);
            AddFigure(left);
        }

        private void AddDot(Point point, Vector direction, PenLineCap startCap, PenLineCap endCap)
        {
            if (startCap == PenLineCap.Flat && endCap == PenLineCap.Flat)
            {
                return;
            }

            Vector normal = Normal(direction);
            var points = new List<Point> { point + normal };
            AddCap(points, point, direction, endCap);
            points.Add(point - normal);
            AddCap(points, point, -direction, startCap);
            AddFigure(points);
        }

        private Vector Normal(Vector direction) => new Vector(direction.Y, -direction.X) * _radius;

        private List<Point> Offset(List<Edge> edges, bool isClosed, int side)
        {
            var points = new List<Point>((edges.Count * 2) + 2);
            if (!isClosed)
            {
                points.Add(edges[0].Start + (Normal(edges[0].Direction) * side));
            }

            for (int i = 0; i < edges.Count - 1; i++)
            {
                AddCorner(points, edges[i], edges[i + 1], side);
            }

            if (isClosed)
            {
                AddCorner(points, edges[^1], edges[0], side);
            }
            else
            {
                points.Add(edges[^1].End + (Normal(edges[^1].Direction) * side));
            }

            return points;
        }

        private void AddCorner(List<Point> points, in Edge edge, in Edge next, int side)
        {
            Point center = edge.End;
            Vector normal = Normal(edge.Direction) * side;
            Vector nextNormal = Normal(next.Direction) * side;
            double sine = Vector.CrossProduct(edge.Direction, next.Direction);
            double cosine = edge.Direction * next.Direction;
            bool isReversal = cosine < 0 && Math.Abs(sine) < Fuzz;
            if (!isReversal && sine * side <= 0)
            {
                // The inner side. Where both edges are long enough their offset lines meet, and that point bounds the same region as the general
                // way through the corner itself, which is always right but crosses itself. Half of an edge is left for its other corner.
                double trim = _radius * Math.Abs(sine) / (1 + cosine);
                if (Math.Abs(sine) < Fuzz)
                {
                    points.Add(center + normal);
                }
                else if (trim <= Math.Min(edge.Length, next.Length) / 2)
                {
                    points.Add(center + normal - (edge.Direction * trim));
                }
                else
                {
                    points.Add(center + normal);
                    points.Add(center);
                    points.Add(center + nextNormal);
                }

                return;
            }

            PenLineJoin join = edge.IsSmoothJoin ? PenLineJoin.Round : _join;
            points.Add(center + normal);
            switch (join)
            {
                case PenLineJoin.Round:
                    if (!isReversal)
                    {
                        AddArc(points, center, normal, Math.Atan2(sine, cosine));
                    }
                    else if (side == 1)
                    {
                        AddArc(points, center, normal, Math.PI);
                    }

                    break;

                case PenLineJoin.Miter when isReversal:
                    Vector extension = edge.Direction * (_radius * _miterLimit);
                    points.Add(center + normal + extension);
                    points.Add(center + nextNormal + extension);
                    break;

                case PenLineJoin.Miter:
                    // The miter ends at this distance from the corner, so a longer one is cut there.
                    double halfCosine = Math.Sqrt((1 + cosine) / 2);
                    double halfSine = Math.Sqrt((1 - cosine) / 2);
                    if (1 <= _miterLimit * halfCosine)
                    {
                        points.Add(center + normal + (edge.Direction * (_radius * halfSine / halfCosine)));
                    }
                    else
                    {
                        double length = _radius * Math.Max(0, _miterLimit - halfCosine) / halfSine;
                        points.Add(center + normal + (edge.Direction * length));
                        points.Add(center + nextNormal - (next.Direction * length));
                    }

                    break;
            }

            points.Add(center + nextNormal);
        }

        // Adds the points between the left and the right end of a stroke that ends at the point with the direction.
        private void AddCap(List<Point> points, Point point, Vector direction, PenLineCap cap)
        {
            Vector forward = direction * _radius;
            Vector normal = Normal(direction);
            switch (cap)
            {
                case PenLineCap.Square:
                    points.Add(point + normal + forward);
                    points.Add(point - normal + forward);
                    break;
                case PenLineCap.Triangle:
                    points.Add(point + forward);
                    break;
                case PenLineCap.Round:
                    AddArc(points, point, normal, Math.PI);
                    break;
            }
        }

        private void AddArc(List<Point> points, Point center, Vector from, double angle)
        {
            double step = 2 * Math.Acos(1 - Math.Min(1, _tolerance / _radius));
            int pieces = (int)Math.Clamp(Math.Ceiling(Math.Abs(angle) / Math.Max(step, 1e-3)), 1, MaximumPiecesPerCurve);
            for (int i = 1; i < pieces; i++)
            {
                (double sine, double cosine) = Math.SinCos(angle * i / pieces);
                points.Add(center + new Vector((from.X * cosine) - (from.Y * sine), (from.X * sine) + (from.Y * cosine)));
            }
        }

        private void AddFigure(List<Point> points)
        {
            var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
            points.RemoveAt(0);
            figure.Segments.Add(new PolyLineSegment(points, isStroked: true));
            _result.Figures.Add(figure);
        }
    }

    // ---- Outline and area ------------------------------------------------------------------------------------------------------------------------

    private readonly record struct Contour(Point[] Points, bool IsSecond);

    /// <summary>Which points are filled by one set of contours, or by two of them together.</summary>
    private readonly record struct Region(FillRule First, FillRule Second = FillRule.EvenOdd, GeometryCombineMode Mode = GeometryCombineMode.Union)
    {
        internal bool IsFilled(int firstWinding, int secondWinding)
        {
            bool first = First == FillRule.EvenOdd ? (firstWinding & 1) != 0 : firstWinding != 0;
            bool second = Second == FillRule.EvenOdd ? (secondWinding & 1) != 0 : secondWinding != 0;
            return Mode switch
            {
                GeometryCombineMode.Union => first || second,
                GeometryCombineMode.Intersect => first && second,
                GeometryCombineMode.Xor => first != second,
                _ => first && !second,
            };
        }
    }

    private readonly record struct Side(Point Top, Point Bottom, int Direction, bool IsSecond)
    {
        internal double XAt(double y) =>
            y <= Top.Y ? Top.X : y >= Bottom.Y ? Bottom.X : Top.X + ((Bottom.X - Top.X) * ((y - Top.Y) / (Bottom.Y - Top.Y)));
    }

    /// <summary>
    /// The boundary of the filled region as polygons that do not cross. Holes run against the contours around them, so both fill rules are valid.
    /// </summary>
    internal static PathGeometry Outline(Geometry.PathGeometryData data, double tolerance, ToleranceType type)
    {
        return TryGetFillContours([data], tolerance, type, out List<List<Contour>> clusters)
            ? GetOutline(clusters, new Region(data.FillRule), Matrix.Identity) : new PathGeometry();
    }

    /// <summary>The boundary of a boolean combination as polygons that do not cross. The operands may cross themselves in any way.</summary>
    internal static PathGeometry Combine(
        Geometry.PathGeometryData first, Geometry.PathGeometryData second, GeometryCombineMode mode, Matrix transform, double tolerance, ToleranceType type)
    {
        // The tolerance counts in the result.
        double scale = Math.Max(new Vector(transform.M11, transform.M12).Length, new Vector(transform.M21, transform.M22).Length);
        if (type == ToleranceType.Absolute && scale > 0)
        {
            tolerance /= scale;
        }

        return TryGetFillContours([first, second], tolerance, type, out List<List<Contour>> clusters)
            ? GetOutline(clusters, new Region(first.FillRule, second.FillRule, mode), transform) : new PathGeometry();
    }

    private static PathGeometry GetOutline(List<List<Contour>> clusters, Region region, Matrix transform)
    {
        var result = new PathGeometry();
        foreach (List<Contour> contours in clusters)
        {
            foreach (List<Point> contour in GetOutline(contours, region))
            {
                for (int i = 0; i < contour.Count; i++)
                {
                    contour[i] = transform.Transform(contour[i]);
                }

                var figure = new PathFigure { StartPoint = contour[0], IsClosed = true, IsFilled = true };
                contour.RemoveAt(0);
                figure.Segments.Add(new PolyLineSegment(contour, isStroked: true));
                result.Figures.Add(figure);
            }
        }

        return result;
    }

    /// <summary>The area of the filled region.</summary>
    internal static double GetArea(Geometry.PathGeometryData data, double tolerance, ToleranceType type)
    {
        double area = 0;
        if (TryGetFillContours([data], tolerance, type, out List<List<Contour>> clusters))
        {
            foreach (List<Contour> contours in clusters)
            {
                ScanBands(contours, new Region(data.FillRule), (top, bottom, sides) =>
                {
                    for (int i = 0; i < sides.Count; i += 2)
                    {
                        double y = top + ((bottom - top) / 2);
                        area += (sides[i + 1].XAt(y) - sides[i].XAt(y)) * (bottom - top);
                    }
                });
            }
        }

        return area;
    }

    // The filled figures as polygons, in groups whose bounds do not overlap. The letters of a text, for example, do not concern each other.
    private static bool TryGetFillContours(
        ReadOnlySpan<Geometry.PathGeometryData> operands, double tolerance, ToleranceType type, out List<List<Contour>> clusters)
    {
        clusters = [];
        List<Figure> figures = Read(operands[0]);
        int firstCount = figures.Count;
        if (operands.Length > 1)
        {
            figures.AddRange(Read(operands[1]));
        }

        if (!TryGetAbsoluteTolerance(figures, 0, tolerance, type, out double absolute))
        {
            return false;
        }

        var boxes = new List<Rect>();
        var points = new List<Point>();
        for (int index = 0; index < figures.Count; index++)
        {
            Figure figure = figures[index];
            if (!figure.IsFilled)
            {
                continue;
            }

            points.Clear();
            points.Add(figure.Start);
            foreach (Segment segment in figure.Segments)
            {
                if (segment.IsCurve)
                {
                    AddCurvePoints(points[^1], segment, absolute, points);
                }
                else
                {
                    points.Add(segment.Point1);
                }
            }

            var box = new Rect(points[0], points[0]);
            foreach (Point point in points)
            {
                box.Union(point);
            }

            // The union with one group can make the box reach another one that was passed already.
            List<Contour> cluster = [new Contour([.. points], index >= firstCount)];
            for (int i = 0; i < boxes.Count; i++)
            {
                if (boxes[i].IntersectsWith(box))
                {
                    box.Union(boxes[i]);
                    cluster.InsertRange(0, clusters[i]);
                    boxes.RemoveAt(i);
                    clusters.RemoveAt(i);
                    i = -1;
                }
            }

            boxes.Add(box);
            clusters.Add(cluster);
        }

        return true;
    }

    // Cuts the plane into horizontal bands at each vertex and each crossing, so that the sides have a fixed order within a band. Reports, from the top
    // to the bottom, the sides between which the region lies: the left and the right one of each piece. Contours may cross or touch in any way.
    private static void ScanBands(List<Contour> contours, Region region, Action<double, double, List<Side>> addBand)
    {
        var sides = new List<Side>();
        var cuts = new List<double>();
        foreach ((Point[] points, bool isSecond) in contours)
        {
            for (int i = 0; i < points.Length; i++)
            {
                Point from = points[i], to = points[(i + 1) % points.Length];
                cuts.Add(from.Y);
                if (from.Y != to.Y)
                {
                    sides.Add(from.Y < to.Y ? new Side(from, to, 1, isSecond) : new Side(to, from, -1, isSecond));
                }
            }
        }

        sides.Sort((a, b) => a.Top.Y.CompareTo(b.Top.Y));
        for (int i = 0; i < sides.Count; i++)
        {
            Side a = sides[i];
            for (int j = i + 1; j < sides.Count && sides[j].Top.Y < a.Bottom.Y; j++)
            {
                Side b = sides[j];
                double top = b.Top.Y, bottom = Math.Min(a.Bottom.Y, b.Bottom.Y);
                double above = a.XAt(top) - b.XAt(top), below = a.XAt(bottom) - b.XAt(bottom);
                if ((above < 0 && below > 0) || (above > 0 && below < 0))
                {
                    cuts.Add(top + ((bottom - top) * (above / (above - below))));
                }
            }
        }

        cuts.Sort();
        int added = 0;
        double bandTop = cuts[0];
        var active = new List<Side>();
        var crossings = new List<(double X, Side Side)>();
        var boundary = new List<Side>();
        foreach (double bandBottom in cuts)
        {
            double middle = bandTop + ((bandBottom - bandTop) / 2);
            if (!(middle > bandTop && middle < bandBottom))
            {
                continue;
            }

            while (added < sides.Count && sides[added].Top.Y < middle)
            {
                active.Add(sides[added++]);
            }

            active.RemoveAll(side => side.Bottom.Y <= middle);
            crossings.Clear();
            foreach (Side side in active)
            {
                crossings.Add((side.XAt(middle), side));
            }

            crossings.Sort((a, b) => a.X.CompareTo(b.X));
            boundary.Clear();
            int first = 0, second = 0;
            bool isFilled = false;
            double last = double.NaN;
            foreach ((double x, Side side) in crossings)
            {
                first += side.IsSecond ? 0 : side.Direction;
                second += side.IsSecond ? side.Direction : 0;
                if (isFilled != region.IsFilled(first, second))
                {
                    // A piece or a gap without width, where two contours share an edge, is none.
                    if (x == last)
                    {
                        boundary.RemoveAt(boundary.Count - 1);
                        last = double.NaN;
                    }
                    else
                    {
                        boundary.Add(side);
                        last = x;
                    }

                    isFilled = !isFilled;
                }
            }

            addBand(bandTop, bandBottom, boundary);
            bandTop = bandBottom;
        }
    }

    private sealed class Chain
    {
        internal readonly LinkedList<Point> Points = [];
    }

    // Along a line between two bands, each side that ends there above and each one that starts there below changes whether exactly one of the bands is
    // filled. So the line is part of the boundary between the first and the second of these points, the third and the fourth and so on, and each point
    // is the end of one side and of one such piece: the contours are always closed, whatever the rounding errors are.
    private static List<List<Point>> GetOutline(List<Contour> contours, Region region)
    {
        var result = new List<List<Point>>();
        double extent = 0;
        Point origin = contours[0].Points[0];
        foreach (Contour contour in contours)
        {
            foreach (Point point in contour.Points)
            {
                extent = Math.Max(extent, Math.Max(Math.Abs(point.X - origin.X), Math.Abs(point.Y - origin.Y)));
            }
        }

        // The open chains end at the current line: a left boundary with its first point, as it runs up, and a right boundary with its last point.
        var above = new List<(Side Side, Chain Chain)>();
        double line = double.NaN;
        ScanBands(contours, region, (top, bottom, sides) =>
        {
            Connect(top, sides);
            line = bottom;
        });
        Connect(line, []);
        return result;

        void Connect(double y, List<Side> sides)
        {
            var ends = new List<(double X, bool IsAbove, bool IsLeft, int Index)>();
            var below = new (Side Side, Chain Chain)[sides.Count];
            double x = double.NegativeInfinity;
            for (int i = 0; i < above.Count; i++)
            {
                ends.Add((x = Math.Max(x, above[i].Side.XAt(y)), true, (i & 1) == 0, i)); // sides that meet here can be out of order by rounding
            }

            x = double.NegativeInfinity;
            for (int i = 0; i < sides.Count; i++)
            {
                ends.Add((x = Math.Max(x, sides[i].XAt(y)), false, (i & 1) == 0, i));
            }

            ends.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Index != b.Index ? a.Index.CompareTo(b.Index) : b.IsAbove.CompareTo(a.IsAbove));
            for (int i = 0; i < ends.Count; i += 2)
            {
                var first = ends[i];
                var second = ends[i + 1];
                Point firstPoint = new(first.X, y), secondPoint = new(second.X, y);
                if (first.IsAbove && second.IsAbove)
                {
                    // Two boundaries end here.
                    (int left, int right) = first.IsLeft ? (first.Index, second.Index) : (second.Index, first.Index);
                    (Point leftPoint, Point rightPoint) = first.IsLeft ? (firstPoint, secondPoint) : (secondPoint, firstPoint);
                    Join(above[left].Chain, above[right].Chain, leftPoint, rightPoint, below);
                }
                else if (!first.IsAbove && !second.IsAbove)
                {
                    // Two boundaries start here: up the left one, then down the right one.
                    var chain = new Chain();
                    chain.Points.AddLast(first.IsLeft ? firstPoint : secondPoint);
                    chain.Points.AddLast(first.IsLeft ? secondPoint : firstPoint);
                    below[first.Index] = (sides[first.Index], chain);
                    below[second.Index] = (sides[second.Index], chain);
                }
                else
                {
                    // One goes on, perhaps with a step.
                    var upper = first.IsAbove ? first : second;
                    var lower = first.IsAbove ? second : first;
                    (Side side, Chain chain) = above[upper.Index];
                    if (side != sides[lower.Index])
                    {
                        Point upperPoint = new(upper.X, y), lowerPoint = new(lower.X, y);
                        if (upper.IsLeft)
                        {
                            chain.Points.AddFirst(upperPoint);
                            chain.Points.AddFirst(lowerPoint);
                        }
                        else
                        {
                            chain.Points.AddLast(upperPoint);
                            chain.Points.AddLast(lowerPoint);
                        }
                    }

                    below[lower.Index] = (sides[lower.Index], chain);
                }
            }

            above.Clear();
            above.AddRange(below);
        }

        // The left boundary begins with its first point, the right one ends with its last point: the latter runs on into the former.
        void Join(Chain left, Chain right, Point leftPoint, Point rightPoint, (Side Side, Chain Chain)[] below)
        {
            right.Points.AddLast(rightPoint);
            left.Points.AddFirst(leftPoint);
            if (left != right)
            {
                // The joined chain keeps the beginning of the right one and the end of the left one.
                foreach (Point point in left.Points)
                {
                    right.Points.AddLast(point);
                }

                for (int i = 0; i < above.Count; i++)
                {
                    if (above[i].Chain == left)
                    {
                        above[i] = (above[i].Side, right);
                    }
                }

                for (int i = 0; i < below.Length; i++)
                {
                    if (below[i].Chain == left)
                    {
                        below[i].Chain = right;
                    }
                }

                return;
            }

            double tolerance = extent * 1e-9; // what rounding can leave where sides cross
            var contour = new List<Point>();
            double twice = 0;
            foreach (Point point in right.Points)
            {
                if (contour.Count == 0 || (point - contour[^1]).Length > tolerance)
                {
                    contour.Add(point);
                }
            }

            while (contour.Count > 1 && (contour[0] - contour[^1]).Length <= tolerance)
            {
                contour.RemoveAt(contour.Count - 1);
            }

            for (int i = 1; i < contour.Count - 1; i++)
            {
                twice += Vector.CrossProduct(contour[i] - contour[0], contour[i + 1] - contour[0]);
            }

            if (Math.Abs(twice) > extent * extent * 1e-12)
            {
                result.Add(contour);
            }
        }
    }

    // ---- Arc -------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Approximates an arc, defined as in SVG, by cubic curves of up to 90 degrees and writes three points for each.
    /// Returns their number: 0 for a line to the end point, whose coordinates are then the first point, and -1 for no segment at all.
    /// </summary>
    internal static int ArcToBezier(
        Point start, Size size, double rotation, bool isLargeArc, SweepDirection sweepDirection, Point end, Span<Point> points)
    {
        points[0] = end;
        Vector half = (end - start) / 2;
        if (half.LengthSquared < Fuzz * Fuzz)
        {
            return -1;
        }

        double radiusX = Math.Abs(size.Width), radiusY = Math.Abs(size.Height);
        double smallest = half.Length * Fuzz;
        if (radiusX <= smallest || radiusY <= smallest)
        {
            return 0;
        }

        // To the coordinates in which the ellipse is a unit circle and the middle of the chord is the origin.
        (double sine, double cosine) = Math.SinCos(-rotation * Math.PI / 180);
        double x = ((half.X * cosine) - (half.Y * sine)) / radiusX;
        double y = ((half.X * sine) + (half.Y * cosine)) / radiusY;
        double halfChordSquared = (x * x) + (y * y);
        double centerX = 0, centerY = 0;
        if (halfChordSquared > 1)
        {
            // The ellipse is too small to reach both points: enlarge it.
            double scale = Math.Sqrt(halfChordSquared);
            radiusX *= scale;
            radiusY *= scale;
            x /= scale;
            y /= scale;
        }
        else
        {
            double distance = Math.Sqrt((1 - halfChordSquared) / halfChordSquared);
            distance = isLargeArc != (sweepDirection == SweepDirection.Clockwise) ? distance : -distance;
            centerX = -distance * y;
            centerY = distance * x;
        }

        double angle = Math.Atan2(-y - centerY, -x - centerX);
        double sweep = Math.Atan2(y - centerY, x - centerX) - angle;
        if (sweepDirection == SweepDirection.Clockwise)
        {
            sweep += sweep < 0 ? 2 * Math.PI : 0;
        }
        else
        {
            sweep -= sweep > 0 ? 2 * Math.PI : 0;
        }

        int pieces = Math.Clamp((int)Math.Ceiling((Math.Abs(sweep) / (Math.PI / 2)) - Fuzz), 1, 4);
        double step = sweep / pieces;
        double control = 4.0 / 3 * Math.Tan(step / 4);
        Point middle = start + half;
        Point FromCircle(double circleX, double circleY)
        {
            double ellipseX = (circleX + centerX) * radiusX, ellipseY = (circleY + centerY) * radiusY;
            return new Point(middle.X + (cosine * ellipseX) + (sine * ellipseY), middle.Y - (sine * ellipseX) + (cosine * ellipseY));
        }

        for (int i = 0; i < pieces; i++)
        {
            (double startSine, double startCosine) = Math.SinCos(angle + (i * step));
            (double endSine, double endCosine) = Math.SinCos(angle + ((i + 1) * step));
            points[3 * i] = FromCircle(startCosine - (control * startSine), startSine + (control * startCosine));
            points[(3 * i) + 1] = FromCircle(endCosine + (control * endSine), endSine - (control * endCosine));
            points[(3 * i) + 2] = i == pieces - 1 ? end : FromCircle(endCosine, endSine);
        }

        return pieces;
    }
}
