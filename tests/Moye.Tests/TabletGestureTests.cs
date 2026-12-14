using System.Text.Json;
using System.Windows;
using Moye.Controls;
using Moye.Models;

namespace Moye.Tests;

public sealed class TabletGestureTests
{
    [Fact]
    public void RubberBandFollowsTheFingerAtFirstThenResistsWithoutReachingTheLimit()
    {
        Assert.Equal(0, ViewportGestureMath.RubberBand(0, 800));
        Assert.Equal(0, ViewportGestureMath.RubberBand(double.NaN, 800));
        Assert.Equal(0, ViewportGestureMath.RubberBand(40, 0));
        var small = ViewportGestureMath.RubberBand(2, 800);
        Assert.InRange(small, 1.09, 1.1); // A small pull moves at the stiffness ratio (0.55).
        Assert.InRange(ViewportGestureMath.RubberBand(2, 800, 1), 1.99, 2); // Unit stiffness: one-to-one at first.
        var previous = 0d;
        foreach (var travel in new[] { 50d, 200, 800, 4000, 100000 })
        {
            var stretch = ViewportGestureMath.RubberBand(travel, 800);
            Assert.True(stretch > previous && stretch < travel && stretch < 800);
            previous = stretch;
        }
        Assert.Equal(-ViewportGestureMath.RubberBand(300, 800), ViewportGestureMath.RubberBand(-300, 800), 9);
    }

    [Fact]
    public void PinchZoomIsFreeInsideTheLimitsAndStretchesBoundedlyBeyondThem()
    {
        Assert.Equal(1.3, ViewportGestureMath.DisplayedPinchZoom(1.3), 9);
        Assert.Equal(ViewportGestureMath.MaximumZoom, ViewportGestureMath.DisplayedPinchZoom(ViewportGestureMath.MaximumZoom), 9);
        var over = ViewportGestureMath.DisplayedPinchZoom(8);
        var farOver = ViewportGestureMath.DisplayedPinchZoom(80);
        Assert.InRange(over, 4.0001, 8);
        Assert.True(farOver > over && farOver < 4 * Math.Exp(.35));
        var under = ViewportGestureMath.DisplayedPinchZoom(.1);
        Assert.InRange(under, .25 / Math.Exp(.35), .2499);
        // Continuous at the limit: a tiny overshoot displays a tiny overshoot.
        Assert.Equal(4.004, ViewportGestureMath.DisplayedPinchZoom(4.004), 4);
    }

    [Theory]
    [InlineData(6.0, 1.0, null, 4.0, false)]        // Released past the maximum: spring back.
    [InlineData(.1, 1.0, null, .25, false)]         // Released past the minimum.
    [InlineData(1.04, .7, 1.0, 1.0, true)]          // Close to Fit Width: rest exactly there.
    [InlineData(.95, .7, 1.0, 1.0, true)]
    [InlineData(1.2, .7, 1.0, 1.2, false)]          // Clearly beyond Fit Width: keep the pinch.
    [InlineData(2.005, 2.0, 1.0, 2.0, false)]       // A two-finger pan or tap is not a zoom.
    public void ReleasedZoomClampsSnapsToFitWidthAndIgnoresJitter(double displayed, double start, double? fit, double expected, bool fitWidth)
    {
        var (zoom, snapped) = ViewportGestureMath.ResolveReleasedZoom(displayed, start, fit);
        Assert.Equal(expected, zoom, 9);
        Assert.Equal(fitWidth, snapped);
    }

    [Fact]
    public void SettleAndBounceCurvesStartAndEndAtRest()
    {
        Assert.Equal(0, ViewportGestureMath.EaseOut(0));
        Assert.Equal(1, ViewportGestureMath.EaseOut(1));
        Assert.Equal(1, ViewportGestureMath.EaseOut(5));
        Assert.True(ViewportGestureMath.EaseOut(.5) > .5); // Fast start, gentle landing.
        Assert.Equal(0, ViewportGestureMath.Bounce(0), 9);
        Assert.Equal(0, ViewportGestureMath.Bounce(1), 9);
        var peak = Enumerable.Range(0, 1001).Select(i => ViewportGestureMath.Bounce(i / 1000d)).Max();
        Assert.Equal(1, peak, 2);
    }

