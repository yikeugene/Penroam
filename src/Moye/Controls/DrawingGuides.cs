using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Moye.Controls;

/// <summary>Turns the points of one pen stroke into the line or arc it should follow.</summary>
public interface IInkGuideSnap
{
    IReadOnlyList<Point> Outline(IReadOnlyList<Point> samples);
}

/// <summary>
/// A straight ruler in page DIP. A stroke that starts near either long edge follows that
/// edge, offset by half the pen width so the ink sits beside the ruler, not under it.
/// </summary>
public sealed class RulerGuide
{
    public const double SnapDistanceScreenDip = 20;
    public Point Center { get; set; }
    /// <summary>Clockwise degrees from the page's horizontal.</summary>
    public double Angle { get; set; }
    public double Length { get; set; } = 640;
    public double Thickness { get; set; } = 72;

    public Vector Axis => new(Math.Cos(Angle * Math.PI / 180), Math.Sin(Angle * Math.PI / 180));
    public Vector Normal => new(-Axis.Y, Axis.X);

    public IInkGuideSnap? Begin(Point start, double zoom, double inkWidth)
    {
        if (!double.IsFinite(zoom) || zoom <= 0) return null;
        var tolerance = SnapDistanceScreenDip / zoom;
        foreach (var side in new[] { -1, 1 })
        {
            var edge = Center + Normal * side * Thickness / 2;
            var offset = (start - edge) * Normal * side;
            var along = (start - edge) * Axis;
            // From just inside the ruler to a little way outside, along its length.
            if (offset >= -tolerance && offset <= tolerance && Math.Abs(along) <= Length / 2 + tolerance)
                return new LineSnap(edge + Normal * side * Math.Max(0, inkWidth) / 2, Axis);
        }
        return null;
    }

    public bool Contains(Point point)
    {
        var local = point - Center;
        return Math.Abs(local * Axis) <= Length / 2 && Math.Abs(local * Normal) <= Thickness / 2;
    }

    private sealed class LineSnap(Point origin, Vector axis) : IInkGuideSnap
    {
        public IReadOnlyList<Point> Outline(IReadOnlyList<Point> samples)
        {
            if (samples.Count == 0) return [origin];
            // Cover everything the pen travelled along the edge, from either direction.
            var first = (samples[0] - origin) * axis;
            double minimum = first, maximum = first;
            foreach (var sample in samples)
            {
                var along = (sample - origin) * axis;
                minimum = Math.Min(minimum, along); maximum = Math.Max(maximum, along);
            }
            return [origin + axis * minimum, origin + axis * maximum];
        }
    }
}

/// <summary>
/// A half-circle protractor. A stroke started at its center draws a ray at a whole-degree
/// angle; one started on its arc follows the arc.
/// </summary>
public sealed class ProtractorGuide
{
    public const double CenterSnapScreenDip = 28;
    public const double ArcSnapScreenDip = 18;
    public Point Center { get; set; }
    /// <summary>Clockwise degrees of the baseline from the page's horizontal.</summary>
    public double Angle { get; set; }
    public double Radius { get; set; } = 150;

    /// <summary>The direction of a protractor reading, measured counterclockwise above the baseline.</summary>
    public Vector Direction(double degrees)
    {
        var radians = (Angle - degrees) * Math.PI / 180;
        return new Vector(Math.Cos(radians), Math.Sin(radians));
    }

    /// <summary>The reading for a page point, in degrees: 0 along the baseline, 90 straight up.</summary>
    public double Reading(Point point)
    {
        var local = point - Center;
        return Normalize(Angle - Math.Atan2(local.Y, local.X) * 180 / Math.PI);
    }

    public IInkGuideSnap? Begin(Point start, double zoom, double inkWidth)
    {
        if (!double.IsFinite(zoom) || zoom <= 0) return null;
        var distance = (start - Center).Length;
        if (distance * zoom <= CenterSnapScreenDip) return new RaySnap(this);
        var reading = Reading(start);
        if (Math.Abs(distance - Radius) * zoom <= ArcSnapScreenDip && reading <= 180)
            return new ArcSnap(this, Radius + Math.Max(0, inkWidth) / 2);
        return null;
    }

    private static double Normalize(double degrees)
    {
        var value = degrees % 360;
        return value < 0 ? value + 360 : value;
    }

    private sealed class RaySnap(ProtractorGuide guide) : IInkGuideSnap
    {
        public IReadOnlyList<Point> Outline(IReadOnlyList<Point> samples)
        {
            var far = samples.Count == 0 ? guide.Center : samples.MaxBy(sample => (sample - guide.Center).Length);
            var length = (far - guide.Center).Length;
            if (length < 1e-6) return [guide.Center];
            var reading = Math.Round(guide.Reading(far));
            return [guide.Center, guide.Center + guide.Direction(reading) * length];
        }
    }

