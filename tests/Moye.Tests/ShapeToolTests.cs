using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Moye.Controls;
using Moye.Models;

namespace Moye.Tests;

public sealed class ShapeToolTests
{
    [Fact]
    public void DraggedOutlinesFollowTheShapeAndShiftConstrainsThem()
    {
        var rectangle = ShapeGeometry.Outline(ShapeKind.Rectangle, new(10, 20), new(110, 80));
        Assert.Equal([new Point(10, 20), new(110, 20), new(110, 80), new(10, 80), new(10, 20)], rectangle);

        var square = ShapeGeometry.Outline(ShapeKind.Rectangle, new(10, 20), new(110, 80), constrain: true);
        Assert.Equal(new Point(110, 120), square[2]);
        // Dragging up and left keeps the square on the dragged side of its start.
        Assert.Equal(new Point(-90, -80), ShapeGeometry.Outline(ShapeKind.Rectangle, new(10, 20), new(-90, -40), constrain: true)[0]);

        var ellipse = ShapeGeometry.Outline(ShapeKind.Ellipse, new(0, 0), new(200, 100));
        Assert.Equal(ellipse[0], ellipse[^1]);
        Assert.All(ellipse, point => Assert.Equal(1, Math.Pow((point.X - 100) / 100, 2) + Math.Pow((point.Y - 50) / 50, 2), 6));
        Assert.Equal(new Point(200, 50), ellipse[0]);

        var triangle = ShapeGeometry.Outline(ShapeKind.Triangle, new(0, 0), new(100, 60));
        Assert.Equal([new Point(50, 0), new(100, 60), new(0, 60), new(50, 0)], triangle);
    }

    [Fact]
    public void LinesSnapToNearbyCompassAnglesWithoutChangingLengthAndArrowsGetTheirHead()
    {
        var line = ShapeGeometry.Outline(ShapeKind.Line, new(0, 0), new(100, 5));
        Assert.Equal(new Point(0, 0), line[0]);
        Assert.Equal(0, line[1].Y, 9);
        Assert.Equal(Math.Sqrt(100 * 100 + 5 * 5), line[1].X, 9);

        var free = ShapeGeometry.Outline(ShapeKind.Line, new(0, 0), new(100, 20));
        Assert.Equal(new Point(100, 20), free[1]);
        var constrained = ShapeGeometry.Outline(ShapeKind.Line, new(0, 0), new(100, 20), constrain: true);
        Assert.Equal(0, constrained[1].Y, 9);

        var arrow = ShapeGeometry.Outline(ShapeKind.Arrow, new(0, 0), new(100, 0));
        Assert.Equal(5, arrow.Count);
        Assert.Equal(new Point(100, 0), arrow[1]);
        Assert.Equal(new Point(100, 0), arrow[3]);
        // The two barbs mirror each other behind the tip.
        Assert.Equal(arrow[2].X, arrow[4].X, 9);
        Assert.Equal(-arrow[2].Y, arrow[4].Y, 9);
        Assert.True(arrow[2].X < 100);
    }

    [Fact]
    public void ShapeStrokesKeepThePenStyleWithEvenPressureAndLeaveTheSourceUntouched()
    {
        var attributes = new DrawingAttributes { Color = Colors.Crimson, Width = 4, Height = 4, FitToCurve = true };
        var source = new Stroke(new StylusPointCollection([new StylusPoint(0, 0, .9f), new StylusPoint(40, 40, .2f)]), attributes);
        var stroke = ShapeGeometry.CreateStroke(source, ShapeGeometry.Outline(ShapeKind.Rectangle, new(0, 0), new(40, 30)));

        Assert.Equal(5, stroke.StylusPoints.Count);
        Assert.All(stroke.StylusPoints, point => Assert.Equal(.5f, point.PressureFactor));
        Assert.Equal(Colors.Crimson, stroke.DrawingAttributes.Color);
        Assert.False(stroke.DrawingAttributes.FitToCurve);
        Assert.True(stroke.DrawingAttributes.IgnorePressure);
        Assert.Equal(2, source.StylusPoints.Count);
        Assert.True(source.DrawingAttributes.FitToCurve);
        Assert.Throws<ArgumentException>(() => ShapeGeometry.CreateStroke(source, [new Point(double.NaN, 0)]));
    }

    [Theory]
    [InlineData(ShapeKind.Rectangle)]
    [InlineData(ShapeKind.Ellipse)]
    [InlineData(ShapeKind.Triangle)]
    public void WobblyHandDrawnShapesAreRecognized(ShapeKind kind)
    {
        var recognized = ShapeGeometry.Recognize(HandDrawn(kind));
        Assert.NotNull(recognized);
        Assert.Equal(kind, recognized.Value.Kind);
        Assert.Equal(recognized.Value.Outline[0], recognized.Value.Outline[^1]);
    }

