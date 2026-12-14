using L = Moye.Localization.LocalizationService;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Moye.Controls;

namespace Moye;

public partial class MainWindow
{
    private readonly TouchNavigationSession _touchNavigation = new();
    private readonly PenInputGuard _penInput = new();
    private readonly HashSet<int> _releasedTouchMouse = [];
    private readonly TouchTapRecognizer _touchTaps = new();
    private enum PanAxis { Undecided, Free, Horizontal, Vertical }
    private PanAxis _panAxis;
    private Vector _panTravel;
    private Point _requestedTouchOffset;
    private bool _touchRendering, _applyingTouchFrame;
    private bool _touchScrollPending;
    private TimeSpan _lastTouchFrame = TimeSpan.MinValue;
    private long _viewportQuietAfter;
    private bool DeferViewportBackgroundWork => _touchNavigation.Count > 0 || _touchNavigation.IsInertiaActive ||
        _touchNavigation.HasPendingFrame || _mousePanning || ViewportMotionActive || Environment.TickCount64 < _viewportQuietAfter;
    private static double TouchTime => Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency);

    private void InitializeTouchNavigation()
    {
        // A real mouse action (including a scrollbar or tool button) takes over
        // from a fling. Touch-promoted mouse events must not cancel their gesture.
        PreviewMouseDown += (_, e) =>
        {
            if (e.StylusDevice is null) ClearTouches(true);
            else if (PenInkCanvas.IsTouch(e.StylusDevice))
            {
                if (RejectNewTouch) _blockedTouches.Add(e.StylusDevice.Id);
                SuppressBlockedTouchMouse(this, e);
            }
        };
        PreviewMouseMove += SuppressBlockedTouchMouse;
        PreviewMouseUp += SuppressBlockedTouchMouse;
        PreviewStylusInRange += PenHover;
        PreviewStylusInAirMove += PenHover;
        PreviewStylusMove += (_, e) =>
        {
            if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus)
                _penInput.Move(e.StylusDevice.Id, Environment.TickCount64);
        };
        PreviewStylusOutOfRange += PenLeft;
        StylusLeave += (_, e) =>
        {
            // Changing the primary pointer can raise Leave while a pen still
            // hovers over the window. Only a physical exit ends that hover.
            if (!PenInkCanvas.IsTouch(e.StylusDevice) &&
                (!e.StylusDevice.InRange || !new Rect(RenderSize).Contains(e.GetPosition(this)))) PenLeft(this, e);
        };
        PreviewStylusDown += (_, e) =>
        {
            var id = e.StylusDevice.Id;
            if (PenInkCanvas.IsTouch(e.StylusDevice))
            {
                // Some controls act on stylus down before WPF promotes it to touch.
                BeginTouch(id);
                if (RejectNewTouch) { _blockedTouches.Add(id); e.Handled = true; }
                return;
            }
            _penInput.Contact(id, true, Environment.TickCount64);
            ClearTouches(true);
        };
        PreviewStylusUp += (_, e) =>
        {
            if (PenInkCanvas.IsTouch(e.StylusDevice)) EndBlockedTouch(e.StylusDevice.Id);
            else _penInput.Contact(e.StylusDevice.Id, false, Environment.TickCount64);
        };
        PreviewTouchDown += (_, e) =>
        {
            // A fresh Down can reuse a device ID after an interrupted contact.
            var id = e.TouchDevice.Id;
            BeginTouch(id);
            var bounds = e.GetTouchPoint(this).Bounds;
            if (RejectNewTouch || PenInputGuard.IsPalmSize(bounds.Width, bounds.Height))
            {
                _blockedTouches.Add(id); e.Handled = true;
                return;
            }
            if (e.OriginalSource is DependencyObject source && source != Viewport && !Viewport.IsAncestorOf(source)) ClearTouches(true);
        };
        PreviewTouchMove += (_, e) => { if (IsRejectedTouch(e.TouchDevice.Id)) e.Handled = true; };
        PreviewTouchUp += (_, e) =>
        {
            EndBlockedTouch(e.TouchDevice.Id);
            if (IsRejectedTouch(e.TouchDevice.Id)) e.Handled = true;
        };
        // Some drivers promote touch to mouse. Never let a document scrollbar
        // track button turn an accidental finger/palm contact into PageDown.
        Viewport.PreviewMouseDown += SuppressScrollbarTouchMouse;
        Viewport.PreviewMouseMove += SuppressScrollbarTouchMouse;
        Viewport.PreviewMouseUp += SuppressScrollbarTouchMouse;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewModel.IsBusy) && ViewModel.IsBusy) ClearTouches();
        };
        Deactivated += (_, _) => _penInput.Reset(Environment.TickCount64);
        Closed += (_, _) => { ClearTouches(); _blockedTouches.Clear(); _releasedTouchMouse.Clear(); ResetThumbnailWork(); };
    }

    private bool RejectNewTouch => IsViewportPenContactActive || _penInput.RejectTouch(Environment.TickCount64);
    private bool IsRejectedTouch(int id) => _blockedTouches.Contains(id) || _releasedTouchMouse.Contains(id);

    private void BeginTouch(int id)
    {
        _blockedTouches.Remove(id);
        _releasedTouchMouse.Remove(id);
    }

    private void EndBlockedTouch(int id)
    {
        // WPF can deliver stylus Up, touch Up and promoted mouse Up for the
        // same hardware cursor. Retire its rejection at the next fresh Down.
        if (_blockedTouches.Remove(id)) _releasedTouchMouse.Add(id);
    }

    private void PenHover(object sender, StylusEventArgs e)
    {
        if (!PenInkCanvas.IsTouch(e.StylusDevice)) _penInput.Hover(e.StylusDevice.Id, Environment.TickCount64);
    }

    private void PenLeft(object sender, StylusEventArgs e)
    {
        if (!PenInkCanvas.IsTouch(e.StylusDevice)) _penInput.Leave(e.StylusDevice.Id, Environment.TickCount64);
    }

    private void SuppressBlockedTouchMouse(object sender, MouseEventArgs e)
    {
        if (e.StylusDevice is { } device && PenInkCanvas.IsTouch(device) && IsRejectedTouch(device.Id)) e.Handled = true;
    }

    private void ViewportTouchDown(object sender, TouchEventArgs e)
    {
        e.Handled = true;
        if (!_ready || _closing || ViewModel.IsBusy || ViewModel.IsLibraryVisible || AnyPenDown)
        { _blockedTouches.Add(e.TouchDevice.Id); return; }
        var scroll = GetScroll();
        var source = e.OriginalSource as DependencyObject;
        if (IsDocumentScrollBar(source, scroll))
        { _blockedTouches.Add(e.TouchDevice.Id); return; }
        // Keep deliberate controls, including text-box scrollbars, available
        // after applying the pen guard. Only the outer page scrollbar is touch-free.
        if (HasInputAncestor<ButtonBase>(source) || HasInputAncestor<ScrollBar>(source))
        { e.Handled = false; ClearTouches(true); return; }
        if (scroll is null) return;
        if (_touches.Count == 0)
        {
            // Catch a fling at the displayed position, including queued scroll
            // commands that have not reached the layout pass yet.
            ClearTouches();
            _requestedTouchOffset = new Point(scroll.HorizontalOffset, scroll.VerticalOffset);
        }
        else ApplyTouchFrame(TouchTime);
        _blockedTouches.Remove(e.TouchDevice.Id);
        if (!e.TouchDevice.Capture(Viewport)) return;
        _touches[e.TouchDevice.Id] = e.TouchDevice;
        var position = e.GetTouchPoint(Viewport).Position;
        _touchNavigation.BeginContact(e.TouchDevice.Id, position, TouchTime,
            minimumPanDistance: HasInputAncestor<PageEditor>(source) ? 0 : 12);
        _touchTaps.Down(e.TouchDevice.Id, position, TouchTime);
        ResetPanAxis();
        _viewportQuietAfter = Environment.TickCount64 + 180;
    }

    private void SuppressScrollbarTouchMouse(object sender, MouseEventArgs e)
    {
        if (PenInkCanvas.IsTouch(e.StylusDevice) && IsDocumentScrollBar(e.OriginalSource as DependencyObject, GetScroll()))
            e.Handled = true;
    }

    private static bool IsDocumentScrollBar(DependencyObject? source, ScrollViewer? documentScroll)
    {
        if (documentScroll is null) return false;
        var bar = FindInputAncestor<ScrollBar>(source);
        return bar is not null && ReferenceEquals(FindInputAncestor<ScrollViewer>(bar), documentScroll);
    }

    private void ViewportTouchMove(object sender, TouchEventArgs e)
    {
        if (_blockedTouches.Contains(e.TouchDevice.Id)) { e.Handled = true; return; }
        if (!_touches.ContainsKey(e.TouchDevice.Id)) return;
        e.Handled = true;
        if (AnyPenDown) { ClearTouches(true); return; }
        var position = e.GetTouchPoint(Viewport).Position;
        _touchNavigation.MoveContact(e.TouchDevice.Id, position, TouchTime);
        _touchTaps.Move(e.TouchDevice.Id, position);
        RequestTouchFrame();
    }

    private void ViewportTouchUp(object sender, TouchEventArgs e)
    {
        if (_blockedTouches.Contains(e.TouchDevice.Id)) { e.Handled = true; return; }
        if (!_touches.ContainsKey(e.TouchDevice.Id)) return;
        e.Handled = true;
        var now = TouchTime;
        var position = e.GetTouchPoint(Viewport).Position;
        _touchNavigation.MoveContact(e.TouchDevice.Id, position, now);
        ApplyTouchFrame(now); // Include the last position even without a final Move packet.
        // A pinch or a stretched edge settles in place rather than flinging.
        _touchNavigation.EndContact(e.TouchDevice.Id, now, allowInertia: !_pinchPreview && _overscrollRaw == default);
        if (_touchNavigation.IsInertiaActive && _panAxis is PanAxis.Horizontal or PanAxis.Vertical)
            _touchNavigation.StopInertiaAxes(_panAxis == PanAxis.Vertical, _panAxis == PanAxis.Horizontal);
        _touches.Remove(e.TouchDevice.Id);
        if (e.TouchDevice.Captured == Viewport) e.TouchDevice.Capture(null);
        var tap = _touchTaps.Up(e.TouchDevice.Id, position, now);
        ResetPanAxis();
        if (_touches.Count == 0)
        {
            if (_pinchPreview) CommitPinchPreview(settle: true);
            else StartSpringBack();
        }
        if (_touchNavigation.IsInertiaActive) RequestTouchFrame();
        else FinishTouchFrameWork();
        if (tap != TouchTapKind.None) HandleTouchTap(tap, position);
    }

    private void ViewportLostTouch(object sender, TouchEventArgs e)
    {
        // Expected releases remove the device first. An unexpected capture loss
        // cancels the whole gesture, so no stale movement or fling survives it.
        if (_touches.ContainsKey(e.TouchDevice.Id)) ClearTouches(true);
    }

    private void RequestTouchFrame()
    {
        if (_touchRendering) return;
        _touchRendering = true;
        CompositionTarget.Rendering += RenderTouchFrame;
    }

    private void RenderTouchFrame(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs rendering)
        {
            // WPF can raise Rendering again after layout changes in this frame.
            if (rendering.RenderingTime == _lastTouchFrame) return;
            _lastTouchFrame = rendering.RenderingTime;
        }
        if (_closing || !IsActive || ViewModel.IsBusy || ViewModel.IsLibraryVisible || AnyPenDown)
        { ClearTouches(true); return; }
        ApplyTouchFrame(TouchTime);
        if (!_touchNavigation.HasPendingFrame && !_touchNavigation.IsInertiaActive) FinishTouchFrameWork();
    }

    private void ApplyTouchFrame(double now)
    {
        if (_applyingTouchFrame || AnyPenDown || !_touchNavigation.TryTakeFrame(now, out var frame)) return;
        var scroll = GetScroll();
        if (scroll is null) return;
        _applyingTouchFrame = true;
        try
        {
            // A pinch moves a cached picture of the pages until the fingers lift;
            // one real zoom then replaces it (see MainWindow.ViewportMotion).
            if (_pinchPreview || (Math.Abs(frame.Scale - 1) > .000001 && !_workspace.LockZoom))
            {
                BeginPinchPreview();
                ApplyPinchFrame(frame);
                _viewportQuietAfter = Environment.TickCount64 + 180;
                return;
            }
            // Virtualization can reconcile estimated extents as mixed-size PDF
            // pages appear. Rebase only after ScrollChanged acknowledges layout.
            if (!_touchScrollPending) _requestedTouchOffset = new Point(scroll.HorizontalOffset, scroll.VerticalOffset);
            var delta = LockPanAxis(frame.ScrollDelta, frame.IsInertial);
            var desired = _requestedTouchOffset + delta;
            var next = new Point(Math.Clamp(desired.X, 0, scroll.ScrollableWidth), Math.Clamp(desired.Y, 0, scroll.ScrollableHeight));
            if (!frame.IsInertial && _touchNavigation.Count > 0) next = ApplyElasticDrag(scroll, delta);
            if (frame.IsInertial)
            {
                bool clippedX = next.X != desired.X, clippedY = next.Y != desired.Y;
                _touchNavigation.StopInertiaAxes(clippedX || scroll.ScrollableWidth <= 0, clippedY || scroll.ScrollableHeight <= 0);
                if ((clippedX && scroll.ScrollableWidth > 0) || clippedY) StartEdgeBounce(delta, clippedX && scroll.ScrollableWidth > 0, clippedY);
            }
            // Keep the requested value between render callbacks: ScrollTo*
            // queues commands and actual offsets can still be one layout behind.
            _requestedTouchOffset = next;
            scroll.ScrollToHorizontalOffset(next.X);
            scroll.ScrollToVerticalOffset(next.Y);
            _touchScrollPending = true;
            _viewportQuietAfter = Environment.TickCount64 + 180;
        }
        finally { _applyingTouchFrame = false; }
    }

    private void ResetPanAxis() { _panAxis = PanAxis.Undecided; _panTravel = default; }

    /// <summary>
    /// A drag that starts clearly vertical (or horizontal) stays on that axis, so a zoomed-in
    /// page scrolls straight instead of drifting sideways. Diagonal starts move freely.
    /// </summary>
    private Vector LockPanAxis(Vector delta, bool inertial)
    {
        if (!inertial && _touchNavigation.Count == 1 && _panAxis == PanAxis.Undecided)
        {
            _panTravel += delta;
            if (_panTravel.Length >= 10)
                _panAxis = Math.Abs(_panTravel.Y) > 1.7 * Math.Abs(_panTravel.X) ? PanAxis.Vertical
                    : Math.Abs(_panTravel.X) > 1.7 * Math.Abs(_panTravel.Y) ? PanAxis.Horizontal : PanAxis.Free;
        }
        if (_touchNavigation.Count > 1 && !inertial) return delta;
        return _panAxis switch
        {
            PanAxis.Vertical => new Vector(0, delta.Y),
            PanAxis.Horizontal => new Vector(delta.X, 0),
            _ => delta
        };
    }

    private void HandleTouchTap(TouchTapKind tap, Point position)
    {
        if (!_ready || ViewModel.IsBusy || AnyPenDown || !ViewModel.IsEditorVisible) return;
        if (tap == TouchTapKind.DoubleTap) { DoubleTapFitWidth(position); return; }
        if (!_workspace.TouchTapUndo) return;
        if (tap == TouchTapKind.TwoFinger && ViewModel.CanUndo) { UndoClick(this, new()); ShowViewportHud(L.Text("Shell.TouchUndo")); }
        else if (tap == TouchTapKind.ThreeFinger && ViewModel.CanRedo) { RedoClick(this, new()); ShowViewportHud(L.Text("Shell.TouchRedo")); }
    }

    /// <summary>
    /// A one-finger double-tap eases back to Fit Width, keeping the tapped part of the page
    /// at the same height. It is navigation: the zoom lock and two-finger guard both disable it.
    /// </summary>
    private void DoubleTapFitWidth(Point position)
    {
        if (_workspace.LockZoom || _workspace.TwoFingerNavigationOnly) return;
        FitWidthAround(position);
        if (_fitWidthActive) ShowViewportHud(L.Text("Features.Command.fit-width.Name"));
    }

    private void FinishTouchFrameWork()
    {
        if (_touchRendering) { CompositionTarget.Rendering -= RenderTouchFrame; _touchRendering = false; }
        _viewportQuietAfter = Environment.TickCount64 + 180;
        if (_touchNavigation.Count == 0) ScheduleFitWidth();
    }

    private void ClearTouches(bool block = false)
    {
        bool moving = _touchNavigation.Count > 0 || _touchNavigation.IsInertiaActive || _touchNavigation.HasPendingFrame || _touchScrollPending;
        _touchScrollPending = false;
        if (_touchRendering) { CompositionTarget.Rendering -= RenderTouchFrame; _touchRendering = false; }
        _touchNavigation.Cancel();
        _touchTaps.Cancel();
        ResetPanAxis();
        // Pens and new navigation see a still, untransformed layout.
        if (!_committingGesture) StopViewportAnimations(keepDisplayed: false);
        var devices = _touches.Values.ToArray();
        // A rejected palm stays rejected until Up, even when a pen, another
        // touch, navigation or a popup cancels the active gesture in between.
        if (block) foreach (var id in _touches.Keys) _blockedTouches.Add(id);
        _touches.Clear();
        foreach (var device in devices) if (device.Captured == Viewport) device.Capture(null);
        if (moving && GetScroll() is { } scroll)
        {
            _requestedTouchOffset = new Point(scroll.HorizontalOffset, scroll.VerticalOffset);
            // Overwrite any pending command. The pen's early gate additionally
            // drains layout synchronously before accepting its first ink sample.
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset);
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset);
        }
        if (moving) ResumeDeferredFitWidth();
    }
}