    private sealed class ArcSnap(ProtractorGuide guide, double radius) : IInkGuideSnap
    {
        public IReadOnlyList<Point> Outline(IReadOnlyList<Point> samples)
        {
            if (samples.Count == 0) return [];
            // Unwrap so a stroke crossing 0°/360° keeps travelling the same way.
            var previous = guide.Reading(samples[0]);
            double current = previous, minimum = previous, maximum = previous;
            foreach (var sample in samples.Skip(1))
            {
                var reading = guide.Reading(sample);
                var step = reading - previous;
                if (step > 180) step -= 360; else if (step < -180) step += 360;
                current += step; previous = reading;
                minimum = Math.Min(minimum, current); maximum = Math.Max(maximum, current);
            }
            var count = Math.Max(2, (int)Math.Ceiling((maximum - minimum) / 2) + 1);
            return [.. Enumerable.Range(0, count).Select(i => guide.Center + guide.Direction(minimum + (maximum - minimum) * i / (count - 1)) * radius)];
        }
    }
}

/// <summary>Draws the visible ruler and protractor. Never hit-tested: the pen draws through it.</summary>
internal sealed class GuideVisual : FrameworkElement
{
    private static readonly Brush Fill = Frozen(new SolidColorBrush(Color.FromArgb(150, 214, 226, 238)));
    private static readonly Pen Edge = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(220, 52, 82, 120)), 1.2));
    private static readonly Pen Tick = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(220, 40, 58, 84)), .8));
    private static readonly Brush Label = Frozen(new SolidColorBrush(Color.FromRgb(40, 58, 84)));
    private const double Millimeter = 96 / 25.4;

    public RulerGuide? Ruler { get; set; }
    public ProtractorGuide? Protractor { get; set; }

    public GuideVisual() { IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext context)
    {
        if (Ruler is { } ruler) DrawRuler(context, ruler);
        if (Protractor is { } protractor) DrawProtractor(context, protractor);
    }

    private void DrawRuler(DrawingContext context, RulerGuide ruler)
    {
        context.PushTransform(new RotateTransform(ruler.Angle, ruler.Center.X, ruler.Center.Y));
        var body = new Rect(ruler.Center.X - ruler.Length / 2, ruler.Center.Y - ruler.Thickness / 2, ruler.Length, ruler.Thickness);
        context.DrawRoundedRectangle(Fill, Edge, body, 6, 6);
        var count = (int)Math.Floor(ruler.Length / Millimeter);
        var start = body.Left + (ruler.Length - count * Millimeter) / 2;
        for (var i = 0; i <= count; i++)
        {
            var x = start + i * Millimeter;
            var length = i % 10 == 0 ? 16 : i % 5 == 0 ? 11 : 6;
            context.DrawLine(Tick, new Point(x, body.Top), new Point(x, body.Top + length));
            context.DrawLine(Tick, new Point(x, body.Bottom), new Point(x, body.Bottom - length));
            if (i % 10 == 0 && i > 0 && i < count) DrawLabel(context, (i / 10).ToString(CultureInfo.InvariantCulture), new Point(x, body.Top + 26), 10);
        }
        DrawLabel(context, Math.Round(Normalized(ruler.Angle)).ToString(CultureInfo.InvariantCulture) + "°", new Point(ruler.Center.X, body.Bottom - 26), 12);
        context.Pop();
    }

    private void DrawProtractor(DrawingContext context, ProtractorGuide protractor)
    {
        var center = protractor.Center;
        var radius = protractor.Radius;
        var figure = new PathFigure { StartPoint = center + protractor.Direction(0) * radius, IsClosed = true };
        figure.Segments.Add(new ArcSegment(center + protractor.Direction(180) * radius, new Size(radius, radius), 0, false, SweepDirection.Counterclockwise, true));
        context.DrawGeometry(Fill, Edge, new PathGeometry([figure]));
        for (var degree = 0; degree <= 180; degree++)
        {
            var direction = protractor.Direction(degree);
            var length = degree % 10 == 0 ? 16 : degree % 5 == 0 ? 11 : 6;
            context.DrawLine(Tick, center + direction * radius, center + direction * (radius - length));
            if (degree % 30 == 0) context.DrawLine(Tick, center + direction * 22, center + direction * (radius - 34));
            if (degree % 10 == 0) DrawLabel(context, degree.ToString(CultureInfo.InvariantCulture), center + direction * (radius - 26), 10);
        }
        context.DrawEllipse(null, Edge, center, 4, 4);
    }

    private void DrawLabel(DrawingContext context, string text, Point center, double size)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Label,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        context.DrawText(formatted, new Point(center.X - formatted.Width / 2, center.Y - formatted.Height / 2));
    }

    private static double Normalized(double degrees) { var value = degrees % 180; return value < 0 ? value + 180 : value; }

    private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }
}