    [Fact]
    public void ElongatedEllipsesAreNotMistakenForDiamonds()
    {
        var points = Enumerable.Range(0, 120).Select(i => i * Math.PI * 2 / 119)
            .Select(angle => new Point(200 + 160 * Math.Cos(angle), 100 + 40 * Math.Sin(angle))).ToArray();
        Assert.Equal(ShapeKind.Ellipse, ShapeGeometry.Recognize(points)?.Kind);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("handwriting")]
    [InlineData("tiny")]
    [InlineData("spiral")]
    public void OpenStrokesHandwritingAndTinyLoopsAreNotShapes(string kind)
    {
        Point[] points = kind switch
        {
            "open" => Enumerable.Range(0, 60).Select(i => new Point(i * 4, 50 * Math.Sin(i / 10.0))).ToArray(),
            "handwriting" => Enumerable.Range(0, 80).Select(i => new Point(i * 3 + 12 * Math.Sin(i * .9), 20 * Math.Cos(i * .9))).ToArray(),
            "tiny" => Enumerable.Range(0, 40).Select(i => new Point(5 * Math.Cos(i * Math.PI / 19.5), 5 * Math.Sin(i * Math.PI / 19.5))).ToArray(),
            _ => Enumerable.Range(0, 160).Select(i => i * Math.PI / 20).Select(a => new Point(a * 6 * Math.Cos(a), a * 6 * Math.Sin(a))).ToArray()
        };
        Assert.Null(ShapeGeometry.Recognize(points));
    }

    [Fact]
    public void HeldClosedShapeBecomesItsCleanOutlineAndKeepsTheSourceStyle()
    {
        var session = new HoldToStraightenSession();
        var points = HandDrawn(ShapeKind.Rectangle);
        var samples = new StylusPointCollection(points.Select(point => new StylusPoint(point.X, point.Y, .6f)));
        session.Begin(new StylusPointCollection([samples[0]]), new DrawingAttributes { Color = Colors.Teal }, 0);
        for (var i = 1; i < samples.Count; i++) session.Add(new StylusPointCollection([samples[i]]), i * 5);
        var last = (samples.Count - 1) * 5;

        Assert.True(session.TryStraighten(last + HoldToStraightenSession.HoldDurationMilliseconds));
        Assert.Equal(ShapeKind.Rectangle, session.RecognizedShape);
        var preview = session.CreateStraightStroke()!;
        Assert.Equal(5, preview.StylusPoints.Count);
        Assert.Equal(Colors.Teal, preview.DrawingAttributes.Color);

        var native = new Stroke(samples.Clone(), new DrawingAttributes { Color = Colors.Teal });
        var committed = session.CreateRecognizedStroke(native);
        Assert.Equal(preview.StylusPoints.Select(p => (p.X, p.Y)), committed.StylusPoints.Select(p => (p.X, p.Y)));
        Assert.Equal(samples.Count, native.StylusPoints.Count);
        session.Abort();
        Assert.Null(session.RecognizedShape);
    }

    [Fact]
    public Task TheShapeToolReplacesTheDraggedStrokeWithOneUndoableOutline() => StaTests.Run(() =>
    {
        var page = new NotePage();
        var editor = new PageEditor(page, _ => throw new InvalidOperationException());
        editor.SetTool(InkTool.Shape, Colors.Navy, 3);
        editor.ShapeKind = ShapeKind.Ellipse;
        var canvas = editor.InkCanvas;
        Assert.Equal(ShapeKind.Ellipse, canvas.ShapeMode);
        Assert.Equal(InkCanvasEditingMode.Ink, canvas.EditingMode);
        Assert.True(canvas.DefaultDrawingAttributes.IgnorePressure);

        var drag = new StylusPointCollection([new StylusPoint(20, 20, .3f), new StylusPoint(90, 60, .8f), new StylusPoint(220, 120, .9f)]);
        Invoke(canvas, "BeginShape", new StylusPointCollection([drag[0]]), null);
        Invoke(canvas, "TrackShape", new StylusPointCollection([drag[1], drag[2]]));
        Assert.NotNull(canvas.StraightLinePreview);

        var changes = 0;
        editor.ContentChanged += (_, _) => changes++;
        var native = new Stroke(drag.Clone(), canvas.DefaultDrawingAttributes.Clone());
        canvas.Strokes.Add(native);
        Invoke(canvas, "OnStrokeCollected", new InkCanvasStrokeCollectedEventArgs(native));

        Assert.Equal(1, changes);
        Assert.Null(canvas.StraightLinePreview);
        var saved = Assert.Single(new StrokeCollection(new MemoryStream(page.InkData)));
        Assert.Equal(Colors.Navy, saved.DrawingAttributes.Color);
        var bounds = saved.StylusPoints.Aggregate(Rect.Empty, (rect, point) => { rect.Union(new Point(point.X, point.Y)); return rect; });
        Assert.Equal(new Rect(20, 20, 200, 100), bounds, new RectComparer());

        editor.SetTool(InkTool.Pen, Colors.Navy, 3);
        Assert.Null(canvas.ShapeMode);
    });

