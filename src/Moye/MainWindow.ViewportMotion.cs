using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Moye.Controls;
using Moye.ViewModels;

namespace Moye;

/// <summary>
/// Tablet-style viewport motion. A pinch scales a cached bitmap of the visible
/// pages on the render thread and commits one real zoom when the fingers lift;
/// the committed layout then eases from the finger position to its resting place.
/// Edges stretch while dragged and spring back. Stored page coordinates never change:
/// every transform here is display-only and is identity whenever a pen can write.
/// </summary>
public partial class MainWindow
{
    private const double SettleMilliseconds = 240;
    private const double SpringBackMilliseconds = 320;
    private const double BounceMilliseconds = 420;
    private const double PinchRebaseInterval = 160;
    private readonly MatrixTransform _viewportTransform = new();
    private Matrix _gestureMatrix = Matrix.Identity;
    private Vector _overscrollRaw, _overscrollShift, _bounceShift, _overscrollFrom, _bounceAmplitude;
    private Matrix _settleFrom = Matrix.Identity;
    private double _settleStartedAt = double.NaN, _springBackStartedAt = double.NaN, _bounceStartedAt = double.NaN;
    private bool _pinchPreview, _committingGesture, _viewportAnimating;
    private double _pinchBaseZoom = 1, _pinchFingerZoom = 1, _lastPinchRebase;
    private Point _pinchCenter;
    private bool ViewportMotionActive => _pinchPreview || _viewportAnimating || _overscrollRaw != default;

    private void InitializeViewportMotion()
    {
        PageList.RenderTransform = _viewportTransform;
    }

    private void ApplyViewportMatrix()
    {
        var matrix = _gestureMatrix;
        var shift = _overscrollShift + _bounceShift;
        if (shift != default) matrix.Translate(shift.X, shift.Y);
        if (_viewportTransform.Matrix != matrix) _viewportTransform.Matrix = matrix;
    }

    private void BeginPinchPreview()
    {
        if (_pinchPreview) return;
        // Fold a running settle or spring-back into the new gesture so nothing jumps.
        StopViewportAnimations(keepDisplayed: true);
        _pinchPreview = true;
        _pinchBaseZoom = ViewModel.Zoom;
        _pinchFingerZoom = _pinchBaseZoom * _gestureMatrix.M11;
        _lastPinchRebase = TouchTime;
        // Scale one viewport-sized texture instead of re-rendering every stroke per frame.
        PageList.CacheMode = new BitmapCache { EnableClearType = false, SnapsToDevicePixels = false, RenderAtScale = 1 };
        ClearFitWidth();
    }

    private void ApplyPinchFrame(TouchNavigationFrame frame)
    {
        var displayedBefore = _pinchBaseZoom * _gestureMatrix.M11;
        _pinchFingerZoom *= frame.Scale;
        var displayedAfter = ViewportGestureMath.DisplayedPinchZoom(_pinchFingerZoom);
        var scale = displayedAfter / displayedBefore;
        var matrix = _gestureMatrix;
        matrix.Translate(frame.Center.X - frame.PreviousCenter.X, frame.Center.Y - frame.PreviousCenter.Y);
        if (double.IsFinite(scale) && Math.Abs(scale - 1) > 1e-9) matrix.ScaleAt(scale, scale, frame.Center.X, frame.Center.Y);
        _gestureMatrix = matrix;
        _pinchCenter = frame.Center;
        ApplyViewportMatrix();
        ShowViewportHud($"{displayedAfter:P0}");
        // A strong pinch outgrows the cached texture: commit an intermediate zoom so newly
        // revealed pages appear and magnified ink sharpens while the fingers keep moving.
        var now = TouchTime;
        if (now - _lastPinchRebase > PinchRebaseInterval && displayedAfter is >= ViewportGestureMath.MinimumZoom and <= ViewportGestureMath.MaximumZoom &&
            (_gestureMatrix.M11 < .72 || _gestureMatrix.M11 > 1.7))
        {
            _lastPinchRebase = now;
            CommitPinchPreview(settle: false, rebase: true);
        }
    }

