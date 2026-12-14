using L = Moye.Localization.LocalizationService;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Moye.Controls;
using Moye.Models;
using Moye.Services;

namespace Moye;

public partial class MainWindow
{
    private const string InkClipboardFormat = "Moye.Ink.ISF.v1";
    private const string SelectionClipboardFormat = "Moye.Selection.v1";
    private const string PresetDragFormat = "Moye.WritingPreset.v1";
    private readonly WritingPreferencesStore _preferencesStore;
    private WritingPreferences _preferences = WritingPreferences.CreateDefault();
    private readonly DispatcherTimer _preferencesTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private Task _preferencesSaveTask = Task.CompletedTask;
    private long _preferencesRevision, _savedPreferencesRevision;
    private bool _syncingPreferences, _canSavePreferences = true;
    private string? _rawPreferencesLoadWarning;
    private Moye.Localization.LocalizedMessage? _localizedPreferencesLoadWarning;
    private string? _preferencesLoadWarning => _localizedPreferencesLoadWarning?.ToString() ?? _rawPreferencesLoadWarning;
    private WritingPreset _workingPreset = WritingPreferences.CreateDefault().Presets[0].Snapshot();
    private readonly Dictionary<InkTool, WritingPreset> _recentWritingPresets = [];
    private Point _presetDragStart, _panPoint;
    private InkTool? _toolBeforePan;
    private bool _mousePanning;

    private void InitializeWritingUi()
    {
        _preferencesTimer.Tick += async (_, _) => { _preferencesTimer.Stop(); await SavePreferencesAsync(); };
        ApplyPreset(_preferences.Presets[0], false);
        PaperOptions.OptionsChanged += (_, _) => SyncPaperPreviewStyle();
    }

    private async Task LoadPreferencesAsync()
    {
        var result = await _preferencesStore.LoadAsync();
        _preferences = result.Preferences; _canSavePreferences = result.CanSave;
        _rawPreferencesLoadWarning = result.Warning; _localizedPreferencesLoadWarning = result.LocalizedWarning;
        _syncingPreferences = true;
        try
        {
            _eraserTool = _preferences.EraserTool;
            HoldToStraightenToggle.IsChecked = _preferences.HoldToStraightenEnabled;
            ScribbleEraseToggle.IsChecked = _preferences.ScribbleToErase;
            CircleSelectToggle.IsChecked = _preferences.CircleToSelect;
            EraserSizeSlider.Value = _preferences.EraserSize;
            HighlightOnlyToggle.IsChecked = _preferences.EraseHighlightOnly;
            ApplyPreset(_preferences.Presets.FirstOrDefault(p => p.Id == _preferences.LastPresetId) ?? _preferences.Presets[0], false);
            UpdateShapeUi();
        }
        finally { _syncingPreferences = false; }
        if (result.LocalizedWarning is { } warning) ShowPreferencesWarning(warning);
        else if (result.Warning is not null) ShowPreferencesWarning(result.Warning);
    }

    private void QueuePreferencesSave()
    {
        if (!_ready || _syncingPreferences) return;
        if (!_canSavePreferences)
        {
            ShowPreferencesWarning(L.M(_preferencesLoadWarning is null ? "Shell.WritingReadOnlySessionWarning" : "Shell.WritingWarningSessionSuffix",
                (object?)_localizedPreferencesLoadWarning ?? _preferencesLoadWarning));
            return;
        }
        _preferences.EraserTool = _eraserTool;
        _preferences.HoldToStraightenEnabled = HoldToStraightenToggle.IsChecked == true;
        _preferences.ScribbleToErase = ScribbleEraseToggle.IsChecked == true;
        _preferences.CircleToSelect = CircleSelectToggle.IsChecked == true;
        _preferences.EraserSize = EraserSizeSlider.Value;
        _preferences.EraseHighlightOnly = HighlightOnlyToggle.IsChecked == true;
        _preferencesRevision++; _preferencesTimer.Stop(); _preferencesTimer.Start();
    }

