using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Moye.Controls;
using Moye.Models;

namespace Moye;

/// <summary>
/// Tablet presentation: the floating toolbar's docking edge, the transient page/zoom
/// indicator, Windows tablet-posture detection and window limits that fit narrow,
/// high-scaling portrait screens.
/// </summary>
public partial class MainWindow
{
    private const int WmSettingChange = 0x001A;
    private const int SmConvertibleSlateMode = 0x2003;
    private const int SmDigitizer = 94;
    private const int NidIntegratedTouch = 0x01, NidReady = 0x80;
    private const double ToolbarDragThreshold = 6;
    private readonly DispatcherTimer _hudTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    private Point? _toolbarDragStart;
    private bool _toolbarDragged, _focusMoreExpanded, _tabletLayoutAuto;
    private bool? _lastSlatePosture;
    private ToolbarEdge _toolbarEdge = ToolbarEdge.Top; // The edge in use; the preferred one when it fits.

    private ToolbarEdge FocusEdge => ViewportGestureMath.ParseEdge(_workspace.FocusToolbarEdge, _workspace.FocusToolsOnRight);

    private void InitializeTabletView()
    {
        _hudTimer.Tick += (_, _) => HideViewportHud();
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(TabletWindowMessage);
            UpdateWindowLimits();
        };
        DpiChanged += (_, _) => UpdateWindowLimits();
        LocationChanged += (_, _) => UpdateWindowLimits();
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;
        Closed += (_, _) => { SystemParameters.StaticPropertyChanged -= SystemParametersChanged; _hudTimer.Stop(); };
        if (FocusToolbar.Parent is FrameworkElement toolbarHost)
            toolbarHost.SizeChanged += (_, _) => { if (FloatingToolsVisible) ApplyFocusChrome(); };
        ViewModel.PropertyChanged += (_, e) =>
        {
            // A notebook opened while the device is held as a tablet opens full screen.
            if (e.PropertyName == nameof(ViewModel.IsLibraryVisible) && ViewModel.IsEditorVisible)
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => ApplyTabletPosture(true)));
        };
    }

    private void SystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.BeginInvoke(new Action(UpdateWindowLimits));
    }

    // ---- Floating toolbar -------------------------------------------------------------

    /// <summary>
    /// Dock the floating tools on the preferred edge, or on a perpendicular edge when this
    /// screen is too short for a vertical toolbar (or too narrow for a horizontal one).
    /// </summary>
    private void ArrangeFocusToolbar()
    {
        var preferred = FocusEdge;
        ApplyToolbarEdge(preferred);
        if (!FloatingToolsVisible || FitFocusToolbar(false)) return;
        ApplyToolbarEdge(preferred is ToolbarEdge.Left or ToolbarEdge.Right ? ToolbarEdge.Top : ToolbarEdge.Left);
        if (FitFocusToolbar(false)) return;
        // Neither edge holds every tool: keep the preferred edge and set aside the tools
        // that All tools and shortcuts still reach.
        ApplyToolbarEdge(preferred);
        FitFocusToolbar(true);
    }

    /// <summary>Tools the floating toolbar may set aside on a short screen, least needed first.</summary>
    private IEnumerable<Button> FocusOverflowTools() => [FocusShapeButton, FocusSelectButton, FocusTypeButton, FocusLassoButton];

    private void ApplyToolbarEdge(ToolbarEdge edge)
    {
        _toolbarEdge = edge;
        var vertical = edge is ToolbarEdge.Left or ToolbarEdge.Right;
        // Float over the paper only: never over a reference page beside it, nor over
        // paper-only mode's circle button in the bottom corner.
        var reference = ReferenceHost.Visibility == Visibility.Visible ? (ReferenceHost.ActualWidth > 0 ? ReferenceHost.ActualWidth : ReferenceHost.Width) : 0;
        var margin = new Thickness(12 + (double.IsFinite(reference) ? reference : 0), 12, 12, 12);
        if (_paperOnlyMode)
        {
            var circle = FloatingToolsButton.Width + FloatingToolsButton.Margin.Left + 6;
            if (vertical) margin.Bottom += circle;
            else if (edge == ToolbarEdge.Bottom) margin.Left += circle;
        }
        FocusToolbar.Margin = margin;
        FocusToolbar.HorizontalAlignment = edge switch { ToolbarEdge.Left => HorizontalAlignment.Left, ToolbarEdge.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
        FocusToolbar.VerticalAlignment = edge switch { ToolbarEdge.Top => VerticalAlignment.Top, ToolbarEdge.Bottom => VerticalAlignment.Bottom, _ => VerticalAlignment.Center };
        FocusWritingTools.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        FocusPresetPanel.Orientation = FocusWritingTools.Orientation;
        FocusPresetScroll.HorizontalScrollBarVisibility = vertical ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        FocusPresetScroll.VerticalScrollBarVisibility = vertical ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        FocusPresetScroll.PanningMode = vertical ? PanningMode.VerticalOnly : PanningMode.HorizontalOnly;
        foreach (var divider in FocusWritingTools.Children.OfType<Border>().Where(b => Equals(b.Tag, "FocusDivider")))
        {
            divider.Width = vertical ? 24 : 1; divider.Height = vertical ? 1 : 24;
            divider.Margin = vertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0);
        }
        DockPanel.SetDock(FocusWritingTools, edge switch
        {
            ToolbarEdge.Bottom => Dock.Bottom, ToolbarEdge.Left => Dock.Left, ToolbarEdge.Right => Dock.Right, _ => Dock.Top
        });
        FocusMorePanel.Columns = vertical ? 1 : 4;
        FocusMorePanel.Width = vertical ? 168 : double.NaN;
        // Beside a side toolbar, size the list to its buttons and line it up with More at the end.
        FocusMorePanel.VerticalAlignment = vertical ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        FocusMorePanel.Margin = edge switch
        {
            ToolbarEdge.Bottom => new Thickness(2, 0, 2, 4), ToolbarEdge.Left => new Thickness(4, 2, 0, 2),
            ToolbarEdge.Right => new Thickness(0, 2, 4, 2), _ => new Thickness(2, 4, 2, 0)
        };
        FloatingToolsButton.HorizontalAlignment = edge == ToolbarEdge.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    }

    /// <summary>
    /// Show as many favourite pens as fit beside the fixed tools on this screen.
    /// Returns false when even the fixed tools do not fit along this edge.
    /// </summary>
    private bool FitFocusToolbar(bool setAsideTools)
    {
        var vertical = FocusWritingTools.Orientation == Orientation.Vertical;
        var host = FocusToolbar.Parent as FrameworkElement;
        var area = host is { ActualWidth: > 0 } ? host.RenderSize : RenderSize;
        var margin = FocusToolbar.Margin;
        var room = vertical ? area.Height - margin.Top - margin.Bottom - 12 : area.Width - margin.Left - margin.Right - 12;
        foreach (var tool in FocusOverflowTools()) tool.Visibility = Visibility.Visible;
        var fixedLength = 0d;
        foreach (UIElement child in FocusWritingTools.Children)
        {
            if (child == FocusPresetScroll || child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            fixedLength += vertical ? child.DesiredSize.Height : child.DesiredSize.Width;
        }
        if (setAsideTools && room > 0)
        {
            // Never hide the tool in use, so the toolbar always shows what the pen will do.
            foreach (var tool in FocusOverflowTools().Where(tool => !(tool.Tag is string tag && Enum.TryParse<InkTool>(tag, out var kind) && kind == _tool)))
            {
                if (fixedLength <= room) break;
                fixedLength -= vertical ? tool.DesiredSize.Height : tool.DesiredSize.Width;
                tool.Visibility = Visibility.Collapsed;
            }
        }
        const double swatch = 48; // FocusToolButton: 44 DIP plus its 2 DIP margins.
        var favourites = Math.Max(0, Math.Floor((room - fixedLength) / swatch) * swatch);
        FocusPresetScroll.MaxWidth = vertical ? double.PositiveInfinity : favourites;
        FocusPresetScroll.MaxHeight = vertical ? favourites : double.PositiveInfinity;
        FocusPresetScroll.Visibility = favourites > 0 && FocusPresetPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        return room <= 0 || fixedLength <= room;
    }

    private void FocusMoreClick(object sender, RoutedEventArgs e)
    {
        PrepareChromeChange();
        _focusMoreExpanded = !_focusMoreExpanded;
        FocusMorePanel.Visibility = _focusMoreExpanded ? Visibility.Visible : Visibility.Collapsed;
        FocusMoreButton.Background = _focusMoreExpanded ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
        if (_focusMoreExpanded) FocusTwoPagesButton.Focus();
    }

    private void CollapseFocusMore()
    {
        _focusMoreExpanded = false;
        FocusMorePanel.Visibility = Visibility.Collapsed;
        FocusMoreButton.Background = Brushes.Transparent;
    }

    private void FocusToolbarHandleClick(object sender, RoutedEventArgs e) => CycleFocusToolbar();

    private void CycleFocusToolbar()
    {
        // Skip edges that would immediately fall back to the current position.
        var current = _toolbarEdge;
        var next = ViewportGestureMath.NextEdge(current);
        for (var edge = next; edge != current; edge = ViewportGestureMath.NextEdge(edge))
        {
            ApplyToolbarEdge(edge);
            if (!FitFocusToolbar(false)) continue;
            MoveFocusToolbar(edge);
            return;
        }
        // On very small screens let the normal layout move excess tools into overflow.
        MoveFocusToolbar(next);
    }

    private void FocusToolbarHandleDown(object sender, MouseButtonEventArgs e)
    {
        if (!ChromeHidden) return;
        _toolbarDragStart = e.GetPosition(this);
        _toolbarDragged = false;
        FocusToolbarHandle.CaptureMouse();
        e.Handled = true;
    }

    private void FocusToolbarHandleMove(object sender, MouseEventArgs e)
    {
        if (_toolbarDragStart is not { } start || !FocusToolbarHandle.IsMouseCaptured) return;
        var offset = e.GetPosition(this) - start;
        if (!_toolbarDragged && offset.Length < ToolbarDragThreshold) return;
        _toolbarDragged = true;
        FocusToolbar.RenderTransform = new TranslateTransform(offset.X, offset.Y);
        FocusToolbar.Opacity = .85;
        e.Handled = true;
    }

    private void FocusToolbarHandleUp(object sender, MouseButtonEventArgs e)
    {
        if (_toolbarDragStart is null) return;
        var dragged = _toolbarDragged;
        var position = e.GetPosition(this);
        EndToolbarDrag();
        e.Handled = true;
        if (dragged) MoveFocusToolbar(ViewportGestureMath.NearestEdge(position, RenderSize));
        else CycleFocusToolbar();
    }

    private void FocusToolbarHandleLost(object sender, MouseEventArgs e) => EndToolbarDrag();

    private void EndToolbarDrag()
    {
        _toolbarDragStart = null;
        _toolbarDragged = false;
        FocusToolbar.RenderTransform = Transform.Identity;
        FocusToolbar.Opacity = 1;
        if (FocusToolbarHandle.IsMouseCaptured) FocusToolbarHandle.ReleaseMouseCapture();
    }

    private async void MoveFocusToolbar(ToolbarEdge edge)
    {
        _workspace.FocusToolbarEdge = ViewportGestureMath.FormatEdge(edge);
        // Older versions read only the left/right choice.
        if (edge is ToolbarEdge.Left or ToolbarEdge.Right) _workspace.FocusToolsOnRight = edge == ToolbarEdge.Right;
        CloseSettingsPopups();
        ApplyFocusChrome();
        FocusToolbarHandle.Focus();
        await SaveWorkspaceAsync();
    }

    /// <summary>Settings popups open toward the paper from whichever edge holds the toolbar.</summary>
    private PlacementMode FocusPopupPlacement => _toolbarEdge switch
    {
        ToolbarEdge.Bottom => PlacementMode.Top,
        ToolbarEdge.Left => PlacementMode.Right,
        ToolbarEdge.Right => PlacementMode.Left,
        _ => PlacementMode.Bottom
    };

    // ---- Transient page / zoom indicator ------------------------------------------------

    private void ShowViewportHud(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        ViewportHudText.Text = text;
        ViewportHud.BeginAnimation(OpacityProperty, null);
        ViewportHud.Visibility = Visibility.Visible;
        ViewportHud.Opacity = 1;
        _hudTimer.Stop(); _hudTimer.Start();
    }

    private void HideViewportHud()
    {
        _hudTimer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { FillBehavior = FillBehavior.HoldEnd };
        fade.Completed += (_, _) => { if (ViewportHud.Opacity <= .01) ViewportHud.Visibility = Visibility.Collapsed; };
        ViewportHud.BeginAnimation(OpacityProperty, fade);
    }

    private void ShowPageIndicator()
    {
        if (ChromeHidden && !_pinchPreview && ViewModel.IsEditorVisible) ShowViewportHud(ViewModel.CurrentPageText);
    }

    // ---- Windows tablet posture ---------------------------------------------------------

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    /// <summary>
    /// True when Windows reports slate (tablet) posture on a device with a built-in touch
    /// screen, e.g. a foldable or 2-in-1 whose keyboard is folded away or detached.
    /// </summary>
    private static bool IsTabletPosture()
    {
        var digitizer = GetSystemMetrics(SmDigitizer);
        return (digitizer & NidIntegratedTouch) != 0 && (digitizer & NidReady) != 0 && GetSystemMetrics(SmConvertibleSlateMode) == 0;
    }

    private IntPtr TabletWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmSettingChange && lParam != IntPtr.Zero &&
            string.Equals(Marshal.PtrToStringUni(lParam), "ConvertibleSlateMode", StringComparison.Ordinal))
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => ApplyTabletPosture(false)));
        return IntPtr.Zero;
    }

    /// <summary>
    /// Follow a posture change: a tablet posture opens the full-screen tablet layout, and the
    /// laptop posture restores the workspace only if the posture (not the user) entered it.
    /// </summary>
    private void ApplyTabletPosture(bool notebookOpened)
    {
        if (!_ready || _closing || !_workspace.FollowTabletMode) return;
        var tablet = IsTabletPosture();
        if (!notebookOpened && _lastSlatePosture == tablet) return;
        _lastSlatePosture = tablet;
        if (tablet)
        {
            if (!ViewModel.IsEditorVisible || ViewModel.IsBusy || AnyPenDown || _focusMode) return;
            ToggleFocus();
            _tabletLayoutAuto = _focusMode;
            if (_tabletLayoutAuto && !_workspace.LockZoom) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (_focusMode) FitWidth(); }));
        }
        else if (_tabletLayoutAuto && !notebookOpened)
        {
            _tabletLayoutAuto = false;
            if (_focusMode && !AnyPenDown) ExitWritingModes();
        }
    }

    // ---- Window limits ------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// <summary>
    /// The desktop minimum (1024 × 700 DIP) is larger than a portrait tablet at high display
    /// scaling. Never demand more than the current monitor's work area, so the window, its
    /// full-screen layout and the paper always fit on screen.
    /// </summary>
    private void UpdateWindowLimits()
    {
        var work = new Size(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            var monitor = MonitorFromWindow(handle, 2); // MONITOR_DEFAULTTONEAREST
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                work = new Size((info.Work.Right - info.Work.Left) / dpi.DpiScaleX, (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY);
            }
        }
        MinWidth = Math.Clamp(Math.Floor(work.Width) - 8, 320, 1024);
        MinHeight = Math.Clamp(Math.Floor(work.Height) - 8, 320, 700);
    }
}