    [Theory]
    [InlineData(500, 10, ToolbarEdge.Top)]
    [InlineData(500, 690, ToolbarEdge.Bottom)]
    [InlineData(15, 350, ToolbarEdge.Left)]
    [InlineData(985, 350, ToolbarEdge.Right)]
    public void DraggedToolbarDocksOnTheNearestEdge(double x, double y, ToolbarEdge expected) =>
        Assert.Equal(expected, ViewportGestureMath.NearestEdge(new Point(x, y), new Size(1000, 700)));

    [Fact]
    public void ToolbarEdgeReadsLegacyRightDockingAndCyclesThroughAllEdges()
    {
        Assert.Equal(ToolbarEdge.Top, ViewportGestureMath.ParseEdge("", false));
        Assert.Equal(ToolbarEdge.Right, ViewportGestureMath.ParseEdge(null, true));
        Assert.Equal(ToolbarEdge.Bottom, ViewportGestureMath.ParseEdge(" Bottom ", true));
        Assert.Equal(ToolbarEdge.Top, ViewportGestureMath.ParseEdge("sideways", false));
        var seen = new HashSet<ToolbarEdge>();
        var edge = ToolbarEdge.Top;
        for (var i = 0; i < 4; i++) { seen.Add(edge); edge = ViewportGestureMath.NextEdge(edge); }
        Assert.Equal(4, seen.Count);
        Assert.Equal(ToolbarEdge.Top, edge);
        foreach (var value in Enum.GetValues<ToolbarEdge>())
            Assert.Equal(value, ViewportGestureMath.ParseEdge(ViewportGestureMath.FormatEdge(value), false));
    }

    [Fact]
    public void QuickStillTwoAndThreeFingerTapsAreRecognizedOnLastLift()
    {
        var taps = new TouchTapRecognizer();
        taps.Down(1, new Point(100, 100), 0);
        taps.Down(2, new Point(180, 110), 30);
        taps.Move(1, new Point(104, 103));
        Assert.Equal(TouchTapKind.None, taps.Up(1, new Point(104, 103), 120));
        Assert.Equal(TouchTapKind.TwoFinger, taps.Up(2, new Point(181, 112), 150));

        taps.Down(4, new Point(100, 100), 1000);
        taps.Down(5, new Point(150, 100), 1010);
        taps.Down(6, new Point(200, 100), 1020);
        Assert.Equal(TouchTapKind.None, taps.Up(4, new Point(100, 100), 1100));
        Assert.Equal(TouchTapKind.None, taps.Up(5, new Point(150, 100), 1110));
        Assert.Equal(TouchTapKind.ThreeFinger, taps.Up(6, new Point(200, 100), 1120));
    }

    [Fact]
    public void PinchesHoldsSingleTouchesAndCancelledTapsAreNotTaps()
    {
        var taps = new TouchTapRecognizer();
        // A pinch moves the fingers apart.
        taps.Down(1, new Point(100, 100), 0); taps.Down(2, new Point(200, 100), 10);
        taps.Move(2, new Point(260, 100));
        taps.Up(1, new Point(100, 100), 100);
        Assert.Equal(TouchTapKind.None, taps.Up(2, new Point(260, 100), 110));
        // A long two-finger hold is not a tap.
        taps.Down(1, new Point(100, 100), 1000); taps.Down(2, new Point(200, 100), 1010);
        taps.Up(1, new Point(100, 100), 1500);
        Assert.Equal(TouchTapKind.None, taps.Up(2, new Point(200, 100), 1510));
        // One finger is never an undo.
        taps.Down(3, new Point(100, 100), 2000);
        Assert.Equal(TouchTapKind.None, taps.Up(3, new Point(100, 100), 2050));
        // A pen or palm cancellation spoils the attempt.
        taps.Down(1, new Point(100, 100), 3000); taps.Down(2, new Point(200, 100), 3010);
        taps.Cancel();
        Assert.Equal(TouchTapKind.None, taps.Up(1, new Point(100, 100), 3050));
        Assert.Equal(TouchTapKind.None, taps.Up(2, new Point(200, 100), 3060));
        Assert.Equal(0, taps.Count);
        // Four fingers are not a redo.
        foreach (var id in new[] { 1, 2, 3, 4 }) taps.Down(id, new Point(100 + id * 40, 100), 4000 + id);
        foreach (var id in new[] { 1, 2, 3 }) taps.Up(id, new Point(100 + id * 40, 100), 4100);
        Assert.Equal(TouchTapKind.None, taps.Up(4, new Point(260, 100), 4120));
    }

