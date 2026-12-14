using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Moye.Controls;
using Moye.Models;
using Moye.Services;
using Moye.ViewModels;
using Moye.Localization;
using L = Moye.Localization.LocalizationService;

namespace Moye;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }
    private readonly ErrorReporter _errors;
    private readonly Dictionary<Border, PageEditor> _editors = [];
    private readonly ScaleTransform _editorScale;
    private readonly Dictionary<Border, CancellationTokenSource> _loading = [];
    private readonly Dictionary<int, TouchDevice> _touches = [];
    private readonly HashSet<int> _blockedTouches = [];
    private readonly DispatcherTimer _thumbnailTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _pdfZoomTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly HashSet<PageEditor> _dirtyThumbnails = [];
    private InkTool _tool = InkTool.Pen;
    private InkTool _eraserTool = InkTool.PointEraser;
    private bool _eraserPopupDismissedOnButton;
    private Color _color = (Color)ColorConverter.ConvertFromString("#25334A");
    private Color _penColor = (Color)ColorConverter.ConvertFromString("#25334A");
    private Color _highlighterColor = (Color)ColorConverter.ConvertFromString("#F4CF58");
    private double _width = 2.5;
    private bool _ready, _closing, _suppressPageSelection, _focusMode, _addingPage, _fitWidthActive, _fitWidthPending;
    private WindowState _oldWindowState;
    private bool _sidebarBeforeFocus;
    private ScrollViewer? _scroll;
    private bool _fitWidthDeferred;
    private bool _zoomNavigationActive;
    private int _zoomNavigationRevision;
    private sealed record PageZoomAnchor(PageViewModel Page, Point PagePoint, Point ViewportPoint, bool RestoreHorizontal = true);
    private bool AnyPenDown => IsViewportPenContactActive || _editors.Values.Any(e => e.IsInputActive);

    public MainWindow(INotebookRepository repository, WritingPreferencesStore? preferencesStore = null, ErrorReporter? errors = null, IAppUpdateService? updateService = null, IUpdateInstaller? updateInstaller = null, WorkspacePreferencesStore? workspaceStore = null, WorkspacePreferences? workspace = null)
    {
        _errors = errors ?? new ErrorReporter(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moye", "error.log"));
        _preferencesStore = preferencesStore ?? new WritingPreferencesStore();
        if (workspace is not null) L.SetLanguage(workspace.UiLanguage);
        ViewModel = new(repository);
        _editorScale = new ScaleTransform(ViewModel.Zoom, ViewModel.Zoom);
        InitializeComponent(); DataContext = ViewModel;
        InitializePageLayout();
        InitializeInputStability();
        InitializeTouchNavigation();
        InitializeViewportMotion();
        InitializeTabletView();
        InitializeEditorDrop();
        InitializeWritingUi();
        InitializeTypingUi();
        InitializeWorkspace(workspaceStore, workspace);
        InitializeDocumentWorkflows(ReferenceHost);
        InitializeUpdates(updateService, updateInstaller);
        InitializeFeatureNavigation();
        InitializeLocalization();
        Width = Math.Min(1400, SystemParameters.WorkArea.Width - 24);
        Height = Math.Min(960, SystemParameters.WorkArea.Height - 24);
        SystemEvents.PowerModeChanged += PowerModeChanged;
        PageList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(DocumentScrolled));
        Viewport.SizeChanged += (_, e) => { if (e.WidthChanged) ScheduleFitWidth(); };
        ViewModel.DocumentReplaced += (_, _) => { ClearTouches(); ResetThumbnailWork(); _typingRequest++; _textPanelOverride = null; _scroll = null; SyncPageTemplate(); SelectLibraryCurrent(); UpdateTextToolbar(); };
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HasSaveError))
                EditorFooter.Visibility = ChromeHidden && !ViewModel.HasSaveError ? Visibility.Collapsed : Visibility.Visible;
            if (e.PropertyName == nameof(MainViewModel.SelectedPage)) ScheduleFitWidth();
            if (e.PropertyName == nameof(MainViewModel.Zoom))
            {
                _editorScale.ScaleX = _editorScale.ScaleY = ViewModel.Zoom;
                _pdfZoomTimer.Stop(); _pdfZoomTimer.Start();
            }
        };
        _pdfZoomTimer.Tick += async (_, _) => { if (DeferViewportBackgroundWork) return; _pdfZoomTimer.Stop(); await RefreshVisiblePdfsAsync(); };
        _thumbnailTimer.Tick += ProcessThumbnailWork;
    }

    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        await RunAsync(L.M("Core.Loading"), async () => { await LoadPreferencesAsync(); await ViewModel.InitializeAsync(); await LoadWorkspaceAsync(); _ready = true; UpdateTool(); });
        if (_preferencesLoadWarning is not null) MessageBox.Show(this, _preferencesLoadWarning, L.Text("Core.WritingSettings"), MessageBoxButton.OK, MessageBoxImage.Warning);
        if (_ready) await CheckForUpdatesAsync(false);
    }

    private Task RunAsync(LocalizedMessage message, Func<Task> action) => RunAsync(message.ToString(), action, message);

    private async Task RunAsync(string message, Func<Task> action, LocalizedMessage? localizedMessage = null)
    {
        if (ViewModel.IsBusy) return;
        var previousFocus = Keyboard.FocusedElement as UIElement;
        CloseSettingsPopups();
        if (localizedMessage is null) ViewModel.Operation = message;
        else ViewModel.SetOperation(localizedMessage.Key, localizedMessage.Arguments);
        ViewModel.IsBusy = true;
        try { await action(); }
        catch (OperationCanceledException) { ViewModel.SetStatus("Core.Canceled"); }
        catch (Exception ex) { MessageBox.Show(this, _errors.Report(ex), L.Text("Core.UnableToComplete"), MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            ViewModel.IsBusy = false;
            // Busy work disables the editor as well as pointer input. Restore
            // typing after Save, or focus the destination when navigation
            // removed the old control. Never steal focus from another app.
            if (IsActive)
            {
                if (previousFocus is { IsVisible: true, IsEnabled: true, Focusable: true }) previousFocus.Focus();
                else if (ViewModel.IsEditorVisible) PageList.Focus();
                else HomeSearch.Focus();
            }
        }
    }

    private void CommitEditors() { foreach (var editor in _editors.Values.ToArray()) editor.CommitPendingEdits(); }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        e.Cancel = true;
        var updatePath = _installOnClosePath;
        _installOnClosePath = null;
        if (ViewModel.IsBusy) { MessageBox.Show(this, L.Text("Core.WaitBeforeClosing"), "Penroam"); return; }
        _updateShutdownRequested = true;
        var canceledUpdateDownload = _updateDownloadCancellation is not null;
        _updateDownloadCancellation?.Cancel();
        ViewModel.IsBusy = true;
        ViewModel.SetOperation(updatePath is null ? "Core.SavingBeforeClosing" : "Core.SavingBeforeUpdating");
        try
        {
            if (updatePath is not null && _availableUpdate is { } update)
                await new UpdateInstallCoordinator(_updateInstaller).InstallAsync(update, updatePath, SaveBeforeExitAsync);
            else await SaveBeforeExitAsync();
            _workspaceTimer.Stop(); _backupTimer.Stop();
            _closing = true; _thumbnailTimer.Stop(); _pdfZoomTimer.Stop(); SystemEvents.PowerModeChanged -= PowerModeChanged;
            foreach (var cts in _loading.Values) cts.Cancel();
            ViewModel.Dispose(); _ = Dispatcher.BeginInvoke(Close);
        }
        catch (Exception ex)
        {
            _updateShutdownRequested = false;
            ViewModel.IsBusy = false;
            if (updatePath is not null)
            {
                if (ex is System.IO.InvalidDataException) _downloadedUpdatePath = null;
                UpdateNotice.ShowError(L.M("Core.UpdateStartFailed", ex.Message));
            }
            else
            {
                if (canceledUpdateDownload && _availableUpdate is { } available)
                {
                    if (_downloadedUpdatePath is not null) UpdateNotice.ShowReady(available.Version.ToString(3));
                    else UpdateNotice.ShowAvailable(available.Version.ToString(3), available.Notes);
                }
                MessageBox.Show(this, L.Text("Core.UnsavedDetails", ex.Message), L.Text("Core.UnsavedTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
    private async void WindowDeactivated(object? sender, EventArgs e)
    {
        if (!_ready || _closing) return;
        EndTemporaryPan(); ClearTouches(); CommitEditors();
        CaptureReadingPosition(); await SaveWorkspaceAsync();
        try { await ViewModel.Autosave.FlushAsync(); } catch { /* Visible save status retains the error and unsaved snapshots. */ }
    }

    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(() => { if (!_closing) { EndTemporaryPan(); ClearTouches(); CommitEditors(); ResetViewportInputStability(); _penInput.Reset(Environment.TickCount64); } });
    }

    private async void NewNoteClick(object sender, RoutedEventArgs e)
    {
        var dialog = new NotebookDialog(this, folder: ViewModel.Folder);
        if (dialog.ShowDialog() != true) return;
        CommitEditors(); await RunAsync(L.M("Core.Creating"), async () => { await ViewModel.CreateAsync(dialog.NotebookTitle, dialog.Folder, dialog.SelectedTemplate); await PrepareNotebookViewAsync(); });
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Document is null) return;
        var dialog = new InputDialog(this, L.Text("Core.RenameCategory"), (L.Text("Core.Name"), ViewModel.Title), (L.Text("Core.Category"), ViewModel.Folder));
        if (dialog.ShowDialog() != true) return;
        CommitEditors(); ViewModel.Rename(dialog.Values[0], dialog.Values[1]); SelectLibraryCurrent();
    }

    private async void DeleteNotebookClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy) return;
        var summary = (sender as FrameworkElement)?.DataContext as NotebookSummary;
        var id = summary?.Id ?? ViewModel.Document?.Id;
        var title = summary?.Title ?? ViewModel.Title;
        if (id is null) return;
        CloseSettingsPopups();
        if (MessageBox.Show(this,
            L.Text("Core.DeleteConfirm", title),
            L.Text("Core.DeleteNotebook"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunAsync(L.M("Core.Deleting"), async () =>
        {
            ClearTouches(); CommitEditors();
            var deleting = ViewModel.Document?.Id == id ? ViewModel.Document.Snapshot() : await ViewModel.Repository.LoadAsync(id);
            if (deleting is not null) await PreserveDeletedAsync(deleting, "Notebook deleted");
            await ViewModel.DeleteNotebookAsync(id);
            SelectLibraryCurrent();
            if (ViewModel.IsLibraryVisible)
            {
                _fitWidthActive = false;
                if (ChromeHidden) ExitWritingModes();
            }
        });
        if (ViewModel.IsLibraryVisible) HomeSearch.Focus();
    }
    private void DeleteNotebookFromCardClick(object sender, RoutedEventArgs e)
    {
        // A library menu must never fall back to the notebook retained in the editor.
        if (sender is FrameworkElement { DataContext: NotebookSummary }) DeleteNotebookClick(sender, e);
    }

    private async void NotebookSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || ViewModel.IsBusy || NotebookList.SelectedItem is not NotebookSummary summary || summary.Id == ViewModel.Document?.Id) return;
        await OpenNotebookAsync(summary.Id);
        SelectLibraryCurrent();
    }
    private async void OpenNotebookClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NotebookSummary summary }) await OpenNotebookAsync(summary.Id);
    }
    private async void OpenNotebookMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: NotebookSummary summary }) await OpenNotebookAsync(summary.Id);
    }
    private void ClearSearchClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Search = "";
        ViewModel.CategoryFilter = "";
        var searchBox = ViewModel.IsLibraryVisible ? HomeSearch : LibrarySearch;
        searchBox.Focus();
    }
    private async Task OpenNotebookAsync(string id)
    {
        await RunAsync(L.M("Core.Opening"), async () =>
        {
            CommitEditors(); ClearTouches(); CaptureReadingPosition(); await SaveWorkspaceAsync();
            await ViewModel.OpenAsync(id); await PrepareNotebookViewAsync();
        });
    }
    private async Task PrepareNotebookViewAsync(bool restoreReadingPosition = true)
    {
        _fitWidthActive = false;
        SelectLibraryCurrent(); ShowSidebarTab(false); ScrollToSelected();
        if (!restoreReadingPosition || !await RestoreReadingPositionAsync())
        {
            _restoringReadingPosition = true;
            try { await Dispatcher.InvokeAsync(FitPage, DispatcherPriority.Loaded); }
            finally { _restoringReadingPosition = false; }
        }
        PageList.Focus();
    }
    private void SelectLibraryCurrent() => NotebookList.SelectedItem = ViewModel.Notebooks.FirstOrDefault(n => n.Id == ViewModel.Document?.Id);

    private void ThumbnailSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SyncPageTemplate();
        UpdateTextToolbar();
        if (_ready && !_suppressPageSelection) ScrollToSelected();
    }
    private void DocumentScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, GetScroll())) return;
        _touchScrollPending = false;
        UpdateVisiblePageSelection();
        if (e.VerticalChange != 0) ShowPageIndicator();
    }
    private void UpdateVisiblePageSelection()
    {
        if (!_ready || ViewModel.IsLibraryVisible || AnyPenDown || ViewModel.IsBusy || _zoomNavigationActive || _suppressPageSelection || _pageSpreadsDirty) return;
        PageViewModel? visible = null; double largest = 0, selectedArea = 0;
        var viewport = PageViewportBounds();
        foreach (var host in _editors.Keys)
        {
            if (!host.IsLoaded || host.DataContext is not PageViewModel item) continue;
            var overlap = Rect.Intersect(viewport, new Rect(host.TranslatePoint(new Point(), Viewport), host.RenderSize));
            var area = overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
            if (ReferenceEquals(item, ViewModel.SelectedPage)) selectedArea = area;
            if (area > largest) { largest = area; visible = item; }
        }
        // Keep the active right (or smaller) page while its spread is visible,
        // but do not select an off-screen page merely because its Y overlaps.
        if (selectedArea > 0 && visible is not null && _spreadByPage.GetValueOrDefault(visible)?.Contains(ViewModel.SelectedPage) == true) return;
        if (visible is not null && visible != ViewModel.SelectedPage)
        {
            _suppressPageSelection = true;
            try { ViewModel.SelectedPage = visible; SyncPageTemplate(); UpdateTextToolbar(); }
            finally { _suppressPageSelection = false; }
        }
    }
    private void ScrollToSelected()
    {
        ClearTouches();
        if (AnyPenDown || ViewModel.SelectedPage is not { } page) return;
        var revision = BeginZoomNavigation();
        try
        {
            var revealed = ScrollPageIntoView(page);
            // Search/back navigation can restore a more precise anchor immediately
            // after this call. Do not later replace it with the whole row's bounds.
            CompleteZoomAfterLayout(revision, ViewModel.Document, null, revealed ? null : page);
        }
        catch { EndZoomNavigation(revision); throw; }
    }

    private void PageHostLoaded(object sender, RoutedEventArgs e) => AttachPage((Border)sender);
    private void PageHostDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var host = (Border)sender;
        DetachPage(host); if (host.IsLoaded) AttachPage(host);
    }
    private void PageHostUnloaded(object sender, RoutedEventArgs e) => DetachPage((Border)sender);

    private async void AttachPage(Border host)
    {
        if (host.DataContext is not PageViewModel item || _editors.ContainsKey(host)) return;
        var cts = new CancellationTokenSource(); _loading[host] = cts;
        var editor = new PageEditor(item.Page, id => ViewModel.Repository.GetAssetAsync(id));
        editor.InkCanvas.HoldToStraightenEnabled = HoldToStraightenToggle.IsChecked == true;
        editor.InkCanvas.EditingModeInverted = _eraserTool == InkTool.StrokeEraser ? InkCanvasEditingMode.EraseByStroke : InkCanvasEditingMode.EraseByPoint;
        editor.LayoutTransform = _editorScale;
        editor.HorizontalAlignment = HorizontalAlignment.Left; editor.VerticalAlignment = VerticalAlignment.Top;
        ConfigureEditor(editor);
        editor.ContentChanged += EditorChanged;
        editor.VisualContentChanged += EditorVisualChanged;
        editor.AssetLoadFailed += EditorAssetFailed;
        editor.PenContactChanged += EditorPenContactChanged;
        editor.TextSelectionChanged += TextSelectionChanged;
        editor.LassoRequested += EditorLassoRequested;
        editor.CropRequested += EditorCropRequested;
        _editors[host] = editor; host.Child = editor;
        host.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(PageHostGotKeyboardFocus), true);
        UpdateTextToolbar();
        try
        {
            if (item.Page.Pdf is not null)
            {
                var bitmap = await ViewModel.Pdf.RenderAsync(item.Page, Math.Min(2, ViewModel.Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX), cts.Token);
                if (!cts.IsCancellationRequested) editor.SetPdfBackground(bitmap);
            }
            if (!cts.IsCancellationRequested && item.Thumbnail is null) QueueThumbnail(editor);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!cts.IsCancellationRequested) ViewModel.SetStatus("Core.PageLoadFailed", ex.Message); }
    }

    private void DetachPage(Border host)
    {
        if (_loading.Remove(host, out var cts)) { cts.Cancel(); cts.Dispose(); }
        if (_editors.Remove(host, out var editor))
        {
            host.RemoveHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(PageHostGotKeyboardFocus));
            editor.CommitPendingEdits();
            editor.ContentChanged -= EditorChanged; editor.VisualContentChanged -= EditorVisualChanged; editor.AssetLoadFailed -= EditorAssetFailed; editor.PenContactChanged -= EditorPenContactChanged;
            editor.TextSelectionChanged -= TextSelectionChanged; editor.LassoRequested -= EditorLassoRequested; editor.CropRequested -= EditorCropRequested;
            _dirtyThumbnails.Remove(editor); host.Child = null;
            UpdateTextToolbar();
        }
    }
    private void EditorChanged(object? sender, EventArgs e)
    {
        if (sender is not PageEditor editor || ViewModel.Document?.Pages.Contains(editor.Page) != true) return;
        _penInput.DeferAfterEdit(Environment.TickCount64);
        InvalidateThumbnail(editor); ViewModel.Changed(); QueueThumbnail(editor);
        if (ReferenceEquals(editor, CurrentEditor)) UpdateTextToolbar();
    }
    private void EditorPenContactChanged(object? sender, EventArgs e)
    {
        if (sender is PageEditor { IsPenDown: true }) ClearTouches(true);
        else ResumeDeferredFitWidth();
    }
    private void EditorVisualChanged(object? sender, EventArgs e) { if (sender is PageEditor editor) { InvalidateThumbnail(editor); QueueThumbnail(editor); } }
    private void EditorAssetFailed(object? sender, string message) => ViewModel.SetStatus("Core.ImageLoadFailed", message);
    private void PageHostMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!PenInkCanvas.IsTouch(e.StylusDevice)) ActivatePage((Border)sender);
    }
    private void PageHostStylusDown(object sender, StylusDownEventArgs e)
    {
        if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus) ActivatePage((Border)sender);
    }
    private void ActivatePage(Border host)
    {
        if (host.DataContext is not PageViewModel item) return;
        var previous = _suppressPageSelection; _suppressPageSelection = true;
        try { ViewModel.SelectedPage = item; SyncPageTemplate(); }
        finally { _suppressPageSelection = previous; }
        UpdateTextToolbar();
        // InkCanvas takes focus itself. Focusing the ListBox here can bring its
        // selected item into view before the first stylus sample reaches the ink.
    }

    private void UpdateThumbnail(PageEditor editor)
    {
        var item = ViewModel.Pages.FirstOrDefault(p => ReferenceEquals(p.Page, editor.Page));
        if (item is not null && editor.IsLoaded && !editor.IsInputActive) item.Thumbnail = editor.CreateThumbnailBitmap();
    }
    private async Task RefreshVisiblePdfsAsync()
    {
        var zoom = ViewModel.Zoom;
        foreach (var pair in _editors.ToArray())
        {
            if (DeferViewportBackgroundWork) { _pdfZoomTimer.Start(); return; }
            if (_closing || pair.Value.Page.Pdf is null || !_loading.TryGetValue(pair.Key, out var cts)) continue;
            try
            {
                var bitmap = await ViewModel.Pdf.RenderAsync(pair.Value.Page, zoom * VisualTreeHelper.GetDpi(this).DpiScaleX, cts.Token);
                if (DeferViewportBackgroundWork) { _pdfZoomTimer.Start(); return; }
                if (!cts.IsCancellationRequested && zoom == ViewModel.Zoom && _editors.TryGetValue(pair.Key, out var current) && ReferenceEquals(current, pair.Value)) current.SetPdfBackground(bitmap);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!_closing) ViewModel.SetStatus("Core.PdfPreviewFailed", ex.Message); }
        }
    }

    private PageEditor? CurrentEditor => _editors.Values.FirstOrDefault(e => ReferenceEquals(e.Page, ViewModel.SelectedPage?.Page));
    private void ToolClick(object sender, RoutedEventArgs e)
    {
        var tool = Enum.Parse<InkTool>((string)((Button)sender).Tag);
        SetTool(tool == InkTool.PointEraser ? _eraserTool : tool);
    }
    private void EraserToolClick(object sender, RoutedEventArgs e)
    {
        bool close = (_tool is InkTool.PointEraser or InkTool.StrokeEraser) &&
                     (EraserSettingsPopup.IsOpen || _eraserPopupDismissedOnButton);
        SetTool(_eraserTool);
        _eraserPopupDismissedOnButton = false;
        PlaceWritingPopup(EraserSettingsPopup, (Button)sender);
        EraserSettingsPopup.IsOpen = !close;
    }
    private void EraserPopupClosed(object? sender, EventArgs e)
    {
        // StaysOpen=False dismisses a popup before its trigger receives Click.
        // Remember that dismissal for this press so re-clicking closes it.
        var stylus = Stylus.CurrentStylusDevice;
        var trigger = EraserSettingsPopup.PlacementTarget as Button ?? EraserButton;
        var pointer = stylus is { InAir: false } ? stylus.GetPosition(trigger) : Mouse.GetPosition(trigger);
        _eraserPopupDismissedOnButton = (Mouse.LeftButton == MouseButtonState.Pressed || stylus is { InAir: false }) &&
            new Rect(trigger.RenderSize).Contains(pointer);
    }
    private void EraserPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.None)
        {
            SetTool(_eraserTool); PageList.Focus(); e.Handled = true; return;
        }
        if (e.Key != Key.Escape) return;
        CloseSettingsPopups(); PageList.Focus(); e.Handled = true;
    }
    private void CloseSettingsPopups()
    {
        PenSettingsPopup.IsOpen = false;
        PaperSettingsPopup.IsOpen = false;
        EraserSettingsPopup.IsOpen = false;
        ShapeSettingsPopup.IsOpen = false;
        _eraserPopupDismissedOnButton = false;
    }
    private void EraserMenuClick(object sender, RoutedEventArgs e) => SetTool(Enum.Parse<InkTool>((string)((MenuItem)sender).Tag));
    private void EraserOptionClick(object sender, RoutedEventArgs e)
    {
        SetTool(Enum.Parse<InkTool>((string)((Button)sender).Tag));
    }
    private void PenSettingsClick(object sender, RoutedEventArgs e)
    {
        bool open = !PenSettingsPopup.IsOpen;
        CommitEditors(); CloseSettingsPopups();
        PlaceWritingPopup(PenSettingsPopup, (Button)sender);
        PenSettingsPopup.IsOpen = open; UpdateTool();
    }
    private void PlaceWritingPopup(Popup popup, Button trigger)
    {
        popup.PlacementTarget = ChromeHidden ? FloatingToolAnchor(trigger) : trigger;
        popup.Placement = ChromeHidden ? FocusPopupPlacement : PlacementMode.Bottom;
        popup.HorizontalOffset = ChromeHidden ? FocusPopupPlacement switch { PlacementMode.Left => -12, PlacementMode.Right => 12, _ => 0 } : 0;
        popup.VerticalOffset = ChromeHidden ? FocusPopupPlacement switch { PlacementMode.Top => -12, PlacementMode.Bottom => 12, _ => 0 } : 10;
    }
    private void PageSettingsClick(object sender, RoutedEventArgs e)
    {
        if (CapturePageActionTarget(sender) is { } target) ShowPageSettings(target);
    }
    private void ShowPageSettings(PageActionTarget target)
    {
        if (ActivatePageAction(target)) ShowPaperPicker(false);
    }
    private void SetTool(InkTool tool)
    {
        _textPanelOverride = null;
        if (tool != InkTool.Hand) CancelPanForToolChange();
        CommitEditors(); CloseSettingsPopups();
        RememberWorkingPreset();
        if (tool is InkTool.Pen or InkTool.Highlighter && tool != _workingPreset.Tool)
        {
            var remembered = _recentWritingPresets.TryGetValue(tool, out var recent) && _preferences.Presets.Any(p => p.Id == recent.Id && p.Tool == tool)
                ? recent : _preferences.Presets.FirstOrDefault(p => p.Tool == tool);
            if (remembered is not null) { ApplyPreset(remembered); return; }
            _workingPreset = _workingPreset.Snapshot(); _workingPreset.Tool = tool;
            _workingPreset.Opacity = tool == InkTool.Highlighter ? .5 : 1;
            _workingPreset.PressureSensitivity = tool == InkTool.Pen;
            _width = tool == InkTool.Highlighter ? 11.34 : 1.7;
        }
        if (_tool == InkTool.Pen) _penColor = _color;
        if (_tool == InkTool.Highlighter) _highlighterColor = _color;
        _tool = tool;
        if (tool == InkTool.Pen) _color = _penColor;
        if (tool == InkTool.Highlighter) _color = _highlighterColor;
        if (tool is InkTool.PointEraser or InkTool.StrokeEraser) _eraserTool = tool;
        UpdateTool();
        RefreshPresetToolbar(); QueuePreferencesSave();
    }
    private double EffectiveWidth() => _width;
    private void HoldToStraightenChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        CommitEditors();
        foreach (var editor in _editors.Values) editor.InkCanvas.HoldToStraightenEnabled = HoldToStraightenToggle.IsChecked == true;
        QueuePreferencesSave();
    }
    private void UpdateTool()
    {
        if (PenButton is null) return;
        if (FloatingToolsVisible && FocusOverflowTools().Any(tool => tool.Visibility == Visibility.Collapsed)) ArrangeFocusToolbar();
        foreach (var button in Descendants<Button>(WritingTools).Concat(Descendants<Button>(FocusWritingTools)))
        {
            if (button.Tag is string tag && Enum.TryParse<InkTool>(tag, out var tool))
            {
                bool selected = tool == _tool || tool == InkTool.PointEraser && _tool == InkTool.StrokeEraser;
                // The active tool is a solid accent tile so it reads at a glance without labels.
                button.Background = selected ? (Brush)FindResource("Accent") : Brushes.Transparent;
                button.Foreground = selected ? Brushes.White : (Brush)FindResource("Ink");
                button.BorderBrush = Brushes.Transparent;
                button.BorderThickness = new Thickness(1);
            }
        }
        // A Popup has its own visual tree; update its swatches explicitly.
        foreach (var button in ColorPalette.Children.OfType<Button>())
        {
            bool selected = (Color)ColorConverter.ConvertFromString((string)button.Tag) == _color;
            button.BorderThickness = new Thickness(selected ? 2 : 0); button.BorderBrush = (Brush)FindResource("Accent");
        }
        RefreshColorRows();
        CurrentColor.Fill = new SolidColorBrush(_color);
        CurrentWidth.Text = (_width * 25.4 / 96).ToString("0.##", CultureInfo.InvariantCulture);
        SyncStrokeWidthPreview();
        foreach (var option in new[] { PointEraseOption, StrokeEraseOption })
        {
            bool selected = Enum.Parse<InkTool>((string)option.Tag) == _eraserTool;
            option.Background = selected ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            option.Foreground = selected ? (Brush)FindResource("Accent") : (Brush)FindResource("Ink");
            option.BorderBrush = selected ? (Brush)FindResource("Accent") : (Brush)FindResource("StrongStroke");
            option.BorderThickness = new Thickness(1);
        }
        UpdateLocalizedToolLabels();
        foreach (var editor in _editors.Values)
        {
            ConfigureEditor(editor);
        }

        UpdateTextToolbar();
    }
    private void ColorClick(object sender, RoutedEventArgs e)
    {
        _color = (Color)ColorConverter.ConvertFromString((string)((Button)sender).Tag);
        if (_tool is InkTool.Lasso or InkTool.Text or InkTool.Select) CurrentEditor?.ApplyColorToSelection(_color);
        UpdateTool();
    }
    private void CustomColorClick(object sender, RoutedEventArgs e)
    {
        CloseSettingsPopups();
        var dialog = new ColorPickerDialog(this, _color, L.Text("Core.InkColor"));
        if (dialog.ShowDialog() != true) return;
        _color = dialog.SelectedColor;
        if (_tool is InkTool.Lasso or InkTool.Text or InkTool.Select) CurrentEditor?.ApplyColorToSelection(_color);
        RememberCustomColor(_color);
        RememberWorkingPreset(); UpdateTool();
    }
    private void WidthChanged(object? sender, EventArgs e)
    {
        if (_syncingPreferences || WidthPicker is null) return;
        _width = WidthPicker.StrokeWidth;
        // Only preview changes while dragging. A selected stroke changes once
        // at release, so one slider gesture remains one notebook undo step.
        CurrentWidth.Text = (_width * 25.4 / 96).ToString("0.##", CultureInfo.InvariantCulture);
        if (_ready) foreach (var editor in _editors.Values) ConfigureEditor(editor);
    }
    private void WidthCommitted(object? sender, EventArgs e)
    {
        if (_syncingPreferences || !_ready) return;
        if (_tool == InkTool.Lasso) CurrentEditor?.ApplyWidthToSelection(_width);
        RememberWorkingPreset(); UpdateTool();
    }
    private void SyncStrokeWidthPreview()
    {
        if (WidthPicker is null) return;
        // Do not reset a pending drag's commit marker while refreshing color.
        if (WidthPicker.StrokeWidth != _width) WidthPicker.StrokeWidth = _width;
        WidthPicker.ConfigurePreview(_color, (_tool is InkTool.Pen or InkTool.Highlighter ? _tool : _workingPreset.Tool) == InkTool.Highlighter,
            _workingPreset.Opacity, _workingPreset.PressureSensitivity, _workingPreset.Smoothing);
    }
    private void PenSettingsClosed(object? sender, EventArgs e) => WidthPicker?.CommitPendingWidth();
    private void UndoClick(object sender, RoutedEventArgs e) { CommitEditors(); ViewModel.Undo(); }
    private void RedoClick(object sender, RoutedEventArgs e) { CommitEditors(); ViewModel.Redo(); }
    private void AddPageClick(object sender, RoutedEventArgs e) => ShowPaperPicker(true);
    private void DuplicatePageClick(object sender, RoutedEventArgs e) => RunPageAction(sender, ViewModel.DuplicatePage);
    private void MovePageUpClick(object sender, RoutedEventArgs e) => RunPageAction(sender, () => ViewModel.MovePage(-1));
    private void MovePageDownClick(object sender, RoutedEventArgs e) => RunPageAction(sender, () => ViewModel.MovePage(1));
    private void DeletePageClick(object sender, RoutedEventArgs e)
    {
        if (CapturePageActionTarget(sender) is { } target) DeletePage(target);
    }
    private async void DeletePage(PageActionTarget target)
    {
        if (!ActivatePageAction(target)) return;
        await RunAsync(L.M("Core.RecoveryCopy"), async () =>
        {
            await PreserveDeletedAsync(target.Document, "Page deleted");
            if (ReferenceEquals(ViewModel.Document, target.Document) && ViewModel.SelectedPage?.Page.Id == target.PageId)
            { ViewModel.DeletePage(); ScrollToSelected(); }
        });
    }
    private void SyncPageTemplate()
    {
        if (TemplatePicker is null) return;
        if (!PaperSettingsPopup.IsOpen) TemplatePicker.SelectedTemplate = ViewModel.SelectedPage?.Page.Template ?? PaperTemplate.Ruled;
    }
    private void ShowPaperPicker(bool addingPage)
    {
        if (ViewModel.Document is null) return;
        CommitEditors(); CloseSettingsPopups(); _addingPage = addingPage;
        _paperActionTarget = !addingPage && ViewModel.SelectedPage is { } page
            ? new PageActionTarget(ViewModel.Document, page.Page.SectionId, page.Page.Id) : null;
        TemplatePicker.SelectedTemplate = ViewModel.SelectedPage?.Page.Pdf is null ? ViewModel.SelectedPage?.Page.Template ?? PaperTemplate.Ruled : PaperTemplate.Ruled;
        TemplatePicker.IsEnabled = addingPage || ViewModel.SelectedPage?.Page.Pdf is null;
        ApplyPaperButton.IsEnabled = TemplatePicker.IsEnabled;
        // New pages continue the current paper; PDF pages offer ordinary paper for the new page.
        var current = ViewModel.SelectedPage?.Page;
        var setup = current is { Pdf: null } ? PaperSetup.From(current) : PaperSetup.From(new NotePage());
        PaperOptions.Load(setup, addingPage || current is not null && PaperSizes.CanResize(current));
        PaperOptions.IsEnabled = TemplatePicker.IsEnabled;
        ApplyPaperToSectionToggle.IsChecked = false;
        ApplyPaperToSectionToggle.Visibility = addingPage ? Visibility.Collapsed : Visibility.Visible;
        ApplyPaperToSectionToggle.IsEnabled = TemplatePicker.IsEnabled;
        SyncPaperPreviewStyle();
        PaperPickerTitle.Text = addingPage ? L.Text("Core.AddPageTitle") : L.Text("Core.ChoosePaper");
        PaperPickerHint.Text = addingPage ? L.Text("Core.AddPaperHint") : TemplatePicker.IsEnabled ? L.Text("Core.ChangePaperHint") : L.Text("Core.PdfPaperHint");
        ApplyPaperButton.Content = addingPage ? L.Text("Core.AddPage") : L.Text("Core.ApplyPaper");
        var thumbnailsVisible = Sidebar.Visibility == Visibility.Visible && PagesPanel.Visibility == Visibility.Visible;
        PaperSettingsPopup.PlacementTarget = ChromeHidden ? FloatingToolAnchor(addingPage ? FocusAddPageButton : FocusPenSettingsButton)
            : thumbnailsVisible ? ThumbnailList : PenSettingsButton;
        PaperSettingsPopup.Placement = ChromeHidden ? FocusPopupPlacement
            : thumbnailsVisible ? PlacementMode.Right : PlacementMode.Bottom;
        Dispatcher.BeginInvoke(() => PaperSettingsPopup.IsOpen = true, DispatcherPriority.Input);
    }
    private void CancelPaperClick(object sender, RoutedEventArgs e) => CloseSettingsPopups();
    private void ApplyPaperClick(object sender, RoutedEventArgs e)
    {
        if (!TemplatePicker.IsEnabled) return;
        var setup = PaperOptions.Setup(TemplatePicker.SelectedTemplate);
        var wholeSection = ApplyPaperToSectionToggle.IsChecked == true;
        CloseSettingsPopups();
        CommitEditors();
        if (_addingPage) { ViewModel.AddPage(setup); ScrollToSelected(); }
        else if (_paperActionTarget is { } target && ActivatePageAction(target)) ViewModel.ApplyPaper(setup, wholeSection);
    }
    private void SyncPaperPreviewStyle()
    {
        var setup = PaperOptions.Setup(TemplatePicker.SelectedTemplate);
        TemplatePicker.SetPreviewStyle(new PaperStyle(PageAppearance.ParsePaperColor(setup.StoredColor), setup.Spacing, 0));
    }

    private CancellationTokenSource? _documentImportCancellation;
    private async void ImportDocumentClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = DocumentImportService.FileFilter, Title = L.Text("Core.ImportTitle") };
        if (dialog.ShowDialog(this) != true) return;
        CommitEditors();
        var isPdf = Path.GetExtension(dialog.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        using var cancellation = new CancellationTokenSource();
        _documentImportCancellation = cancellation;
        CancelDocumentImportButton.Visibility = Visibility.Visible;
        CancelDocumentImportButton.IsEnabled = true;
        try
        {
            await RunAsync(isPdf ? L.M("Core.ImportPdf") : L.M("Core.ConvertingDocument"), async () =>
            {
                var pages = await ViewModel.Documents.ImportAsync(dialog.FileName, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                // Once pages are accepted, finish the save instead of reporting
                // a canceled operation that actually changed the notebook.
                _documentImportCancellation = null;
                CancelDocumentImportButton.Visibility = Visibility.Collapsed;
                ViewModel.AppendPages(pages); ScrollToSelected(); await ViewModel.Autosave.FlushAsync();
            });
        }
        finally { _documentImportCancellation = null; CancelDocumentImportButton.Visibility = Visibility.Collapsed; }
    }
    private void CancelDocumentImportClick(object sender, RoutedEventArgs e)
    {
        if (_documentImportCancellation is null) return;
        CancelDocumentImportButton.IsEnabled = false;
        ViewModel.SetOperation("Core.CancelingImport");
        _documentImportCancellation.Cancel();
    }
    private async void ExportPdfClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Document is null) return;
        CommitEditors();
        var snapshot = ViewModel.CreateSelectedSectionExportSnapshot();
        if (snapshot is null) return;
        if (snapshot.Pages.Count == 0)
        {
            MessageBox.Show(this, L.Text("Core.EmptySectionExport"),
                L.Text("Core.ExportSection"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = L.Text("Core.PdfFilter"),
            FileName = SafeFileName(snapshot.Title) + ".pdf",
            Title = L.Text("Core.ExportSectionTitle")
        };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync(L.M("Core.ExportingSection"), async () => { await ViewModel.Pdf.ExportAsync(dialog.FileName, snapshot); ViewModel.SetStatus("Core.SectionExported", Path.GetFileName(dialog.FileName)); });
    }
    private async void ImageClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.Text("Core.ImageFilter"), Title = L.Text("Core.InsertImage") };
        if (dialog.ShowDialog(this) != true) return;
        await RunAsync(L.M("Core.InsertingImage"), async () => { await InsertImageAsync(await AttachmentLimits.ReadAllBytesAsync(dialog.FileName), Path.GetFileName(dialog.FileName), Path.GetExtension(dialog.FileName).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg"); });
    }
    private Task InsertImageAsync(byte[] bytes, string name, string contentType) => InsertImageAtAsync(bytes, name, contentType, null);
    /// <summary>Inserts an image; a drop point centers it there, otherwise it appears near the visible top-left.</summary>
    private async Task InsertImageAtAsync(byte[] bytes, string name, string contentType, Point? center)
    {
        if (ViewModel.SelectedPage is null) return;
        CommitEditors();
        var prepared = await ImageImportPreparation.PrepareAsync(bytes);
        var asset = await ViewModel.Repository.PutAssetAsync(name, contentType, bytes);
        var page = ViewModel.SelectedPage.Page; var width = Math.Min(Math.Max(1, page.Width - Math.Min(96, page.Width / 2)), prepared.PixelWidth * .75); var height = width * prepared.PixelHeight / prepared.PixelWidth;
        var availableHeight = Math.Max(1, page.Height - Math.Min(96, page.Height / 2));
        if (height > availableHeight) { width *= availableHeight / height; height = availableHeight; }
        var position = center is { } point ? new Point(point.X - width / 2, point.Y - height / 2) : GetPastePosition(page);
        var image = new NoteImage { AssetId = asset.Id, X = Math.Clamp(position.X, 0, Math.Max(0, page.Width - width)), Y = Math.Clamp(position.Y, 0, Math.Max(0, page.Height - height)), Width = width, Height = height };
        var editor = CurrentEditor;
        if (editor is not null) editor.AddImage(image, prepared.Preview); else { page.Images.Add(image); ViewModel.Changed(true); }
        SetTool(InkTool.Select);
    }
    private async Task PasteImageAsync()
    {
        if (!Clipboard.ContainsImage()) return;
        var bitmap = Clipboard.GetImage(); if (bitmap is null) return;
        ImageImportPreparation.ValidateDimensions(bitmap.PixelWidth, bitmap.PixelHeight);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var stream = new MemoryStream(); encoder.Save(stream);
        await RunAsync(L.M("Core.PastingImage"), () => InsertImageAsync(stream.ToArray(), "Screenshot.png", "image/png"));
    }
    private async void BackupNoteClick(object sender, RoutedEventArgs e) => await BackupAsync(false);
    private async void BackupAllClick(object sender, RoutedEventArgs e) => await BackupAsync(true);
    private async Task BackupAsync(bool all) => await BackupWithProgressAsync(all);
    private async void RestoreClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.Text("Core.BackupFilter"), Title = L.Text("Core.RestoreCopies") };
        if (dialog.ShowDialog(this) != true) return;
        CommitEditors(); await RunAsync(L.M("Core.Restoring"), async () =>
        {
            await ViewModel.Autosave.FlushAsync(); var docs = await ViewModel.Backup.ImportAsync(dialog.FileName);
            foreach (var doc in docs) await ViewModel.Repository.SaveAsync(doc);
            await ViewModel.RefreshLibraryAsync();
            if (!ViewModel.IsLibraryVisible && docs.Count > 0) { await ViewModel.OpenAsync(docs[0].Id); await PrepareNotebookViewAsync(); }
            SelectLibraryCurrent();
            ViewModel.SetStatus("Core.Restored", docs.Count);
        });
    }
    private async void RetrySaveClick(object sender, RoutedEventArgs e) => await RunAsync(L.M("Core.RetryingSave"), async () => { await ViewModel.Autosave.RetryAsync(); await SavePreferencesAsync(true); });
    private void MoreClick(object sender, RoutedEventArgs e) { var button = (Button)sender; button.ContextMenu.PlacementTarget = button; button.ContextMenu.Placement = PlacementMode.Bottom; button.ContextMenu.IsOpen = true; }
    private void HelpClick(object sender, RoutedEventArgs e) => ShowCommandsClick(sender, e);

    private void SidebarTabClick(object sender, RoutedEventArgs e) => ShowSidebarTab((string)((Button)sender).Tag == "Notebooks");
    private async void ShowNotebooksClick(object sender, RoutedEventArgs e)
    {
        await RunAsync(L.M("Core.ReturningHome"), async () =>
        {
            ClearTouches(); CommitEditors(); CaptureReadingPosition(); await SaveWorkspaceAsync();
            await ViewModel.ReturnToLibraryAsync();
            _fitWidthActive = false;
            if (ChromeHidden) ExitWritingModes();
        });
        if (ViewModel.IsLibraryVisible) HomeSearch.Focus();
    }
    private void ShowPagesClick(object sender, RoutedEventArgs e) => ShowSidebarTab(false);
    private void ShowSidebarTab(bool notebooks)
    {
        if (ChromeHidden) ExitWritingModes();
        Sidebar.Visibility = Visibility.Visible; SidebarColumn.Width = new GridLength(224);
        PagesPanel.Visibility = notebooks ? Visibility.Collapsed : Visibility.Visible;
        NotebooksPanel.Visibility = notebooks ? Visibility.Visible : Visibility.Collapsed;
        PagesTab.Background = notebooks ? Brushes.Transparent : Brushes.White;
        NotebooksTab.Background = notebooks ? Brushes.White : Brushes.Transparent;
        PagesTab.Foreground = notebooks ? (Brush)FindResource("MutedInk") : (Brush)FindResource("Ink");
        NotebooksTab.Foreground = notebooks ? (Brush)FindResource("Ink") : (Brush)FindResource("MutedInk");
        CloseSettingsPopups();
    }
    private void ToggleSidebarClick(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void ToggleSidebar() { if (ChromeHidden) { ExitWritingModes(); Sidebar.Visibility = Visibility.Visible; SidebarColumn.Width = new GridLength(224); return; } bool show = Sidebar.Visibility != Visibility.Visible; Sidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed; SidebarColumn.Width = new GridLength(show ? 224 : 0); CloseSettingsPopups(); }
    private void FocusClick(object sender, RoutedEventArgs e) => ToggleFocus();
    private void ZoomInClick(object sender, RoutedEventArgs e) => ZoomSmoothly(ViewModel.Zoom * 1.15, new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2));
    private void ZoomOutClick(object sender, RoutedEventArgs e) => ZoomSmoothly(ViewModel.Zoom / 1.15, new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2));
    private void FitWidthClick(object sender, RoutedEventArgs e) { ClearTouches(); FitWidth(); }
    private void FitWidth() => FitWidthAround(null);
    /// <summary>With an <paramref name="anchor"/> (a double-tap), ease to the new scale around that viewport point.</summary>
    private void FitWidthAround(Point? anchor)
    {
        if (_workspace.LockZoom && !_restoringReadingPosition) { ViewModel.SetStatus("Core.ZoomLocked"); return; }
        if (ViewModel.IsLibraryVisible || AnyPenDown || ViewModel.SelectedPage is not { } target || Viewport.ActualWidth < 100 || SpreadForPage(target) is not { } spread) return;
        var zoom = PageSpreadGeometry.FitWidthZoom(spread, FitWidthAvailableWidth());
        if (anchor is { } point) ZoomSmoothly(zoom, point);
        else ChangeZoom(zoom, new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2));
        MarkFitWidthActive();
        var revision = _zoomNavigationRevision;
        var contactRevision = _viewportContactRevision;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_fitWidthActive || ViewModel.IsLibraryVisible || !ReferenceEquals(target, ViewModel.SelectedPage)) return;
            if (AnyPenDown || contactRevision != _viewportContactRevision) { ScheduleFitWidth(); return; }
            if (revision != _zoomNavigationRevision) return;
            var scroll = GetScroll();
            if (scroll is not null)
            {
                scroll.ScrollToHorizontalOffset(Math.Max(0, (scroll.ExtentWidth - scroll.ViewportWidth) / 2));
                PageList.UpdateLayout();
                // At the minimum zoom an oversized spread still scrolls; keep
                // its active child reachable rather than centering on the gap.
                if (PageSpreadGeometry.Measure(spread, ViewModel.Zoom).Width > scroll.ViewportWidth) RevealPageHorizontally(target);
            }
        }));
    }
    private void ScheduleFitWidth()
    {
        if (!_fitWidthActive || _fitWidthPending) return;
        _fitWidthPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            _fitWidthPending = false;
            if (!_fitWidthActive || _closing) return;
            _fitWidthDeferred = AnyPenDown || _touchNavigation.Count > 0 || _touchNavigation.IsInertiaActive;
            if (!_fitWidthDeferred) FitWidth();
        }));
    }
    private void ResumeDeferredFitWidth()
    {
        if (_fitWidthDeferred) ScheduleFitWidth();
    }
    private void ClearFitWidth()
    {
        _fitWidthActive = _fitWidthDeferred = false;
        FitWidthButton.Foreground = (Brush)FindResource("MutedInk");
    }
    private void FitPageClick(object sender, RoutedEventArgs e) => FitPage();
    private void ActualSizeClick(object sender, RoutedEventArgs e) => ZoomSmoothly(1, new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2));
    private void FitPage()
    {
        if (_workspace.LockZoom && !_restoringReadingPosition) { ViewModel.SetStatus("Core.ZoomLocked"); return; }
        ClearTouches();
        if (AnyPenDown || ViewModel.SelectedPage is not { } target || Viewport.ActualWidth < 100 || Viewport.ActualHeight < 140 || SpreadForPage(target) is not { } spread) return;
        ClearFitWidth();
        var revision = BeginZoomNavigation();
        var document = ViewModel.Document;
        try
        {
            ViewModel.Zoom = PageSpreadGeometry.FitPageZoom(spread, Viewport.ActualWidth - 90, Viewport.ActualHeight - 106);
            PageList.UpdateLayout();
            // Keep the original target until recycling and BringIntoView finish.
            // ScrollChanged must not replace it with a transient visible neighbour.
            ScrollPageIntoView(target);
            PageList.UpdateLayout();
            CompleteZoomAfterLayout(revision, document, null, target);
        }
        catch { EndZoomNavigation(revision); throw; }
    }
    /// <summary>
    /// Zoom so the paper point under <paramref name="anchor"/> ends under <paramref name="destination"/>
    /// (the same place by default). A destination also applies when the zoom itself is unchanged.
    /// </summary>
    private void ChangeZoom(double zoom, Point anchor, Point? destination = null)
    {
        if (_workspace.LockZoom && !_restoringReadingPosition) return;
        if (!double.IsFinite(zoom)) return;
        var unchanged = Math.Abs(Math.Clamp(zoom, .25, 4) - ViewModel.Zoom) < .000001;
        if (unchanged && destination is null) return;
        if (!_applyingTouchFrame && !_committingGesture) ClearTouches();
        if (AnyPenDown) return;
        ClearFitWidth();
        var paperAnchor = CapturePageZoomAnchor(anchor);
        if (destination is { } target && paperAnchor is not null)
            paperAnchor = paperAnchor with { ViewportPoint = paperAnchor.ViewportPoint + (target - anchor) };
        var revision = BeginZoomNavigation();
        var document = ViewModel.Document;
        try
        {
            ViewModel.Zoom = zoom;
            PageList.UpdateLayout();
            var restored = paperAnchor is null || RestorePageZoomAnchor(paperAnchor);
            // Once restored synchronously, do not reposition later: a touch-move
            // handler can still add its pan delta after ChangeZoom returns.
            CompleteZoomAfterLayout(revision, document, restored ? null : paperAnchor, null);
        }
        catch { EndZoomNavigation(revision); throw; }
    }

    private int BeginZoomNavigation()
    {
        _zoomNavigationActive = true;
        return ++_zoomNavigationRevision;
    }

    private PageZoomAnchor? CapturePageZoomAnchor(Point anchor)
    {
        PageZoomAnchor? nearest = null;
        PageZoomAnchor? visibleFallback = null;
        double nearestDistance = double.PositiveInfinity;
        var viewportBounds = new Rect(0, 0, Viewport.ActualWidth, Viewport.ActualHeight);
        foreach (var host in _editors.Keys)
        {
            if (!host.IsLoaded || host.ActualWidth <= 0 || host.ActualHeight <= 0 || host.DataContext is not PageViewModel item || !ViewModel.Pages.Contains(item)) continue;
            var origin = host.TranslatePoint(new Point(), Viewport);
            var bounds = new Rect(origin, host.RenderSize);
            // If the pointer is in a gutter, preserve the nearest paper edge and
            // the existing gutter distance; page labels/gaps remain fixed DIP.
            var paperPoint = new Point(Math.Clamp(anchor.X, bounds.Left, bounds.Right), Math.Clamp(anchor.Y, bounds.Top, bounds.Bottom));
            var candidate = new PageZoomAnchor(item,
                new Point((paperPoint.X - origin.X) * item.Page.Width / host.ActualWidth,
                          (paperPoint.Y - origin.Y) * item.Page.Height / host.ActualHeight), paperPoint);
            if (bounds.IntersectsWith(viewportBounds)) visibleFallback ??= candidate;
            var distance = (paperPoint - anchor).LengthSquared;
            if (distance < nearestDistance) { nearestDistance = distance; nearest = candidate; }
        }
        return nearest ?? visibleFallback;
    }

    private bool RestorePageZoomAnchor(PageZoomAnchor anchor)
    {
        if (AnyPenDown || !ViewModel.Pages.Contains(anchor.Page)) return false;
        Border? FindHost() => _editors.Keys.FirstOrDefault(h => h.IsLoaded && ReferenceEquals(h.DataContext, anchor.Page) && h.ActualWidth > 0 && h.ActualHeight > 0);
        var host = FindHost();
        if (host is null)
        {
            // A large zoom can recycle the anchor's container. Realize that exact
            // page, rather than using SelectedPage or an estimated item height.
            ScrollPageIntoView(anchor.Page, false);
            PageList.UpdateLayout();
            host = FindHost();
        }
        var scroll = GetScroll();
        if (host is null || scroll is null) return false;
        // A second pass reconciles extent estimates after the virtualizing panel
        // realizes the destination. Both passes complete before touch panning.
        for (int pass = 0; pass < 2; pass++)
        {
            host = FindHost();
            if (host is null) return false;
            var actual = host.TranslatePoint(new Point(anchor.PagePoint.X * host.ActualWidth / anchor.Page.Page.Width,
                                                       anchor.PagePoint.Y * host.ActualHeight / anchor.Page.Page.Height), Viewport);
            // These coordinates include fixed padding, labels and centered-page
            // offsets, which cannot be obtained by scaling the total scroll offset.
            if (anchor.RestoreHorizontal) scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + actual.X - anchor.ViewportPoint.X);
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + actual.Y - anchor.ViewportPoint.Y);
            PageList.UpdateLayout();
        }
        return true;
    }

    private void CompleteZoomAfterLayout(int revision, NotebookDocument? document, PageZoomAnchor? anchor, PageViewModel? fitTarget)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (revision != _zoomNavigationRevision) return;
            if (_closing || AnyPenDown || !ReferenceEquals(document, ViewModel.Document) ||
                (fitTarget is not null && !ReferenceEquals(ViewModel.SelectedPage, fitTarget)))
            { EndZoomNavigation(revision); return; }
            try
            {
                // ScrollIntoView may itself enqueue a Loaded-priority operation.
                // Reconcile once its generated container and extent are available.
                if (fitTarget is not null)
                {
                    ScrollPageIntoView(fitTarget);
                    PageList.UpdateLayout();
                }
                else if (anchor is not null) RestorePageZoomAnchor(anchor);
            }
            finally
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    EndZoomNavigation(revision);
                    if (fitTarget is null && revision == _zoomNavigationRevision) UpdateVisiblePageSelection();
                }));
            }
        }));
    }

    private void EndZoomNavigation(int revision)
    {
        if (revision == _zoomNavigationRevision) _zoomNavigationActive = false;
    }
    private ScrollViewer? GetScroll() => _scroll ??= Descendants<ScrollViewer>(PageList).FirstOrDefault();
    private void ViewportMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ClearTouches();
        if (AnyPenDown) { e.Handled = true; return; }
        // A precision touchpad pinch arrives as many small Ctrl+wheel deltas; scale by
        // the delta so a pinch and a wheel notch (120) zoom at a comparable pace.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ZoomSmoothly(ViewModel.Zoom * Math.Pow(1.1, Math.Clamp(e.Delta / 120.0, -4, 4)), e.GetPosition(Viewport));
            e.Handled = true;
        }
    }

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _documentImportCancellation is not null)
        { CancelDocumentImportClick(sender, e); e.Handled = true; return; }
        if (!_ready || ViewModel.IsBusy) return;
        if (e.Key == Key.Escape && CurrentEditor?.CancelSelectionDrag() == true)
        { e.Handled = true; return; }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.P)
        { ShowCommandsClick(this, new()); e.Handled = true; return; }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        { SearchContentsClick(this, new()); e.Handled = true; return; }
        if (FeatureMenu.IsKeyboardFocusWithin || Keyboard.FocusedElement is MenuItem) return;
        ClearTouches();
        // Library search keeps its text shortcuts; editor commands cannot act
        // on the notebook retained in memory while the home screen is visible.
        if (ViewModel.IsLibraryVisible)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            { HomeSearch.Focus(); HomeSearch.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && HomeSearch.IsKeyboardFocusWithin && ViewModel.HasSearch)
            { ClearSearchClick(sender, e); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Escape && LibrarySearch.IsKeyboardFocusWithin && ViewModel.HasSearch)
        { ClearSearchClick(sender, e); e.Handled = true; return; }
        if (e.Key == Key.Escape && (PenSettingsPopup.IsOpen || PaperSettingsPopup.IsOpen || EraserSettingsPopup.IsOpen)) { CloseSettingsPopups(); e.Handled = true; return; }
        if (e.Key == Key.F9) { ToggleSidebar(); e.Handled = true; return; }
        if ((e.Key == Key.F10 || e.Key == Key.System && e.SystemKey == Key.F10) && Keyboard.Modifiers == ModifierKeys.None)
        { TogglePaperOnly(); e.Handled = true; return; }
        if (e.Key == Key.F11) { ToggleFocus(); e.Handled = true; return; }
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.S) { CommitEditors(); await RunAsync("Saving…", () => ViewModel.Autosave.FlushAsync()); e.Handled = true; return; }
        if (TextToolbar.IsKeyboardFocusWithin || TextFontPicker.IsDropDownOpen || TextSizePicker.IsDropDownOpen || TextAlignmentPicker.IsDropDownOpen) return;
        if (CurrentEditor is { SelectedText: not null, IsKeyboardFocusWithin: true, IsTextComposing: false } && Keyboard.FocusedElement is TextBoxBase)
        {
            if (ctrl && e.Key == Key.B) { TextBoldClick(this, e); e.Handled = true; return; }
            if (ctrl && e.Key == Key.I) { TextItalicClick(this, e); e.Handled = true; return; }
            if (ctrl && e.Key == Key.Enter || e.Key == Key.Escape) { FinishTyping(); e.Handled = true; return; }
        }
        // Do not steal IME, clipboard, or text undo from an active text box.
        if (Keyboard.FocusedElement is TextBoxBase) return;
        if (ctrl && e.Key == Key.F) { SearchContentsClick(this, new()); e.Handled = true; return; }
        if (ctrl && e.Key == Key.G) { GoToPageClick(this, new()); e.Handled = true; return; }
        if (!ctrl && PageList.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            if (CurrentEditor?.NudgeSelection(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0,
                e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0) == true) { e.Handled = true; return; }
        }
        // Section navigation and its context-menu keys must not edit ink on
        // the current page. Notebook undo/redo remains available after a move.
        if (SectionList.IsKeyboardFocusWithin && !(ctrl && e.Key is Key.Z or Key.Y)) return;
        if (e.Key == Key.Escape) { if (_paperOnlyMode && _floatingToolsExpanded) ToggleFloatingTools(); else if (ChromeHidden) ExitWritingModes(); else SetTool(InkTool.Pen); e.Handled = true; return; }
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z: CommitEditors(); if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ViewModel.Redo(); else ViewModel.Undo(); e.Handled = true; break;
                case Key.Y: CommitEditors(); ViewModel.Redo(); e.Handled = true; break;
                case Key.D: CurrentEditor?.DuplicateSelection(); e.Handled = true; break;
                case Key.A: SetTool(InkTool.Lasso); CurrentEditor?.SelectAllContent(); e.Handled = true; break;
                case Key.C: CopyInk(false); e.Handled = true; break;
                case Key.X: CopyInk(true); e.Handled = true; break;
                case Key.V: await PasteContentAsync(); e.Handled = true; break;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (Keyboard.FocusedElement is ComboBox or Slider ||
                Keyboard.FocusedElement is ButtonBase && (!FocusToolbar.IsKeyboardFocusWithin || e.Key is Key.Space or Key.Enter)) return;
            if (e.Key == Key.Space) { BeginTemporaryPan(); e.Handled = true; return; }
            int index = e.Key >= Key.D1 && e.Key <= Key.D9 ? e.Key - Key.D1 : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
            if (index >= 0)
            {
                var preset = _preferences.Presets.Where(p => p.IsFavorite).Take(9).ElementAtOrDefault(index);
                if (preset is not null) ApplyPreset(preset);
                e.Handled = true; return;
            }
            if (e.Key == Key.T) { await StartTypingAsync(); e.Handled = true; return; }
            InkTool? tool = e.Key switch { Key.B => InkTool.Pen, Key.H => InkTool.Highlighter, Key.E => _eraserTool, Key.L => InkTool.Lasso, Key.T => InkTool.Text, Key.V => InkTool.Select, Key.S => InkTool.Shape, _ => null };
            if (tool.HasValue) { SetTool(tool.Value); e.Handled = true; }
            if (e.Key == Key.Delete) { CurrentEditor?.DeleteSelection(); e.Handled = true; }
        }
    }
    private static string SafeFileName(string value) => string.Concat(value.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) { var child = VisualTreeHelper.GetChild(parent, i); if (child is T match) yield return match; foreach (var nested in Descendants<T>(child)) yield return nested; }
    }
}