    /// <summary>
    /// Replace the pinch preview by a real zoom whose paper point under the fingers stays
    /// under them. With <paramref name="settle"/>, the layout eases from the preview.
    /// </summary>
    private void CommitPinchPreview(bool settle, bool rebase = false)
    {
        if (!_pinchPreview) return;
        var preview = _gestureMatrix;
        var displayed = _pinchBaseZoom * preview.M11;
        var center = _pinchCenter;
        var (target, fitWidth) = rebase ? (displayed, false)
            : ViewportGestureMath.ResolveReleasedZoom(displayed, _pinchBaseZoom, CurrentFitWidthZoom());
        if (!rebase) { _pinchPreview = false; PageList.CacheMode = null; }
        _gestureMatrix = Matrix.Identity;
        ApplyViewportMatrix();
        if (!preview.HasInverse) return;
        var inverse = preview; inverse.Invert();
        var layoutPoint = inverse.Transform(center);
        var anchor = CapturePageZoomAnchor(layoutPoint);
        var before = anchor is null ? null : PageHostOrigin(anchor.Page);
        _committingGesture = true;
        try { ChangeZoom(target, layoutPoint, center); }
        finally { _committingGesture = false; }
        if (fitWidth && Math.Abs(ViewModel.Zoom - target) < 1e-6) MarkFitWidthActive();
        if (rebase) { _pinchBaseZoom = ViewModel.Zoom; }
        var after = anchor is null ? null : PageHostOrigin(anchor.Page);
        if (before is not { } origin || after is not { } committed || ViewModel.Zoom <= 0) return;
        // Map the committed layout onto what the fingers last saw, then ease that away.
        var shown = preview.Transform(origin);
        var ratio = displayed / ViewModel.Zoom;
        var compensation = new Matrix(ratio, 0, 0, ratio, shown.X - committed.X * ratio, shown.Y - committed.Y * ratio);
        if (rebase) { _gestureMatrix = compensation; ApplyViewportMatrix(); }
        else if (settle) StartSettle(compensation);
    }

    /// <summary>Zoom from a button, menu or wheel, easing from the old scale around <paramref name="anchor"/>.</summary>
    private void ZoomSmoothly(double zoom, Point anchor)
    {
        if (_workspace.LockZoom || AnyPenDown || !double.IsFinite(zoom)) { ChangeZoom(zoom, anchor); return; }
        var residual = _gestureMatrix.HasInverse ? _gestureMatrix : Matrix.Identity;
        if (Math.Abs(Math.Clamp(zoom, ViewportGestureMath.MinimumZoom, ViewportGestureMath.MaximumZoom) - ViewModel.Zoom) < 1e-9) return;
        StopViewportAnimations(keepDisplayed: false);
        var inverse = residual; inverse.Invert();
        var layoutPoint = inverse.Transform(anchor);
        var oldZoom = ViewModel.Zoom;
        var paper = CapturePageZoomAnchor(layoutPoint);
        var before = paper is null ? null : PageHostOrigin(paper.Page);
        ChangeZoom(zoom, layoutPoint, anchor);
        var after = paper is null ? null : PageHostOrigin(paper.Page);
        if (Math.Abs(ViewModel.Zoom - oldZoom) < 1e-9 || before is not { } origin || after is not { } committed) return;
        var shown = residual.Transform(origin);
        var ratio = oldZoom * residual.M11 / ViewModel.Zoom;
        StartSettle(new Matrix(ratio, 0, 0, ratio, shown.X - committed.X * ratio, shown.Y - committed.Y * ratio));
    }

    private Point? PageHostOrigin(PageViewModel page)
    {
        var host = _editors.Keys.FirstOrDefault(h => h.IsLoaded && ReferenceEquals(h.DataContext, page) && h.ActualWidth > 0 && h.ActualHeight > 0);
        return host?.TranslatePoint(new Point(), Viewport);
    }

    private double? CurrentFitWidthZoom()
    {
        if (ViewModel.SelectedPage is not { } target || Viewport.ActualWidth < 100 || SpreadForPage(target) is not { } spread) return null;
        return PageSpreadGeometry.FitWidthZoom(spread, FitWidthAvailableWidth());
    }

    // Reserve the real scrollbar width even before it appears, unless the
    // tablet layout hides scrollbars. The paper keeps a small gutter either side.
    private double FitWidthAvailableWidth() => Viewport.ActualWidth - PageList.Padding.Left - PageList.Padding.Right - 4 -
        (ScrollViewer.GetVerticalScrollBarVisibility(PageList) == ScrollBarVisibility.Hidden ? 0 : SystemParameters.VerticalScrollBarWidth);

    private void MarkFitWidthActive()
    {
        _fitWidthActive = true;
        FitWidthButton.Foreground = (Brush)FindResource("Accent");
    }

    /// <summary>
    /// Move a one-finger drag from the clamped scroll offset into elastic overscroll
    /// at document edges. Returns the clamped offset to scroll to.
    /// </summary>
    private Point ApplyElasticDrag(ScrollViewer scroll, Vector delta)
    {
        var virtualOffset = _requestedTouchOffset + _overscrollRaw + delta;
        var next = new Point(Math.Clamp(virtualOffset.X, 0, scroll.ScrollableWidth), Math.Clamp(virtualOffset.Y, 0, scroll.ScrollableHeight));
        // Pages narrower than the window do not wobble sideways.
        _overscrollRaw = new Vector(scroll.ScrollableWidth > 0 ? virtualOffset.X - next.X : 0, virtualOffset.Y - next.Y);
        _overscrollShift = new Vector(-ViewportGestureMath.RubberBand(_overscrollRaw.X, Math.Max(1, Viewport.ActualWidth)),
            -ViewportGestureMath.RubberBand(_overscrollRaw.Y, Math.Max(1, Viewport.ActualHeight)));
        ApplyViewportMatrix();
        return next;
    }

