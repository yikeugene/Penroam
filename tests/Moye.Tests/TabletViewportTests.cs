using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Moye.Controls;
using Moye.Models;
using Moye.ViewModels;
using ShellFixture = Moye.Tests.PageSpreadInteractionTests.ShellFixture;

namespace Moye.Tests;

/// <summary>Tablet-style pinch, elastic edges and the floating full-screen layout, on detached production chrome.</summary>
[Collection("Page spread shell")]
public sealed class TabletViewportTests(PageSpreadTestApplication application)
{
    [Fact]
    public void PinchCommitKeepsThePaperPointUnderTheFingersAndLeavesNoTransform() => application.Run(() =>
    {
        using var fixture = new ShellFixture(3);
        fixture.Model.Zoom = .5; fixture.Layout();
        var page = fixture.Model.SelectedPage!;
        var start = new Point(fixture.Viewport.ActualWidth / 2, 320);
        var paperPoint = PaperPointAt(fixture, page, start);
        var end = start + new Vector(18, 40);

        Invoke(fixture.Window, "BeginPinchPreview");
        Invoke(fixture.Window, "ApplyPinchFrame", new TouchNavigationFrame(start, end, 1.5, start - end, false));
        // The preview is display-only: the real zoom is unchanged until the fingers lift.
        Assert.Equal(.5, fixture.Model.Zoom, 9);
        Assert.NotNull(fixture.List.CacheMode);
        Assert.Equal(1.5, ViewportMatrix(fixture).M11, 6);

        Invoke(fixture.Window, "CommitPinchPreview", false, false); fixture.Layout();
        Assert.Equal(.75, fixture.Model.Zoom, 6);
        Assert.False(Get<bool>(fixture.Window, "_pinchPreview"));
        Assert.Null(fixture.List.CacheMode);
        Assert.True(ViewportMatrix(fixture).IsIdentity);
        var host = fixture.Editors.Keys.First(h => ReferenceEquals(h.DataContext, page));
        var shown = host.TranslatePoint(new Point(paperPoint.X * host.ActualWidth / page.Page.Width, paperPoint.Y * host.ActualHeight / page.Page.Height), fixture.Viewport);
        Assert.InRange(Math.Abs(shown.Y - end.Y), 0, 2);
    });

    [Fact]
    public void ReleasingNearFitWidthRestsExactlyAtFitWidth() => application.Run(() =>
    {
        using var fixture = new ShellFixture(2);
        fixture.Layout();
        var fit = (double)Invoke(fixture.Window, "CurrentFitWidthZoom")!;
        fixture.Model.Zoom = fit * .8; fixture.Layout();
        var center = new Point(fixture.Viewport.ActualWidth / 2, 300);
        Invoke(fixture.Window, "BeginPinchPreview");
        Invoke(fixture.Window, "ApplyPinchFrame", new TouchNavigationFrame(center, center, 1.03 / .8, default, false));
        Invoke(fixture.Window, "CommitPinchPreview", false, false); fixture.Layout();
        Assert.Equal(fit, fixture.Model.Zoom, 9);
        Assert.True(Get<bool>(fixture.Window, "_fitWidthActive"));
    });

