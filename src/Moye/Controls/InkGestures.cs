using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;

namespace Moye.Controls;

/// <summary>
/// Recognizes the optional pen gestures: a back-and-forth scribble that erases the
/// ink beneath it, and a closed loop that becomes a lasso when tapped inside.
/// Thresholds are page DIP divided by the current zoom so they feel the same on screen.
/// </summary>
public static class InkGestures
{
    public const int MinimumScribbleReversals = 4;
    public const long LoopTapWindowMilliseconds = 1500;
    public const double MaximumTapSizeScreenDip = 8;

    /// <summary>A scribble goes back and forth along its long axis at least four times.</summary>
    public static bool IsScribble(IReadOnlyList<Point> points, double zoom = 1)
    {
        if (points.Count < 12 || !double.IsFinite(zoom) || zoom <= 0) return false;
        var path = ShapeGeometry.Resample(points, 128);
        var mean = new Point(path.Average(p => p.X), path.Average(p => p.Y));
        double xx = 0, xy = 0, yy = 0;
        foreach (var p in path) { var d = p - mean; xx += d.X * d.X; xy += d.X * d.Y; yy += d.Y * d.Y; }
        var angle = .5 * Math.Atan2(2 * xy, xx - yy);
        var axis = new Vector(Math.Cos(angle), Math.Sin(angle));
        var projections = path.Select(p => (p - mean) * axis).ToArray();
        var extent = projections.Max() - projections.Min();
        if (extent * zoom < 24) return false;
        // Count turns along the long axis, ignoring jitter shorter than a quarter of its extent.
        var hysteresis = Math.Max(4 / zoom, extent * .25);
        var reversals = 0; var direction = 0; var extreme = projections[0];
        foreach (var value in projections)
        {
            if (direction == 0)
            {
                if (Math.Abs(value - extreme) >= hysteresis) { direction = Math.Sign(value - extreme); extreme = value; }
            }
            else if (direction * (value - extreme) > 0) extreme = value; // Still travelling: follow the extreme.
            else if (Math.Abs(value - extreme) >= hysteresis) { reversals++; direction = -direction; extreme = value; }
        }
        return reversals >= MinimumScribbleReversals && PathLength(path) >= extent * 3.5;
    }

    /// <summary>Returns the loop's polygon when a stroke closes on itself around an area.</summary>
    public static IReadOnlyList<Point>? Loop(IReadOnlyList<Point> points, double zoom = 1)
    {
        if (points.Count < 8 || !double.IsFinite(zoom) || zoom <= 0) return null;
        var length = PathLength(points);
        var bounds = new Rect(points[0], points[0]);
        foreach (var point in points) bounds.Union(point);
        if (length * zoom < 120 || Math.Min(bounds.Width, bounds.Height) * zoom < 30) return null;
        var gap = (points[^1] - points[0]).Length;
        if (gap > Math.Max(28 / zoom, length * .12)) return null;
        return points;
    }

    /// <summary>A pen tap: a stroke whose points all fit in a few screen pixels.</summary>
    public static bool IsTap(Stroke stroke, double zoom = 1)
    {
        var bounds = stroke.StylusPoints.Aggregate(Rect.Empty, (rect, point) => { rect.Union(new Point(point.X, point.Y)); return rect; });
        return !bounds.IsEmpty && Math.Max(bounds.Width, bounds.Height) * zoom <= MaximumTapSizeScreenDip;
    }

    public static bool Contains(IReadOnlyList<Point> polygon, Point point)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i]; var b = polygon[j];
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    public static IReadOnlyList<Point> Points(Stroke stroke) => stroke.StylusPoints.Select(point => new Point(point.X, point.Y)).ToArray();

    /// <summary>Strokes mostly covered by a scribble's area, excluding the scribble itself.</summary>
    public static StrokeCollection ScribbledStrokes(StrokeCollection strokes, Stroke scribble)
    {
        var bounds = scribble.GetBounds();
        bounds.Inflate(2, 2);
        var area = new[] { bounds.TopLeft, bounds.TopRight, bounds.BottomRight, bounds.BottomLeft };
        var hits = strokes.HitTest(area, 50);
        hits.Remove(scribble);
        return hits;
    }

    private static double PathLength(IReadOnlyList<Point> points)
    {
        double length = 0;
        for (var i = 1; i < points.Count; i++) length += (points[i] - points[i - 1]).Length;
        return length;
    }
}
