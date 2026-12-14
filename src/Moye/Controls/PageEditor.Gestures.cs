using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Threading;
using Moye.Models;

namespace Moye.Controls;

public sealed partial class PageEditor
{
    private sealed record PendingLoop(Stroke Stroke, IReadOnlyList<Point> Polygon, long At);
    private sealed record GestureSelection(StrokeCollection Strokes, NoteItemFrame[] Frames);
    private PendingLoop? _pendingLoop;
    private bool _circleToSelect;

    /// <summary>A back-and-forth Pen scribble over ink erases that ink in one undoable edit.</summary>
    public bool ScribbleToErase { get; set; }

    /// <summary>A closed Pen loop followed by a tap inside it selects what the loop encloses.</summary>
    public bool CircleToSelect
    {
        get => _circleToSelect;
        set { _circleToSelect = value; if (!value) _pendingLoop = null; }
    }

    /// <summary>Raised before a gesture selects content, so the shell can switch to the lasso.</summary>
    public event EventHandler? LassoRequested;

    private double DisplayZoom
    {
        get
        {
            var matrix = LayoutTransform.Value;
            var scale = Math.Sqrt(matrix.M11 * matrix.M11 + matrix.M12 * matrix.M12);
            return double.IsFinite(scale) && scale > 0 ? scale : 1;
        }
    }

    private void StrokeCollectedByPen(Stroke stroke)
    {
        // Gesture edits happen before the single flush, so one undo restores everything.
        var selection = HandleInkGesture(stroke);
        MarkInkDirty(); FlushChanges();
        // Switch tools only after the native stylus-up has finished with the stroke.
        if (selection is not null) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => SelectGestureContent(selection));
    }

    private GestureSelection? HandleInkGesture(Stroke stroke)
    {
        if (_tool != InkTool.Pen || stroke.DrawingAttributes.IsHighlighter) { _pendingLoop = null; return null; }
        var zoom = DisplayZoom;
        if (_pendingLoop is { } loop)
        {
            _pendingLoop = null;
            if (Environment.TickCount64 - loop.At <= InkGestures.LoopTapWindowMilliseconds && _ink.Strokes.Contains(loop.Stroke)
                && InkGestures.IsTap(stroke, zoom) && InkGestures.Contains(loop.Polygon, Center(stroke.GetBounds())))
            {
                var selection = Enclosed(loop.Polygon, loop.Stroke, stroke);
                _ink.Strokes.Remove(stroke);
                _ink.Strokes.Remove(loop.Stroke);
                return selection;
            }
        }
        if (!ScribbleToErase && !CircleToSelect) return null;
        var points = InkGestures.Points(stroke);
        if (ScribbleToErase && InkGestures.IsScribble(points, zoom))
        {
            var covered = InkGestures.ScribbledStrokes(_ink.Strokes, stroke);
            // A scribble over empty paper stays ink: it may be shading.
            if (covered.Count > 0) { _ink.Strokes.Remove(covered); _ink.Strokes.Remove(stroke); return null; }
        }
        if (CircleToSelect && InkGestures.Loop(points, zoom) is { } polygon)
        {
            var enclosed = Enclosed(polygon, stroke);
            if (enclosed.Strokes.Count > 0 || enclosed.Frames.Length > 0) _pendingLoop = new(stroke, polygon, Environment.TickCount64);
        }
        return null;
    }

    private GestureSelection Enclosed(IReadOnlyList<Point> polygon, params Stroke[] excluded)
    {
        var strokes = _ink.Strokes.HitTest(polygon, 80);
        foreach (var stroke in excluded) strokes.Remove(stroke);
        var frames = _frames.Where(frame => !IsLocked(frame) &&
            InkGestures.Contains(polygon, Center(new Rect(Canvas.GetLeft(frame), Canvas.GetTop(frame), frame.Width, frame.Height)))).ToArray();
        return new(strokes, frames);
    }

    private void SelectGestureContent(GestureSelection selection)
    {
        var strokes = new StrokeCollection(selection.Strokes.Where(_ink.Strokes.Contains));
        var frames = selection.Frames.Where(_frames.Contains).ToArray();
        if (strokes.Count == 0 && frames.Length == 0) return;
        LassoRequested?.Invoke(this, EventArgs.Empty);
        if (_tool != InkTool.Lasso) { CommitPendingEdits(); _tool = InkTool.Lasso; ApplyTool(); }
        _ink.Select(strokes, frames.Select(frame => (UIElement)_selectionProxies[frame]).ToArray());
    }

    private static bool IsLocked(NoteItemFrame frame) => frame.Item is NoteImage { Locked: true };

    private static Point Center(Rect bounds) => new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
}