    [Fact]
    public void ScribbleAndLoopRecognitionUseScreenSizedThresholds()
    {
        var scribble = Zigzag(new Point(0, 0), 80, 8, 6);
        Assert.True(InkGestures.IsScribble(scribble));
        Assert.False(InkGestures.IsScribble(Zigzag(new Point(0, 0), 80, 8, 2)));
        Assert.False(InkGestures.IsScribble([.. Enumerable.Range(0, 40).Select(i => new Point(i * 5, 0))]));
        // Ordinary cursive moves forward as it wiggles, so it is not a scribble.
        Assert.False(InkGestures.IsScribble([.. Enumerable.Range(0, 80).Select(i => new Point(i * 4 + 10 * Math.Sin(i * .8), 18 * Math.Cos(i * .8)))]));
        // Small at 100% zoom is too small; the same scribble on screen at 400% counts.
        var small = Zigzag(new Point(0, 0), 10, 2, 6);
        Assert.False(InkGestures.IsScribble(small));
        Assert.True(InkGestures.IsScribble(small, 4));

        var circle = Enumerable.Range(0, 60).Select(i => i * Math.PI * 2 / 59).Select(a => new Point(100 + 60 * Math.Cos(a), 100 + 60 * Math.Sin(a))).ToArray();
        var loop = InkGestures.Loop(circle);
        Assert.NotNull(loop);
        Assert.True(InkGestures.Contains(loop, new Point(100, 100)));
        Assert.False(InkGestures.Contains(loop, new Point(170, 100)));
        Assert.Null(InkGestures.Loop(circle.Take(40).ToArray()));
        Assert.Null(InkGestures.Loop(circle.Select(p => new Point(p.X / 10, p.Y / 10)).ToArray()));
    }

    [Fact]
    public Task ScribblingOverInkErasesItOnlyWhenEnabledAndOnlyOverInk() => StaTests.Run(() =>
    {
        var page = new NotePage();
        var editor = new PageEditor(page, _ => throw new InvalidOperationException());
        editor.SetTool(InkTool.Pen, Colors.Black, 2);
        var canvas = editor.InkCanvas;
        var word = Collect(editor, Line(new Point(100, 100), new Point(180, 100)));
        var other = Collect(editor, Line(new Point(100, 300), new Point(180, 300)));

        // Off by default: the scribble stays as ink.
        var first = Collect(editor, Zigzag(new Point(95, 92), 90, 16, 6));
        Assert.Equal(3, canvas.Strokes.Count);
        canvas.Strokes.Remove(first);

        editor.ScribbleToErase = true;
        var changes = 0;
        editor.ContentChanged += (_, _) => changes++;
        Collect(editor, Zigzag(new Point(95, 92), 90, 16, 6));
        Assert.Same(other, Assert.Single(canvas.Strokes));
        Assert.Equal(1, changes);
        Assert.Single(new StrokeCollection(new MemoryStream(page.InkData)));

        // Over empty paper a scribble is shading, not an eraser.
        Collect(editor, Zigzag(new Point(400, 500), 90, 16, 6));
        Assert.Equal(2, canvas.Strokes.Count);
        Assert.DoesNotContain(word, canvas.Strokes);
    });

    [Fact]
    public Task CirclingContentThenTappingInsideSelectsItWithTheLasso() => StaTests.Run(() =>
    {
        var page = new NotePage();
        var editor = new PageEditor(page, _ => throw new InvalidOperationException());
        editor.SetTool(InkTool.Pen, Colors.Black, 2);
        editor.CircleToSelect = true;
        var canvas = editor.InkCanvas;
        var inside = Collect(editor, Line(new Point(120, 120), new Point(160, 130)));
        var outside = Collect(editor, Line(new Point(400, 400), new Point(440, 410)));
        var requested = 0;
        editor.LassoRequested += (_, _) => { requested++; editor.SetTool(InkTool.Lasso, Colors.Black, 2); };

        var circle = Enumerable.Range(0, 60).Select(i => i * Math.PI * 2 / 59).Select(a => new Point(140 + 70 * Math.Cos(a), 125 + 70 * Math.Sin(a))).ToArray();
        Collect(editor, circle);
        Assert.Equal(3, canvas.Strokes.Count);
        Collect(editor, [new Point(141, 126), new Point(142, 126)]);
        PumpDispatcher();

        Assert.Equal(1, requested);
        Assert.Equal(InkCanvasEditingMode.Select, canvas.EditingMode);
        Assert.Equal([inside, outside], canvas.Strokes.ToArray());
        Assert.Same(inside, Assert.Single(canvas.GetSelectedStrokes()));
        Assert.Equal(2, new StrokeCollection(new MemoryStream(page.InkData)).Count);
    });

