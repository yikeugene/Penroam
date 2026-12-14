using System.Windows;

namespace Moye.Controls;

/// <summary>Screen edge that holds the floating writing toolbar in paper-only and full-screen layouts.</summary>
public enum ToolbarEdge { Top, Bottom, Left, Right }

/// <summary>
/// Pure math for tablet-style viewport gestures: live pinch limits, the resting
/// zoom chosen on release, elastic edges and toolbar docking. Owns no WPF state.
/// </summary>
public static class ViewportGestureMath
{
    public const double MinimumZoom = .25;
    public const double MaximumZoom = 4;
    /// <summary>A release within this ratio of Fit Width rests exactly at Fit Width.</summary>
    public const double FitWidthSnapRatio = .06;
    /// <summary>A release within this ratio of the starting zoom is a pan or tap, not a zoom.</summary>
    public const double UnchangedZoomRatio = .01;
    /// <summary>Beyond a zoom limit, a pinch can stretch at most this factor (in log space) before resisting fully.</summary>
    private const double ZoomStretchLog = .35;

    /// <summary>
    /// Elastic displacement for a finger that travelled <paramref name="overshoot"/> DIP past an edge.
    /// It starts at the finger's speed and approaches, but never reaches, <paramref name="dimension"/>.
    /// </summary>
    public static double RubberBand(double overshoot, double dimension, double stiffness = .55)
    {
        if (!double.IsFinite(overshoot) || !double.IsFinite(dimension) || dimension <= 0 || overshoot == 0) return 0;
        var magnitude = Math.Abs(overshoot);
        return Math.CopySign((1 - 1 / (magnitude * stiffness / dimension + 1)) * dimension, overshoot);
    }

    /// <summary>
    /// The zoom to display while pinching: the fingers' zoom inside the limits, and a
    /// resisting stretch beyond them that the release then springs back from.
    /// </summary>
    public static double DisplayedPinchZoom(double fingerZoom)
    {
        if (!double.IsFinite(fingerZoom) || fingerZoom <= 0) return MinimumZoom;
        if (fingerZoom is >= MinimumZoom and <= MaximumZoom) return fingerZoom;
        var limit = fingerZoom < MinimumZoom ? MinimumZoom : MaximumZoom;
        return limit * Math.Exp(RubberBand(Math.Log(fingerZoom / limit), ZoomStretchLog, 1));
    }

    /// <summary>
    /// The resting zoom after the fingers lift: inside the limits, exactly Fit Width when close to it,
    /// and unchanged when the gesture barely scaled (a two-finger pan or tap).
    /// </summary>
    public static (double Zoom, bool FitWidth) ResolveReleasedZoom(double displayedZoom, double startZoom, double? fitWidthZoom)
    {
        var zoom = Math.Clamp(double.IsFinite(displayedZoom) ? displayedZoom : startZoom, MinimumZoom, MaximumZoom);
        if (fitWidthZoom is { } fit && double.IsFinite(fit) && fit > 0 && Math.Abs(zoom / fit - 1) <= FitWidthSnapRatio)
            return (Math.Clamp(fit, MinimumZoom, MaximumZoom), true);
        if (double.IsFinite(startZoom) && startZoom > 0 && Math.Abs(zoom / startZoom - 1) < UnchangedZoomRatio) return (startZoom, false);
        return (zoom, false);
    }

    /// <summary>Ease-out cubic progress for settle and spring-back animations.</summary>
    public static double EaseOut(double progress)
    {
        var t = Math.Clamp(double.IsFinite(progress) ? progress : 1, 0, 1);
        return 1 - Math.Pow(1 - t, 3);
    }

    /// <summary>
    /// Fraction of a fling-into-edge bounce displayed at <paramref name="progress"/>:
    /// zero at both ends, peaking at one about a third of the way through.
    /// </summary>
    public static double Bounce(double progress)
    {
        var t = Math.Clamp(double.IsFinite(progress) ? progress : 1, 0, 1);
        return Math.Sin(Math.PI * t) * Math.Exp(-2 * t) / .4441;
    }

    /// <summary>The window edge nearest to where a dragged toolbar was released.</summary>
    public static ToolbarEdge NearestEdge(Point point, Size area)
    {
        var distances = new[]
        {
            (ToolbarEdge.Top, point.Y), (ToolbarEdge.Bottom, area.Height - point.Y),
            (ToolbarEdge.Left, point.X), (ToolbarEdge.Right, area.Width - point.X)
        };
        return distances.MinBy(distance => distance.Item2).Item1;
    }

    /// <summary>Reads the stored edge; older settings kept only a left/right choice.</summary>
    public static ToolbarEdge ParseEdge(string? value, bool legacyRight) => value?.Trim().ToLowerInvariant() switch
    {
        "top" => ToolbarEdge.Top,
        "bottom" => ToolbarEdge.Bottom,
        "left" => ToolbarEdge.Left,
        "right" => ToolbarEdge.Right,
        _ => legacyRight ? ToolbarEdge.Right : ToolbarEdge.Top
    };

    public static string FormatEdge(ToolbarEdge edge) => edge.ToString().ToLowerInvariant();

    /// <summary>The next edge when the toolbar handle is activated without dragging.</summary>
    public static ToolbarEdge NextEdge(ToolbarEdge edge) => edge switch
    {
        ToolbarEdge.Top => ToolbarEdge.Right,
        ToolbarEdge.Right => ToolbarEdge.Bottom,
        ToolbarEdge.Bottom => ToolbarEdge.Left,
        _ => ToolbarEdge.Top
    };
}
