using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Moye.Controls;
using L = Moye.Localization.LocalizationService;

namespace Moye;

public partial class MainWindow
{
    private bool _paperOnlyMode, _floatingToolsExpanded;
    private bool _referenceBeforePaperOnly, _chromeWasHidden;
    private bool ChromeHidden => _focusMode || _paperOnlyMode;
    private bool FloatingToolsVisible => ChromeHidden && (!_paperOnlyMode || _floatingToolsExpanded);
    private Button FloatingToolAnchor(Button button) => _paperOnlyMode && !_floatingToolsExpanded ? FloatingToolsButton : button;
    /// <summary>A secondary floating action, or the More button that reveals it.</summary>
    private Button FloatingMoreAnchor(Button button) => FloatingToolAnchor(_focusMoreExpanded ? button : FocusMoreButton);

    private void PaperOnlyClick(object sender, RoutedEventArgs e) => TogglePaperOnly();
    private void FloatingToolsClick(object sender, RoutedEventArgs e) => ToggleFloatingTools();
    private void ExitWritingModesClick(object sender, RoutedEventArgs e) => ExitWritingModes();

    private void PrepareChromeChange()
    {
        ClearTouches(); CommitEditors(); CloseSettingsPopups();
    }

    private void TogglePaperOnly()
    {
        if (ViewModel.IsLibraryVisible || ViewModel.IsBusy || AnyPenDown) return;
        PrepareChromeChange();
        if (!_paperOnlyMode)
        {
            if (!ChromeHidden) _sidebarBeforeFocus = Sidebar.Visibility == Visibility.Visible;
            _referenceBeforePaperOnly = ReferenceHost.Visibility == Visibility.Visible;
            ReferenceHost.Visibility = Visibility.Collapsed;
            _paperOnlyMode = true;
        }
        else
        {
            _paperOnlyMode = false;
            RestorePaperReference();
        }
        _floatingToolsExpanded = false;
        ApplyFocusChrome();
        if (_paperOnlyMode) FloatingToolsButton.Focus();
        else if (_focusMode) ExitFocusButton.Focus();
        else PaperOnlyButton.Focus();
    }

    private void ToggleFloatingTools()
    {
        if (!_paperOnlyMode || ViewModel.IsBusy || AnyPenDown) return;
        PrepareChromeChange();
        _floatingToolsExpanded = !_floatingToolsExpanded;
        if (!_floatingToolsExpanded) CollapseFocusMore();
        ApplyFocusChrome();
        if (_floatingToolsExpanded) FocusPenButton.Focus();
        else FloatingToolsButton.Focus();
    }

    private void RestorePaperReference()
    {
        if (_referenceBeforePaperOnly && ReferenceHost.Content is not null)
            ReferenceHost.Visibility = Visibility.Visible;
        _referenceBeforePaperOnly = false;
    }

    private void ExitWritingModes()
    {
        PrepareChromeChange();
        if (_paperOnlyMode) RestorePaperReference();
        _paperOnlyMode = false;
        _floatingToolsExpanded = false;
        _tabletLayoutAuto = false;
        CollapseFocusMore();
        if (_focusMode) ToggleFocus();
        else ApplyFocusChrome();
        if (ViewModel.IsEditorVisible) PaperOnlyButton.Focus();
    }

    private void ToggleFocus()
    {
        if (!_focusMode && (ViewModel.IsBusy || AnyPenDown)) return;
        PrepareChromeChange();
        if (!_focusMode)
        {
            if (ViewModel.IsLibraryVisible) return;
            if (!ChromeHidden) _sidebarBeforeFocus = Sidebar.Visibility == Visibility.Visible;
            _oldWindowState = WindowState;
            _focusMode = true;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            _focusMode = false;
            _tabletLayoutAuto = false;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _oldWindowState;
        }
        FocusButton.Content = _focusMode ? "\uE73F" : "\uE740";
        L.Bind(FocusButton, ToolTipProperty, _focusMode ? "Core.ExitFocus" : "Core.Focus");
        ApplyFocusChrome();
    }

    private void ApplyFocusChrome()
    {
        NotebookHeader.Visibility = ChromeHidden ? Visibility.Collapsed : Visibility.Visible;
        WritingHeader.Visibility = ChromeHidden ? Visibility.Collapsed : Visibility.Visible;
        EditorFooter.Visibility = ChromeHidden && !ViewModel.HasSaveError ? Visibility.Collapsed : Visibility.Visible;
        if (ChromeHidden)
        {
            Sidebar.Visibility = Visibility.Collapsed;
            SidebarColumn.Width = new GridLength(0);
        }
        else if (_chromeWasHidden)
        {
            Sidebar.Visibility = _sidebarBeforeFocus ? Visibility.Visible : Visibility.Collapsed;
            SidebarColumn.Width = new GridLength(_sidebarBeforeFocus ? 224 : 0);
        }
        _chromeWasHidden = ChromeHidden;
        FocusToolbar.Visibility = FloatingToolsVisible ? Visibility.Visible : Visibility.Collapsed;
        FloatingToolsButton.Visibility = _paperOnlyMode ? Visibility.Visible : Visibility.Collapsed;
        var circleLabel = _floatingToolsExpanded ? "Shell.HideFloatingTools" : "Shell.ShowFloatingTools";
        L.Bind(FloatingToolsButton, ToolTipProperty, circleLabel);
        L.Bind(FloatingToolsButton, AutomationProperties.NameProperty, circleLabel);
        FloatingToolsButton.Content = _floatingToolsExpanded ? "\uE70E" : "\uE713";
        // Like a tablet app, the paper keeps the whole screen and the tools float over it.
        // The first page starts below a top (or above a bottom) toolbar, then scrolls under it.
        EditingSurface.Margin = new Thickness(0);
        var toolbarInset = 0d;
        ArrangeFocusToolbar();
        if (FloatingToolsVisible)
        {
            // Inset by the tool row only, so opening More does not shift the pages.
            FocusWritingTools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var chrome = FocusToolbar.Padding.Top + FocusToolbar.Padding.Bottom + FocusToolbar.BorderThickness.Top + FocusToolbar.BorderThickness.Bottom;
            if (_toolbarEdge is ToolbarEdge.Top or ToolbarEdge.Bottom)
                toolbarInset = Math.Ceiling(FocusWritingTools.DesiredSize.Height + chrome) + (_toolbarEdge == ToolbarEdge.Top ? FocusToolbar.Margin.Top : FocusToolbar.Margin.Bottom) + 4;
        }
        var padding = ChromeHidden
            ? new Thickness(12, _toolbarEdge == ToolbarEdge.Top ? Math.Max(16, toolbarInset) : 16, 12, _toolbarEdge == ToolbarEdge.Bottom ? Math.Max(16, toolbarInset) : 16)
            : new Thickness(36, 28, 36, 28);
        var bars = ChromeHidden ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        if (PageList.Padding != padding || ScrollViewer.GetVerticalScrollBarVisibility(PageList) != bars)
        {
            PageList.Padding = padding;
            ScrollViewer.SetVerticalScrollBarVisibility(PageList, bars);
            ScrollViewer.SetHorizontalScrollBarVisibility(PageList, bars);
            ScheduleFitWidth();
        }
        UpdateFeatureNavigation();
    }
}