    [Fact]
    public void DoubleTapEasesBackToFitWidthAroundTheTappedPoint() => application.Run(() =>
    {
        using var fixture = new ShellFixture(3);
        var fit = (double)Invoke(fixture.Window, "CurrentFitWidthZoom")!;
        fixture.Model.Zoom = fit * 1.5; fixture.Layout();
        fixture.Scroll.ScrollToVerticalOffset(1000); fixture.Layout();
        // The undo-tap switch governs two- and three-finger taps, not navigation.
        Get<WorkspacePreferences>(fixture.Window, "_workspace").TouchTapUndo = false;
        var tap = new Point(fixture.Viewport.ActualWidth / 2, 300);
        var page = fixture.Model.Pages[0];
        var paperPoint = PaperPointAt(fixture, page, tap);

        Invoke(fixture.Window, "HandleTouchTap", TouchTapKind.DoubleTap, tap); fixture.Layout();
        Assert.Equal(fit, fixture.Model.Zoom, 9);
        Assert.True(Get<bool>(fixture.Window, "_fitWidthActive"));
        // The page eases from the old scale instead of jumping...
        Assert.InRange(ViewportMatrix(fixture).M11, 1.01, 1.51);
        // ...and a pen at once sees the resting layout, with the tapped paper height still under the finger.
        Invoke(fixture.Window, "ClearTouches", true); fixture.Layout();
        Assert.True(ViewportMatrix(fixture).IsIdentity);
        var host = fixture.Host(page);
        var shown = host.TranslatePoint(new Point(paperPoint.X * host.ActualWidth / page.Page.Width, paperPoint.Y * host.ActualHeight / page.Page.Height), fixture.Viewport);
        Assert.InRange(Math.Abs(shown.Y - tap.Y), 0, 2);
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ZoomLockAndTwoFingerGuardIgnoreADoubleTap(bool lockZoom, bool twoFingers) => application.Run(() =>
    {
        using var fixture = new ShellFixture(2);
        fixture.Model.Zoom = .5; fixture.Layout();
        var workspace = Get<WorkspacePreferences>(fixture.Window, "_workspace");
        workspace.LockZoom = lockZoom; workspace.TwoFingerNavigationOnly = twoFingers;
        Invoke(fixture.Window, "HandleTouchTap", TouchTapKind.DoubleTap, new Point(400, 300)); fixture.Layout();
        Assert.Equal(.5, fixture.Model.Zoom, 9);
        Assert.False(Get<bool>(fixture.Window, "_fitWidthActive"));
    });

    [Fact]
    public void PinchPastTheMaximumSpringsBackAndAPenSeesAStillLayout() => application.Run(() =>
    {
        using var fixture = new ShellFixture(2);
        fixture.Model.Zoom = 3; fixture.Layout();
        var center = new Point(fixture.Viewport.ActualWidth / 2, 300);
        Invoke(fixture.Window, "BeginPinchPreview");
        Invoke(fixture.Window, "ApplyPinchFrame", new TouchNavigationFrame(center, center, 3, default, false));
        var stretched = 3 * ViewportMatrix(fixture).M11;
        Assert.InRange(stretched, 4.0001, 4 * Math.Exp(.35));

        Invoke(fixture.Window, "CommitPinchPreview", true, false); fixture.Layout();
        Assert.Equal(4, fixture.Model.Zoom, 9);
        // The committed layout starts at the stretched size and eases back to rest...
        Assert.InRange(ViewportMatrix(fixture).M11, 1.0001, 2);
        // ...unless a pen (or any other navigation) interrupts, which snaps to rest at once.
        Invoke(fixture.Window, "ClearTouches", true);
        Assert.True(ViewportMatrix(fixture).IsIdentity);
        Assert.False(Get<bool>(fixture.Window, "_viewportAnimating"));
    });

    [Fact]
    public void ClearingTouchesDuringAPinchCommitsItWithoutAnimation() => application.Run(() =>
    {
        using var fixture = new ShellFixture(2);
        fixture.Model.Zoom = .6; fixture.Layout();
        var center = new Point(fixture.Viewport.ActualWidth / 2, 280);
        Invoke(fixture.Window, "BeginPinchPreview");
        Invoke(fixture.Window, "ApplyPinchFrame", new TouchNavigationFrame(center, center, 1.25, default, false));
        Invoke(fixture.Window, "ClearTouches", true); fixture.Layout();
        Assert.Equal(.75, fixture.Model.Zoom, 6);
        Assert.False(Get<bool>(fixture.Window, "_pinchPreview"));
        Assert.True(ViewportMatrix(fixture).IsIdentity);
        Assert.Null(fixture.List.CacheMode);
    });

    [Fact]
    public void DraggingPastTheFirstPageStretchesElasticallyAndNeverScrollsOutOfRange() => application.Run(() =>
    {
        using var fixture = new ShellFixture(3);
        fixture.Model.Zoom = .5; fixture.Layout();
        fixture.Scroll.ScrollToVerticalOffset(0); fixture.Layout();
        Set(fixture.Window, "_requestedTouchOffset", new Point(fixture.Scroll.HorizontalOffset, 0));
        var next = (Point)Invoke(fixture.Window, "ApplyElasticDrag", fixture.Scroll, new Vector(0, -120))!;
        Assert.Equal(0, next.Y);
        var stretch = ViewportMatrix(fixture).OffsetY;
        Assert.InRange(stretch, 1, 119.9);
        // Pulling back first relaxes the stretch before the document scrolls.
        next = (Point)Invoke(fixture.Window, "ApplyElasticDrag", fixture.Scroll, new Vector(0, 60))!;
        Assert.Equal(0, next.Y);
        Assert.InRange(ViewportMatrix(fixture).OffsetY, .1, stretch - .1);
        next = (Point)Invoke(fixture.Window, "ApplyElasticDrag", fixture.Scroll, new Vector(0, 100))!;
        Assert.Equal(40, next.Y, 6);
        Assert.Equal(0, ViewportMatrix(fixture).OffsetY, 6);
        Invoke(fixture.Window, "ApplyElasticDrag", fixture.Scroll, new Vector(0, -200));
        Invoke(fixture.Window, "ClearTouches", true);
        Assert.True(ViewportMatrix(fixture).IsIdentity);
    });

    [Theory]
    [InlineData("top")]
    [InlineData("bottom")]
    [InlineData("left")]
    [InlineData("right")]
    public void FullScreenToolsFloatOverTheWholePaperAndDockOnTheChosenEdge(string edge) => application.Run(() =>
    {
        using var fixture = new ShellFixture(2);
        var workspace = Get<WorkspacePreferences>(fixture.Window, "_workspace");
        workspace.FocusToolbarEdge = edge;
        Set(fixture.Window, "_focusMode", true);
        Invoke(fixture.Window, "ApplyWorkspaceOptions"); fixture.Layout();
        var toolbar = (FrameworkElement)fixture.Window.FindName("FocusToolbar");
        var tools = (StackPanel)fixture.Window.FindName("FocusWritingTools");
        var surface = (FrameworkElement)fixture.Window.FindName("EditingSurface");
        Assert.Equal(Visibility.Visible, toolbar.Visibility);
        Assert.Equal(new Thickness(0), surface.Margin);
        Assert.Equal(ScrollBarVisibility.Hidden, ScrollViewer.GetVerticalScrollBarVisibility(fixture.List));
        var vertical = edge is "left" or "right";
        Assert.Equal(vertical ? Orientation.Vertical : Orientation.Horizontal, tools.Orientation);
        Assert.Equal(edge switch { "left" => HorizontalAlignment.Left, "right" => HorizontalAlignment.Right, _ => HorizontalAlignment.Center },
            toolbar.HorizontalAlignment);
        // The paper spans the window beneath the floating tools.
        Assert.True(fixture.Viewport.ActualWidth >= fixture.Content.ActualWidth - 1);
        if (edge == "top") Assert.True(fixture.List.Padding.Top >= toolbar.ActualHeight);
        if (edge == "bottom") Assert.True(fixture.List.Padding.Bottom >= toolbar.ActualHeight);
        var bounds = toolbar.TransformToAncestor(fixture.Content).TransformBounds(new Rect(toolbar.RenderSize));
        Assert.True(new Rect(fixture.Content.RenderSize).Contains(bounds));
        foreach (var button in Descendants<Button>(tools).Where(b => b.IsVisible))
            Assert.True(button.ActualWidth >= 44 && button.ActualHeight >= 44, button.Name);

        Invoke(fixture.Window, "ExitWritingModes"); fixture.Layout();
        Assert.Equal(new Thickness(36, 28, 36, 28), fixture.List.Padding);
        Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetVerticalScrollBarVisibility(fixture.List));
    });

    [Fact]
    public void HandleTapSkipsSidesTooShortForTheToolbar() => application.Run(() =>
    {
        using var fixture = new ShellFixture(1, width: 1024, height: 650);
        var workspace = Get<WorkspacePreferences>(fixture.Window, "_workspace");
        workspace.FocusToolbarEdge = "top";
        Set(fixture.Window, "_paperOnlyMode", true);
        Set(fixture.Window, "_floatingToolsExpanded", true);
        Invoke(fixture.Window, "ApplyFocusChrome"); fixture.Layout();
        var handle = (Button)fixture.Window.FindName("FocusToolbarHandle");
        var toolbar = (FrameworkElement)fixture.Window.FindName("FocusToolbar");
        Assert.Equal(VerticalAlignment.Top, toolbar.VerticalAlignment);

        handle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Layout();
        Assert.Equal(VerticalAlignment.Bottom, toolbar.VerticalAlignment);
        Assert.Equal("bottom", workspace.FocusToolbarEdge);
        handle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Layout();
        Assert.Equal(VerticalAlignment.Top, toolbar.VerticalAlignment);
        Assert.Equal("top", workspace.FocusToolbarEdge);
    });

    [Fact]
    public void FavouritePensGiveWayOnANarrowPortraitScreen() => application.Run(() =>
    {
        using var fixture = new ShellFixture(1, width: 700, height: 1000);
        Set(fixture.Window, "_focusMode", true);
        Invoke(fixture.Window, "ApplyFocusChrome"); fixture.Layout();
        var toolbar = (FrameworkElement)fixture.Window.FindName("FocusToolbar");
        var bounds = toolbar.TransformToAncestor(fixture.Content).TransformBounds(new Rect(toolbar.RenderSize));
        Assert.True(bounds.Left >= 0 && bounds.Right <= 700, $"{bounds}");
    });

    private static Point PaperPointAt(ShellFixture fixture, PageViewModel page, Point viewportPoint)
    {
        var host = fixture.Editors.Keys.First(h => ReferenceEquals(h.DataContext, page));
        var local = fixture.Viewport.TranslatePoint(viewportPoint, host);
        return new Point(local.X * page.Page.Width / host.ActualWidth, local.Y * page.Page.Height / host.ActualHeight);
    }

    private static Matrix ViewportMatrix(ShellFixture fixture) => ((MatrixTransform)fixture.List.RenderTransform).Matrix;

    private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static object? Invoke(object target, string name, params object?[] args)
    {
        try { return target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args); }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        { ExceptionDispatchInfo.Capture(exception.InnerException).Throw(); throw; }
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