    private async Task SavePreferencesAsync(bool throwOnError = false)
    {
        _preferencesTimer.Stop();
        if (_preferencesRevision == _savedPreferencesRevision) return;
        // A single ordered chain prevents an older snapshot overwriting a newer edit.
        var previous = _preferencesSaveTask;
        var revision = _preferencesRevision; var snapshot = _preferences.Snapshot();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _preferencesSaveTask = completion.Task;
        try
        {
            await previous;
            if (revision <= _savedPreferencesRevision) return;
            if (!_canSavePreferences) throw new IOException(_preferencesLoadWarning ?? L.Text("Shell.WritingSettingsProtected"));
            await _preferencesStore.SaveAsync(snapshot);
            _savedPreferencesRevision = revision;
            PreferencesRetryButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShowPreferencesWarning(L.M("Shell.WritingSettingsSaveFailed", ex.Message));
            if (throwOnError) throw;
        }
        finally { completion.SetResult(); }
    }
    private void ShowPreferencesWarning(string message)
    {
        PreferencesRetryButton.Visibility = Visibility.Visible; PreferencesRetryButton.ToolTip = message;
        ViewModel.Status = message;
    }
    private void ShowPreferencesWarning(Moye.Localization.LocalizedMessage message)
    {
        PreferencesRetryButton.Visibility = Visibility.Visible;
        L.Bind(PreferencesRetryButton, FrameworkElement.ToolTipProperty, message.Key, message.Arguments);
        ViewModel.SetStatus(message.Key, message.Arguments);
    }
    private async void RetryPreferencesClick(object sender, RoutedEventArgs e)
    {
        if (!_canSavePreferences || _preferencesRevision == _savedPreferencesRevision)
        { MessageBox.Show(this, _preferencesLoadWarning ?? L.Text("Shell.WritingSettingsSaved"), L.Text("Shell.WritingSettings")); return; }
        await SavePreferencesAsync();
    }

    private void ApplyPreset(WritingPreset preset, bool save = true)
    {
        _textPanelOverride = null;
        RememberWorkingPreset();
        CancelPanForToolChange();
        CommitEditors(); CloseSettingsPopups();
        _workingPreset = preset.Snapshot(); _preferences.LastPresetId = preset.Id;
        _tool = preset.Tool; _color = (Color)ColorConverter.ConvertFromString(preset.Color); _width = preset.Width;
        if (_tool == InkTool.Pen) _penColor = _color; else _highlighterColor = _color;
        _recentWritingPresets[_tool] = _workingPreset.Snapshot();
        _syncingPreferences = true;
        try { WidthPicker.StrokeWidth = _width; }
        finally { _syncingPreferences = false; }
        UpdateTool(); RefreshPresetToolbar();
        if (save) QueuePreferencesSave();
    }

    private void RememberWorkingPreset()
    {
        if (_tool is not (InkTool.Pen or InkTool.Highlighter)) return;
        var preset = _workingPreset.Snapshot(); preset.Tool = _tool; preset.Color = _color.ToString(); preset.Width = _width;
        _recentWritingPresets[_tool] = preset;
    }

    private void ConfigureEditor(PageEditor editor)
    {
        editor.SetTextDefaults(_textDefaults);
        editor.ConfigureWriting(_workingPreset, _preferences.EraserSize, _preferences.EraseHighlightOnly);
        editor.SetTool(_tool, _color, EffectiveWidth());
        editor.InkCanvas.HoldToStraightenEnabled = HoldToStraightenToggle.IsChecked == true;
        editor.ShapeKind = _preferences.ShapeKind;
        editor.ScribbleToErase = _preferences.ScribbleToErase;
        editor.CircleToSelect = _preferences.CircleToSelect;
        ApplyGuides(editor);
        editor.InkCanvas.EditingModeInverted = _eraserTool == InkTool.StrokeEraser ? InkCanvasEditingMode.EraseByStroke : InkCanvasEditingMode.EraseByPoint;
    }