    [Fact]
    public Task ALoopWithoutATapStaysInkAndATapOutsideIsADot() => StaTests.Run(() =>
    {
        var page = new NotePage();
        var editor = new PageEditor(page, _ => throw new InvalidOperationException());
        editor.SetTool(InkTool.Pen, Colors.Black, 2);
        editor.CircleToSelect = true;
        var canvas = editor.InkCanvas;
        Collect(editor, Line(new Point(120, 120), new Point(160, 130)));
        var circle = Enumerable.Range(0, 60).Select(i => i * Math.PI * 2 / 59).Select(a => new Point(140 + 70 * Math.Cos(a), 125 + 70 * Math.Sin(a))).ToArray();
        Collect(editor, circle);
        Collect(editor, [new Point(600, 600), new Point(601, 600)]);
        PumpDispatcher();
        Assert.Equal(3, canvas.Strokes.Count);
        Assert.Equal(InkCanvasEditingMode.Ink, canvas.EditingMode);
    });

    private static Point[] HandDrawn(ShapeKind kind)
    {
        Point[] corners = kind switch
        {
            ShapeKind.Rectangle => [new(20, 20), new(220, 24), new(216, 140), new(22, 136)],
            ShapeKind.Triangle => [new(120, 10), new(220, 170), new(20, 166)],
            _ => []
        };
        if (kind == ShapeKind.Ellipse)
            return [.. Enumerable.Range(0, 100).Select(i => i * Math.PI * 2 / 99)
                .Select(a => new Point(150 + 100 * Math.Cos(a) + 2 * Math.Sin(a * 7), 100 + 70 * Math.Sin(a) + 2 * Math.Cos(a * 5)))];
        var points = new List<Point>();
        for (var side = 0; side < corners.Length; side++)
        {
            var from = corners[side]; var to = corners[(side + 1) % corners.Length];
            for (var step = 0; step < 25; step++)
            {
                var t = step / 25.0;
                var wobble = 1.5 * Math.Sin(step * 1.3 + side);
                var direction = to - from; direction.Normalize();
                points.Add(from + (to - from) * t + new Vector(-direction.Y, direction.X) * wobble);
            }
        }
        points.Add(corners[0] + new Vector(3, 1));
        return [.. points];
    }

    private static Point[] Zigzag(Point start, double width, double height, int passes)
    {
        var points = new List<Point>();
        for (var pass = 0; pass < passes; pass++)
            for (var step = 0; step <= 10; step++)
            {
                var t = step / 10.0;
                var x = pass % 2 == 0 ? t * width : (1 - t) * width;
                points.Add(new Point(start.X + x, start.Y + height * (pass + t) / passes));
            }
        return [.. points];
    }

    private static Point[] Line(Point from, Point to) => [.. Enumerable.Range(0, 12).Select(i => from + (to - from) * (i / 11.0))];

    private static Stroke Collect(PageEditor editor, IReadOnlyList<Point> points)
    {
        var canvas = editor.InkCanvas;
        var stroke = new Stroke(new StylusPointCollection(points.Select(point => new StylusPoint(point.X, point.Y, .5f))), canvas.DefaultDrawingAttributes.Clone());
        canvas.Strokes.Add(stroke);
        typeof(PenInkCanvas).GetMethod("OnStrokeCollected", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(canvas, [new InkCanvasStrokeCollectedEventArgs(stroke)]);
        return stroke;
    }

    private static void Invoke(PenInkCanvas canvas, string name, params object?[] args) =>
        typeof(PenInkCanvas).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(canvas, args);

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private sealed class RectComparer : IEqualityComparer<Rect>
    {
        // ISF stores HIMETRIC units, so a saved point may move by up to about 0.04 DIP.
        public bool Equals(Rect a, Rect b) => Math.Abs(a.X - b.X) < .05 && Math.Abs(a.Y - b.Y) < .05 && Math.Abs(a.Width - b.Width) < .05 && Math.Abs(a.Height - b.Height) < .05;
        public int GetHashCode(Rect rect) => 0;
    }
}