    private void StartSpringBack()
    {
        if (_overscrollRaw == default && _overscrollShift == default) return;
        _overscrollRaw = default;
        _overscrollFrom = _overscrollShift;
        _springBackStartedAt = TouchTime;
        RequestViewportAnimation();
    }

    /// <summary>A fling that reaches the first or last page bounces briefly instead of stopping dead.</summary>
    private void StartEdgeBounce(Vector scrollDelta, bool horizontal, bool vertical)
    {
        var amplitude = new Vector(
            horizontal ? -Math.Sign(scrollDelta.X) * Math.Min(Math.Abs(scrollDelta.X) * 3, Viewport.ActualWidth * .05) : 0,
            vertical ? -Math.Sign(scrollDelta.Y) * Math.Min(Math.Abs(scrollDelta.Y) * 3, Viewport.ActualHeight * .05) : 0);
        if (amplitude.Length < 2) return;
        _bounceAmplitude = amplitude;
        _bounceStartedAt = TouchTime;
        RequestViewportAnimation();
    }

    private void StartSettle(Matrix from)
    {
        if (Math.Abs(from.M11 - 1) < .002 && Math.Abs(from.OffsetX) < .5 && Math.Abs(from.OffsetY) < .5)
        { _gestureMatrix = Matrix.Identity; ApplyViewportMatrix(); return; }
        _settleFrom = from;
        _gestureMatrix = from;
        _settleStartedAt = TouchTime;
        ApplyViewportMatrix();
        RequestViewportAnimation();
    }

    private void RequestViewportAnimation()
    {
        if (_viewportAnimating) return;
        _viewportAnimating = true;
        CompositionTarget.Rendering += AnimateViewport;
    }

    private void AnimateViewport(object? sender, EventArgs e)
    {
        if (_closing || AnyPenDown) { StopViewportAnimations(keepDisplayed: false); return; }
        var now = TouchTime;
        var running = false;
        if (double.IsFinite(_settleStartedAt))
        {
            var eased = ViewportGestureMath.EaseOut((now - _settleStartedAt) / SettleMilliseconds);
            var from = _settleFrom;
            _gestureMatrix = new Matrix(from.M11 + (1 - from.M11) * eased, 0, 0, from.M22 + (1 - from.M22) * eased,
                from.OffsetX * (1 - eased), from.OffsetY * (1 - eased));
            if (eased >= 1) { _gestureMatrix = Matrix.Identity; _settleStartedAt = double.NaN; } else running = true;
        }
        if (double.IsFinite(_springBackStartedAt))
        {
            var eased = ViewportGestureMath.EaseOut((now - _springBackStartedAt) / SpringBackMilliseconds);
            _overscrollShift = _overscrollFrom * (1 - eased);
            if (eased >= 1) { _overscrollShift = default; _springBackStartedAt = double.NaN; } else running = true;
        }
        if (double.IsFinite(_bounceStartedAt))
        {
            var progress = (now - _bounceStartedAt) / BounceMilliseconds;
            _bounceShift = _bounceAmplitude * ViewportGestureMath.Bounce(progress);
            if (progress >= 1) { _bounceShift = default; _bounceStartedAt = double.NaN; } else running = true;
        }
        ApplyViewportMatrix();
        _viewportQuietAfter = Environment.TickCount64 + 180;
        if (!running) StopViewportAnimations(keepDisplayed: true);
    }

    /// <summary>
    /// Stop easing. Unless <paramref name="keepDisplayed"/>, the viewport snaps to rest
    /// (and a pinch commits without animation) so that pen input sees a still layout.
    /// </summary>
    private void StopViewportAnimations(bool keepDisplayed)
    {
        if (_viewportAnimating) { CompositionTarget.Rendering -= AnimateViewport; _viewportAnimating = false; }
        _settleStartedAt = _springBackStartedAt = _bounceStartedAt = double.NaN;
        if (keepDisplayed)
        {
            // Bake transient edge offsets into the gesture matrix for the next gesture.
            var shift = _overscrollShift + _bounceShift;
            if (shift != default) { var matrix = _gestureMatrix; matrix.Translate(shift.X, shift.Y); _gestureMatrix = matrix; }
        }
        else
        {
            if (_pinchPreview) CommitPinchPreview(settle: false);
            _gestureMatrix = Matrix.Identity;
        }
        _overscrollRaw = _overscrollShift = _bounceShift = default;
        ApplyViewportMatrix();
    }
}