    private void RefreshPresetToolbar()
    {
        FavouritePresets.Children.Clear();
        int index = 0;
        foreach (var preset in _preferences.Presets.Where(p => p.IsFavorite).Take(9))
        {
            var number = ++index;
            bool active = IsActivePreset(preset);
            // Favourite pens are compact colour swatches; the name, width and
            // number shortcut stay in the tooltip and accessible name.
            var button = new Button { Content = CreatePresetSwatch(preset, active), Tag = preset.Id, Width = 44, Height = 44,
                Padding = new Thickness(0), Margin = new Thickness(0), AllowDrop = true };
            L.Bind(button, FrameworkElement.ToolTipProperty, "Shell.PresetTooltip", preset.Name, preset.Width * 25.4 / 96, number);
            L.Bind(button, System.Windows.Automation.AutomationProperties.NameProperty, "Shell.PresetName", number, preset.Name);
            button.Click += (_, _) => { ApplyPreset(preset); PageList.Focus(); };
            button.PreviewMouseLeftButtonDown += (_, e) => { if (!PenInkCanvas.IsTouch(e.StylusDevice)) _presetDragStart = e.GetPosition(button); };
            button.PreviewMouseMove += (_, e) =>
            {
                if (!button.IsPressed || e.LeftButton != MouseButtonState.Pressed || PenInkCanvas.IsTouch(e.StylusDevice)) return;
                var delta = e.GetPosition(button) - _presetDragStart;
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                DragDrop.DoDragDrop(button, new DataObject(PresetDragFormat, preset.Id), DragDropEffects.Move); e.Handled = true;
            };
            button.Drop += (_, e) =>
            {
                if (e.Data.GetData(PresetDragFormat) is not string sourceId || sourceId == preset.Id) return;
                var source = _preferences.Presets.FirstOrDefault(p => p.Id == sourceId); if (source is null) return;
                int targetIndex = _preferences.Presets.IndexOf(preset);
                _preferences.Presets.Remove(source); _preferences.Presets.Insert(targetIndex, source);
                RefreshPresetToolbar(); QueuePreferencesSave(); e.Handled = true;
            };
            FavouritePresets.Children.Add(button);
        }
        if (index == 0)
        {
            var hint = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("MutedInk"),
                Margin = new Thickness(8, 0, 8, 0), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            L.Bind(hint, TextBlock.TextProperty, "Shell.NoFavoritePens");
            FavouritePresets.Children.Add(hint);
        }
        RefreshFocusPresets();
    }

    private bool IsActivePreset(WritingPreset preset) => _workingPreset.Id == preset.Id && _tool == preset.Tool;