    [Fact]
    public void QuickNearbyOneFingerTapsMakeADoubleTapOnTheSecondLift()
    {
        var taps = new TouchTapRecognizer();
        taps.Down(1, new Point(300, 400), 0);
        Assert.Equal(TouchTapKind.None, taps.Up(1, new Point(302, 401), 90));
        // Every fresh gesture cancels the previous one first; the completed tap survives that.
        taps.Cancel();
        taps.Down(1, new Point(318, 420), 250);
        Assert.Equal(TouchTapKind.DoubleTap, taps.Up(1, new Point(318, 421), 330));
        // A third tap starts a new pair instead of repeating the double-tap.
        taps.Down(1, new Point(318, 420), 450);
        Assert.Equal(TouchTapKind.None, taps.Up(1, new Point(318, 420), 520));
        taps.Down(1, new Point(320, 418), 640);
        Assert.Equal(TouchTapKind.DoubleTap, taps.Up(1, new Point(320, 418), 700));
    }

    [Fact]
    public void SlowDistantBouncingDraggedOrInterruptedTapsAreNotADoubleTap()
    {
        static TouchTapKind Tap(TouchTapRecognizer taps, Point at, double down, double up, Vector drift = default)
        {
            taps.Down(1, at, down);
            if (drift != default) taps.Move(1, at + drift);
            return taps.Up(1, at + drift, up);
        }
        var origin = new Point(300, 400);
        // The second tap lands too long after the first lifted.
        var taps = new TouchTapRecognizer(); Tap(taps, origin, 0, 80);
        Assert.Equal(TouchTapKind.None, Tap(taps, origin, 381, 450));
        // Too soon: one contact bouncing on the digitizer.
        taps = new(); Tap(taps, origin, 0, 80);
        Assert.Equal(TouchTapKind.None, Tap(taps, origin, 90, 150));
        // Too far apart.
        taps = new(); Tap(taps, origin, 0, 80);
        Assert.Equal(TouchTapKind.None, Tap(taps, origin + new Vector(60, 0), 200, 260));
        // A drag or a long press is not the first tap.
        taps = new(); Tap(taps, origin, 0, 80, new Vector(0, 30));
        Assert.Equal(TouchTapKind.None, Tap(taps, origin, 200, 260));
        taps = new(); Tap(taps, origin, 0, 500);
        Assert.Equal(TouchTapKind.None, Tap(taps, origin, 600, 660));
        // A two-finger undo tap between two single taps breaks the pair.
        taps = new(); Tap(taps, origin, 0, 80);
        taps.Down(2, origin, 150); taps.Down(3, origin + new Vector(80, 0), 160);
        taps.Up(2, origin, 200);
        Assert.Equal(TouchTapKind.TwoFinger, taps.Up(3, origin + new Vector(80, 0), 210));
        Assert.Equal(TouchTapKind.None, Tap(taps, origin, 260, 320));
        // A pen or palm cancelling the second tap.
        taps = new(); Tap(taps, origin, 0, 80);
        taps.Down(1, origin, 200); taps.Cancel();
        Assert.Equal(TouchTapKind.None, taps.Up(1, origin, 260));
    }

    [Fact]
    public void TabletPreferencesDefaultOnAndOlderFilesKeepTheirToolbarSide()
    {
        var legacy = JsonSerializer.Deserialize<WorkspacePreferences>("{\"version\":1,\"focusToolsOnRight\":true}", DocumentJson.Options)!;
        Assert.True(legacy.FollowTabletMode);
        Assert.True(legacy.TouchTapUndo);
        Assert.Equal(ToolbarEdge.Right, ViewportGestureMath.ParseEdge(legacy.FocusToolbarEdge, legacy.FocusToolsOnRight));

        var saved = new WorkspacePreferences { FollowTabletMode = false, TouchTapUndo = false, FocusToolbarEdge = "bottom" };
        var reopened = JsonSerializer.Deserialize<WorkspacePreferences>(JsonSerializer.Serialize(saved, DocumentJson.Options), DocumentJson.Options)!;
        Assert.False(reopened.FollowTabletMode);
        Assert.False(reopened.TouchTapUndo);
        Assert.Equal(ToolbarEdge.Bottom, ViewportGestureMath.ParseEdge(reopened.FocusToolbarEdge, reopened.FocusToolsOnRight));
    }
}
