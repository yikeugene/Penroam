using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using Moye.Models;

namespace Moye.Controls;

/// <summary>
/// Ideal shape outlines in page DIP, for the Shape tool and for recognizing a held
/// hand-drawn shape. Shapes are ordinary ink strokes: they erase, select, export
/// and back up exactly like handwriting, so no notebook format is involved.
/// </summary>
public static class ShapeGeometry
{
    private const int EllipseSegments = 72;
    private const double SnapDegrees = 4;

    /// <summary>Builds the outline from a drag. Constrained drags make squares, circles and 45° lines.</summary>
    public static IReadOnlyList<Point> Outline(ShapeKind kind, Point start, Point end, bool constrain = false)
    {
        if (kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            end = SnapAngle(start, end, constrain);
            if (kind == ShapeKind.Line) return [start, end];
            var direction = end - start;
            var length = direction.Length;
            if (length < 1e-9) return [start, end];
            direction /= length;
            var head = Math.Clamp(length * .25, 6, 28);
            var back = end - direction * head;
            var normal = new Vector(-direction.Y, direction.X) * head * .55;
            return [start, end, back + normal, end, back - normal];
        }
        var bounds = new Rect(start, end);
        if (constrain || IsNearlySquare(bounds))
        {
            var side = Math.Max(bounds.Width, bounds.Height);
            bounds = new Rect(start.X <= end.X ? start.X : start.X - side, start.Y <= end.Y ? start.Y : start.Y - side, side, side);
        }
        return kind switch
        {
            ShapeKind.Ellipse => Ellipse(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), bounds.Width / 2, bounds.Height / 2, 0),
            ShapeKind.Triangle => [new Point(bounds.X + bounds.Width / 2, bounds.Top), bounds.BottomRight, bounds.BottomLeft, new Point(bounds.X + bounds.Width / 2, bounds.Top)],
            _ => [bounds.TopLeft, bounds.TopRight, bounds.BottomRight, bounds.BottomLeft, bounds.TopLeft]
        };
    }

    /// <summary>
    /// Replaces a collected stroke's points with an outline. The point description,
    /// stroke properties and drawing attributes are kept; pressure becomes even so the
    /// shape has one width. The source stroke is not modified.
    /// </summary>
    public static Stroke CreateStroke(Stroke source, IReadOnlyList<Point> outline)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (outline.Count == 0 || outline.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y)))
            throw new ArgumentException("A shape needs finite points.", nameof(outline));
        var stroke = source.Clone();
        var template = source.StylusPoints[0];
        var points = new StylusPointCollection(source.StylusPoints.Description, outline.Count);
        foreach (var point in outline)
        {
            var sample = template;
            sample.X = point.X; sample.Y = point.Y;
            sample.PressureFactor = .5f;
            points.Add(sample);
        }
        stroke.StylusPoints = points;
        stroke.DrawingAttributes.FitToCurve = false;
        stroke.DrawingAttributes.IgnorePressure = true;
        return stroke;
    }

    public static IReadOnlyList<Point> Ellipse(Point center, double radiusX, double radiusY, double angleDegrees)
    {
        var points = new Point[EllipseSegments + 1];
        var angle = angleDegrees * Math.PI / 180;
        var (sin, cos) = Math.SinCos(angle);
        for (var i = 0; i < EllipseSegments; i++)
        {
            var t = 2 * Math.PI * i / EllipseSegments;
            var x = radiusX * Math.Cos(t); var y = radiusY * Math.Sin(t);
            points[i] = new Point(center.X + x * cos - y * sin, center.Y + x * sin + y * cos);
        }
        points[^1] = points[0]; // Close exactly, without a rounding seam.
        return points;
    }

    /// <summary>
    /// Recognizes a closed hand-drawn triangle, rectangle, other quadrilateral or ellipse.
    /// <paramref name="minimumSize"/> is in page DIP. Returns null for open or unclear strokes.
    /// </summary>
    public static (ShapeKind Kind, IReadOnlyList<Point> Outline)? Recognize(IReadOnlyList<Point> points, double minimumSize = 24)
    {
        if (points.Count < 8) return null;
        var path = Resample(points, 96);
        if (path.Count < 8) return null;
        var bounds = Bounds(path);
        var diagonal = Math.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height);
        if (bounds.Width < minimumSize && bounds.Height < minimumSize || Math.Min(bounds.Width, bounds.Height) < minimumSize / 3) return null;
        var length = PathLength(path);
        // Closed: the pen returns near where it started, without a long trailing tail.
        if ((path[^1] - path[0]).Length > Math.Max(minimumSize * .75, diagonal * .22) || length < diagonal * 1.8) return null;

        // Offer every plausible ideal shape and keep the one closest to what was drawn.
        var candidates = new List<(ShapeKind Kind, IReadOnlyList<Point> Outline)>();
        var corners = Corners(path, diagonal * .09);
        if (corners.Count == 3) candidates.Add((ShapeKind.Triangle, Close(corners)));
        if (corners.Count == 4) candidates.Add((ShapeKind.Rectangle, Quadrilateral(corners)));
        if (FitEllipse(path) is { } fit) candidates.Add((ShapeKind.Ellipse, Ellipse(fit.Center, fit.RadiusX, fit.RadiusY, fit.Angle)));
        if (candidates.Count == 0) return null;
        var best = candidates.MinBy(candidate => OutlineError(path, candidate.Outline));
        return OutlineError(path, best.Outline) <= diagonal * MaximumOutlineError ? best : null;
    }

    /// <summary>Mean distance from the drawn path to an outline, as a share of the shape's diagonal.</summary>
    public const double MaximumOutlineError = .055;

    internal static double OutlineError(IReadOnlyList<Point> path, IReadOnlyList<Point> outline)
    {
        double total = 0;
        foreach (var point in path)
        {
            var nearest = double.MaxValue;
            for (var i = 1; i < outline.Count; i++) nearest = Math.Min(nearest, SegmentDistance(point, outline[i - 1], outline[i]));
            total += nearest;
        }
        return total / path.Count;
    }

    private static double SegmentDistance(Point point, Point a, Point b)
    {
        var segment = b - a;
        var squared = segment.LengthSquared;
        if (squared < 1e-12) return (point - a).Length;
        var t = Math.Clamp((point - a) * segment / squared, 0, 1);
        return (point - (a + segment * t)).Length;
    }

    private static Point SnapAngle(Point start, Point end, bool constrain)
    {
        var vector = end - start;
        if (vector.Length < 1e-9) return end;
        var degrees = Math.Atan2(vector.Y, vector.X) * 180 / Math.PI;
        var snapped = Math.Round(degrees / 45) * 45;
        if (!constrain && Math.Abs(snapped - degrees) > SnapDegrees) return end;
        var radians = snapped * Math.PI / 180;
        return start + new Vector(Math.Cos(radians), Math.Sin(radians)) * vector.Length;
    }

    private static bool IsNearlySquare(Rect bounds) =>
        bounds.Width > 0 && bounds.Height > 0 && Math.Abs(bounds.Width - bounds.Height) <= Math.Max(bounds.Width, bounds.Height) * .06;

    /// <summary>Straightens a drawn quadrilateral; nearly right angles become a true rectangle.</summary>
    private static IReadOnlyList<Point> Quadrilateral(IReadOnlyList<Point> corners)
    {
        var rightAngles = Enumerable.Range(0, 4).All(i =>
        {
            var a = corners[(i + 3) % 4] - corners[i]; var b = corners[(i + 1) % 4] - corners[i];
            var cosine = Math.Abs(a * b / (a.Length * b.Length));
            return cosine < Math.Cos(72 * Math.PI / 180);
        });
        if (!rightAngles) return Close(corners);
        // Orient the rectangle along the longest edge; snap a near-level edge to level.
        var longest = Enumerable.Range(0, 4).Select(i => corners[(i + 1) % 4] - corners[i]).MaxBy(edge => edge.Length);
        var angle = Math.Atan2(longest.Y, longest.X) * 180 / Math.PI;
        var level = Math.Round(angle / 90) * 90;
        if (Math.Abs(level - angle) <= 6) angle = level;
        var radians = angle * Math.PI / 180;
        var u = new Vector(Math.Cos(radians), Math.Sin(radians));
        var v = new Vector(-u.Y, u.X);
        var center = new Point(corners.Average(p => p.X), corners.Average(p => p.Y));
        var halfU = corners.Max(p => Math.Abs((p - center) * u)) * .5 + corners.Min(p => Math.Abs((p - center) * u)) * .5;
        var halfV = corners.Max(p => Math.Abs((p - center) * v)) * .5 + corners.Min(p => Math.Abs((p - center) * v)) * .5;
        return [center - u * halfU - v * halfV, center + u * halfU - v * halfV, center + u * halfU + v * halfV, center - u * halfU + v * halfV, center - u * halfU - v * halfV];
    }

    private static IReadOnlyList<Point> Close(IReadOnlyList<Point> corners) => [.. corners, corners[0]];

    /// <summary>Corner points of a closed path by Ramer–Douglas–Peucker simplification.</summary>
    internal static IReadOnlyList<Point> Corners(IReadOnlyList<Point> path, double tolerance)
    {
        // Split the loop at the point farthest from its start, then simplify both halves.
        var far = 0;
        for (var i = 1; i < path.Count; i++) if ((path[i] - path[0]).Length > (path[far] - path[0]).Length) far = i;
        if (far == 0) return [];
        var first = Simplify(path, 0, far, tolerance);
        var second = Simplify(path, far, path.Count - 1, tolerance);
        var corners = first.Concat(second.Skip(1)).ToList();
        // The loop's end meets its start: merge them and any corner closer than the tolerance.
        corners.RemoveAt(corners.Count - 1);
        for (var i = corners.Count - 1; i > 0 && corners.Count > 2; i--)
            if ((corners[i] - corners[i - 1]).Length < tolerance * 1.5) corners.RemoveAt(i);
        // The start of a loop is rarely a true corner: drop it when it lies on a straight edge.
        if (corners.Count > 3)
        {
            var previous = corners[^1]; var next = corners[1];
            if (Distance(corners[0], previous, next) < tolerance) corners.RemoveAt(0);
        }
        return corners;
    }

    private static List<Point> Simplify(IReadOnlyList<Point> path, int start, int end, double tolerance)
    {
        var keep = new bool[end - start + 1];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((start, end));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            var index = -1; var maximum = tolerance;
            for (var i = a + 1; i < b; i++)
            {
                var distance = Distance(path[i], path[a], path[b]);
                if (distance > maximum) { maximum = distance; index = i; }
            }
            if (index < 0) continue;
            keep[index - start] = true;
            stack.Push((a, index)); stack.Push((index, b));
        }
        return Enumerable.Range(start, end - start + 1).Where(i => keep[i - start]).Select(i => path[i]).ToList();
    }

    private static double Distance(Point point, Point a, Point b)
    {
        var segment = b - a;
        if (segment.Length < 1e-9) return (point - a).Length;
        return Math.Abs(Vector.CrossProduct(segment, point - a)) / segment.Length;
    }

    private readonly record struct EllipseFit(Point Center, double RadiusX, double RadiusY, double Angle);

    /// <summary>Principal-axis ellipse through the path's extents.</summary>
    private static EllipseFit? FitEllipse(IReadOnlyList<Point> path)
    {
        var mean = new Point(path.Average(p => p.X), path.Average(p => p.Y));
        double xx = 0, xy = 0, yy = 0;
        foreach (var p in path) { var d = p - mean; xx += d.X * d.X; xy += d.X * d.Y; yy += d.Y * d.Y; }
        var angle = .5 * Math.Atan2(2 * xy, xx - yy);
        var u = new Vector(Math.Cos(angle), Math.Sin(angle)); var v = new Vector(-u.Y, u.X);
        double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
        foreach (var p in path)
        {
            var d = p - mean; var a = d * u; var b = d * v;
            minU = Math.Min(minU, a); maxU = Math.Max(maxU, a); minV = Math.Min(minV, b); maxV = Math.Max(maxV, b);
        }
        var radiusX = (maxU - minU) / 2; var radiusY = (maxV - minV) / 2;
        if (radiusX < 1 || radiusY < 1) return null;
        var center = mean + u * ((maxU + minU) / 2) + v * ((maxV + minV) / 2);
        var degrees = angle * 180 / Math.PI;
        // Nearly level or upright ellipses and nearly round circles become exact.
        var level = Math.Round(degrees / 90) * 90;
        if (Math.Abs(level - degrees) <= 8) degrees = level;
        if (Math.Abs(radiusX - radiusY) <= Math.Max(radiusX, radiusY) * .08) radiusX = radiusY = (radiusX + radiusY) / 2;
        return new EllipseFit(center, radiusX, radiusY, degrees);
    }

    internal static List<Point> Resample(IReadOnlyList<Point> points, int count)
    {
        var length = PathLength(points);
        if (length <= 0) return [points[0]];
        var step = length / (count - 1);
        var result = new List<Point>(count) { points[0] };
        var carried = 0d;
        for (var i = 1; i < points.Count; i++)
        {
            var a = points[i - 1]; var b = points[i];
            var segment = (b - a).Length;
            while (carried + segment >= step && segment > 0)
            {
                var t = (step - carried) / segment;
                a += (b - a) * t;
                result.Add(a);
                segment = (b - a).Length;
                carried = 0;
            }
            carried += segment;
        }
        if (result.Count < count) result.Add(points[^1]);
        return result;
    }

    private static double PathLength(IReadOnlyList<Point> points)
    {
        double length = 0;
        for (var i = 1; i < points.Count; i++) length += (points[i] - points[i - 1]).Length;
        return length;
    }

    private static Rect Bounds(IReadOnlyList<Point> points)
    {
        var bounds = new Rect(points[0], points[0]);
        foreach (var point in points) bounds.Union(point);
        return bounds;
    }
}