    // A ring marks the active pen; highlighters read as a broad marker tip.
    private FrameworkElement CreatePresetSwatch(WritingPreset preset, bool active)
    {
        var swatch = new Grid { Width = 30, Height = 30, IsHitTestVisible = false };
        swatch.Children.Add(new Ellipse { Stroke = active ? (Brush)FindResource("Accent") : Brushes.Transparent, StrokeThickness = 2 });
        Shape tip = preset.Tool == InkTool.Highlighter
            ? new Rectangle { Width = 20, Height = 12, RadiusX = 3, RadiusY = 3 }
            : new Ellipse { Width = 20, Height = 20 };
        tip.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(preset.Color));
        tip.Stroke = (Brush)FindResource("StrongStroke"); tip.StrokeThickness = .5;
        tip.HorizontalAlignment = HorizontalAlignment.Center; tip.VerticalAlignment = VerticalAlignment.Center;
        swatch.Children.Add(tip);
        return swatch;
    }

    private void NotebookHeaderSizeChanged(object sender, SizeChangedEventArgs e) => FitNotebookHeader();

    // The header is a single row. A long notebook title gives way first, leaving room for the
    // tools and two favourite pens; further favourites scroll in whole swatches. The tool row's
    // column has a finite width, so neither can push the menu out of a minimum-size window.
    private void FitNotebookHeader()
    {
        if (FavouritePresetScroll is null || NotebookHeaderGrid.ActualWidth <= 0) return;
        static double Outer(FrameworkElement element) => element.Visibility == Visibility.Collapsed ? 0
            : element.ActualWidth + element.Margin.Left + element.Margin.Right;
        const double swatch = 44, divider = 13; // The separator in front of the swatches.
        var tools = Outer(WritingToolGroup) + Outer(PenSettingsButton);
        var titleChrome = Outer(NotebookHeaderLeft) - Outer(NotebookTitleButton) + NotebookTitleButton.Margin.Left + NotebookTitleButton.Margin.Right;
        var titleRoom = NotebookHeaderGrid.ActualWidth - Outer(NotebookHeaderRight) - tools - divider - 2 * swatch - titleChrome;
        NotebookTitleButton.MaxWidth = Math.Clamp(Math.Floor(titleRoom), 120, 320);
        var favouriteRoom = NotebookHeaderGrid.ColumnDefinitions[1].ActualWidth - tools - divider;
        FavouritePresetScroll.MaxWidth = Math.Max(0, Math.Floor(favouriteRoom / swatch) * swatch);
    }

    private void ManagePresetsClick(object sender, RoutedEventArgs e) => ShowPresetManager();

    private void ShowPresetManager(string? focusSetting = null)
    {
        if (!CanOrganize || ViewModel.IsLibraryVisible) return;
        CommitEditors(); CloseSettingsPopups();
        var dialog = new PresetManagerDialog(this, _preferences, focusSetting);
        if (dialog.ShowDialog() != true) return;
        _preferences = dialog.Preferences;
        ApplyPreset(_preferences.Presets.FirstOrDefault(p => p.Id == _preferences.LastPresetId) ?? _preferences.Presets[0]);
    }
    private void SavePresetClick(object sender, RoutedEventArgs e)
    {
        CloseSettingsPopups();
        if (_preferences.Presets.Count >= 40) { MessageBox.Show(this, L.Text("Shell.PresetLimit"), L.Text("Shell.PenPresets")); return; }
        var writingTool = _tool is InkTool.Pen or InkTool.Highlighter ? _tool : _workingPreset.Tool;
        var dialog = new InputDialog(this, L.Text("Shell.SavePenPreset"), (L.Text("Shell.NameLabel"), writingTool == InkTool.Highlighter ? "My Highlighter" : "My Pen"));
        if (dialog.ShowDialog() != true) return;
        var preset = _workingPreset.Snapshot(); preset.Id = Guid.NewGuid().ToString("N"); preset.Name = dialog.Values[0];
        preset.Color = _color.ToString(); preset.Width = _width; preset.IsFavorite = true;
        preset.Tool = writingTool;
        if (preset.Tool == InkTool.Highlighter) preset.Opacity = .5;
        _preferences.Presets.Add(preset); ApplyPreset(preset);
    }
    private void EraserSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready || _syncingPreferences) return;
        _preferences.EraserSize = EraserSizeSlider.Value; _preferences.EraseHighlightOnly = HighlightOnlyToggle.IsChecked == true;
        UpdateTool(); QueuePreferencesSave();
    }

    private async void CopyInk(bool cut)
    {
        var editor = CurrentEditor;
        if (editor?.HasSelection != true) return;
        await RunAsync(L.M(cut ? "Shell.CuttingSelection" : "Shell.CopyingSelection"), async () =>
        {
            var selection = await editor.ExportSelectionAsync();
            if (selection is null) return;
            using var stream = new MemoryStream(selection.Encode(), false);
            var data = new DataObject();
            data.SetData(SelectionClipboardFormat, stream, autoConvert: false);
            // Keep the legacy ink format for older Moye instances and plain text
            // for other apps. The composite format takes precedence when pasted.
            using var ink = new MemoryStream(selection.InkData, false);
            if (selection.InkData.Length > 0) data.SetData(InkClipboardFormat, ink, autoConvert: false);
            if (selection.Texts.Count > 0) data.SetText(string.Join(Environment.NewLine, selection.Texts.Select(text => text.Text)), TextDataFormat.UnicodeText);
            Clipboard.SetDataObject(data, true);
            if (cut) editor.DeleteSelection();
            ViewModel.SetStatus(cut ? "Shell.SelectionCut" : "Shell.SelectionCopied");
        });
    }
    private async Task PasteContentAsync()
    {
        if (CurrentEditor is not { } editor) return;
        try
        {
            if (Clipboard.ContainsData(SelectionClipboardFormat))
            {
                var value = Clipboard.GetData(SelectionClipboardFormat);
                var bytes = value switch { byte[] b => b, MemoryStream stream => stream.ToArray(), _ => null };
                if (bytes is null) throw new InvalidDataException(L.Text("Shell.ClipboardSelectionUnsupported"));
                var payload = NoteSelection.Decode(bytes);
                var position = GetPastePosition(editor.Page);
                await RunAsync(L.M("Shell.PastingSelection"), async () =>
                {
                    var assets = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var asset in payload.Assets)
                    {
                        var stored = await ViewModel.Repository.PutAssetAsync(asset.FileName, asset.ContentType, asset.Bytes);
                        assets.Add(asset.Id, stored.Id);
                    }
                    SetTool(InkTool.Lasso);
                    editor.ImportSelection(payload, position, assets);
                    PageList.Focus();
                    ViewModel.SetStatus("Shell.SelectionPasted");
                });
                return;
            }
            if (Clipboard.ContainsData(InkClipboardFormat))
            {
                var data = Clipboard.GetData(InkClipboardFormat);
                var bytes = data switch { byte[] b => b, MemoryStream stream => stream.ToArray(), _ => null };
                if (bytes is null || bytes.Length > 64 * 1024 * 1024) throw new InvalidDataException(L.Text("Shell.ClipboardInkUnsupported"));
                SetTool(InkTool.Lasso); editor.ImportInk(bytes, GetPastePosition(editor.Page)); PageList.Focus(); return;
            }
            if (!Clipboard.ContainsImage() && Clipboard.ContainsText(TextDataFormat.UnicodeText))
            {
                var text = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (text.Length > 2_000_000) throw new InvalidDataException(L.Text("Shell.ClipboardTextTooLong"));
                SetTool(InkTool.Text);
                editor.SetTextDefaults(_textDefaults);
                editor.AddFreeTextAt(GetPastePosition(editor.Page), text);
                UpdateTextToolbar();
                return;
            }
            await PasteImageAsync();
        }
        catch (Exception ex) { ViewModel.SetStatus("Shell.PasteFailed", ex.Message); }
    }
    private void CopyInkClick(object sender, RoutedEventArgs e) => CopyInk(false);
    private void CutInkClick(object sender, RoutedEventArgs e) => CopyInk(true);
    private async void PasteContentClick(object sender, RoutedEventArgs e) => await PasteContentAsync();

    private Point GetPastePosition(NotePage page)
    {
        var editor = _editors.Values.FirstOrDefault(candidate => ReferenceEquals(candidate.Page, page));
        if (editor is null || !editor.IsLoaded) return new Point(72, 72);
        var visible = Viewport.TranslatePoint(new Point(28, 28), editor);
        return new Point(Math.Clamp(visible.X, 24, Math.Max(24, page.Width - 100)),
            Math.Clamp(visible.Y, 24, Math.Max(24, page.Height - 60)));
    }

    private void BeginTemporaryPan()
    {
        if (_toolBeforePan is not null || AnyPenDown) return;
        _toolBeforePan = _tool; SetTool(InkTool.Hand); Viewport.Cursor = Cursors.Hand;
    }
    private void CancelPanForToolChange()
    {
        _toolBeforePan = null; _mousePanning = false;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        Viewport.Cursor = null;
    }
    private void EndTemporaryPan()
    {
        _mousePanning = false;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        if (_toolBeforePan is not { } previous) return;
        _toolBeforePan = null; Viewport.Cursor = null; SetTool(previous);
    }
    private void WindowKeyUp(object sender, KeyEventArgs e) { if (e.Key == Key.Space && _toolBeforePan is not null) { EndTemporaryPan(); e.Handled = true; } }
    private void ViewportPanDown(object sender, MouseButtonEventArgs e)
    {
        if (_toolBeforePan is null || e.StylusDevice is not null || e.ChangedButton != MouseButton.Left) return;
        _panPoint = e.GetPosition(Viewport); _mousePanning = true; Viewport.CaptureMouse(); e.Handled = true;
    }
    private void ViewportPanMove(object sender, MouseEventArgs e)
    {
        if (!_mousePanning || e.StylusDevice is not null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Viewport); var scroll = GetScroll();
        scroll?.ScrollToHorizontalOffset(scroll.HorizontalOffset + _panPoint.X - point.X);
        scroll?.ScrollToVerticalOffset(scroll.VerticalOffset + _panPoint.Y - point.Y);
        _panPoint = point; e.Handled = true;
    }
    private void ViewportPanUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mousePanning || e.ChangedButton != MouseButton.Left) return;
        _mousePanning = false; Viewport.ReleaseMouseCapture(); e.Handled = true;
    }
}
