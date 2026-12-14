using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Moye.Models;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Independent navigation over immutable snapshots; reference gestures never edit the working notebook.</summary>
public sealed class ReferencePane : UserControl, IDisposable
{
    public const double MinimumZoom = .2, MaximumZoom = 4;
    /// <summary>Largest decoded image width for the reference, in device pixels.</summary>
    private const int ReferenceImagePixels = 4096;
    private readonly INotebookRepository _repository;
    private readonly Func<NotebookDocument?> _current;
    private readonly PagePreviewRenderer _renderer;
    private readonly ComboBox _notebooks = new() { DisplayMemberPath = nameof(NotebookSummary.Title), MinHeight = 44, Margin = new Thickness(0, 8, 0, 0) };
    private readonly ComboBox _pages = new() { MinHeight = 44, Margin = new Thickness(4, 0, 4, 0) };
    private readonly ReferencePageView _view = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly Border _sheet;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.Both };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly TextBlock _zoomText = new() { MinWidth = 48, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Button _fitButton, _previous, _next;
    private readonly DispatcherTimer _sharpen = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private NotebookDocument? _document;
    private CancellationTokenSource? _renderCancellation;
    private long _loadRevision;
    private bool _disposed, _changing, _fit = true;
    private double _zoom = .6, _bitmapScale;
    public event EventHandler? CloseRequested;
    public event EventHandler? ReturnToEditor;
    /// <summary>Raised while the edge grip is dragged or moved with arrow keys; the value is the requested change in width.</summary>
    public event EventHandler<double>? ResizeRequested;

    public ReferencePane(INotebookRepository repository, IPdfService pdf, Func<NotebookDocument?> current)
    {
        _repository = repository; _current = current; _renderer = new(pdf, repository.GetAssetAsync);
        MinWidth = 260;
        Background = Brush("Surface", Brushes.White);
        var root = new DockPanel();
        var grip = ResizeGrip(); DockPanel.SetDock(grip, Dock.Right); root.Children.Add(grip);

        var header = new StackPanel { Margin = new Thickness(12, 8, 8, 8) }; DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var heading = new DockPanel(); header.Children.Add(heading);
        var close = IconButton("", "Controls.Reference.CloseName", () => CloseRequested?.Invoke(this, EventArgs.Empty));
        DockPanel.SetDock(close, Dock.Right); heading.Children.Add(close);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        L.Bind(title, TextBlock.TextProperty, "Controls.Reference.Title");
        var readOnly = new Border
        {
            Background = Brush("Workspace", Brushes.WhiteSmoke), CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        var readOnlyText = new TextBlock { FontSize = 12, Foreground = Brush("MutedInk", Brushes.DimGray) };
        L.Bind(readOnlyText, TextBlock.TextProperty, "Controls.Reference.ReadOnly");
        readOnly.Child = readOnlyText; L.Bind(readOnly, ToolTipProperty, "Controls.Reference.Hint");
        titleRow.Children.Add(title); titleRow.Children.Add(readOnly); heading.Children.Add(titleRow);

        L.Bind(_notebooks, AutomationProperties.NameProperty, "Controls.Reference.Notebook");
        L.Bind(_notebooks, ToolTipProperty, "Controls.Reference.Notebook");
        header.Children.Add(_notebooks);
        var navigation = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navigation.ColumnDefinitions.Add(new ColumnDefinition());
        navigation.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _previous = IconButton("", "Controls.Reference.Previous", () => MovePage(-1));
        _next = IconButton("", "Controls.Reference.Next", () => MovePage(1));
        Grid.SetColumn(_pages, 1); Grid.SetColumn(_next, 2);
        navigation.Children.Add(_previous); navigation.Children.Add(_pages); navigation.Children.Add(_next);
        L.Bind(_pages, AutomationProperties.NameProperty, "Controls.Reference.Page");
        var pageLabel = new FrameworkElementFactory(typeof(TextBlock));
        pageLabel.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        pageLabel.SetBinding(TextBlock.TextProperty, L.FormatBinding("Controls.Reference.PageChoice",
            new Binding(nameof(ReferencePageChoice.Number)) { Mode = BindingMode.OneTime },
            new Binding(nameof(ReferencePageChoice.TitleSuffix)) { Mode = BindingMode.OneTime },
            new Binding(nameof(ReferencePageChoice.Section)) { Mode = BindingMode.OneTime }));
        _pages.ItemTemplate = new DataTemplate { VisualTree = pageLabel };
        header.Children.Add(navigation);

        var footer = new DockPanel { Margin = new Thickness(4, 4, 4, 6), LastChildFill = false }; DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var zoomOut = IconButton("", "Controls.Reference.ZoomOutName", () => ZoomBy(1 / 1.25));
        var zoomIn = IconButton("", "Controls.Reference.ZoomInName", () => ZoomBy(1.25));
        _fitButton = new Button { MinHeight = 44, MinWidth = 44, Padding = new Thickness(4), Margin = new Thickness(2, 0, 0, 0), Style = TryFindResource("SecondaryButton") as Style };
        L.Bind(_fitButton, ContentControl.ContentProperty, "Controls.Reference.FitWidth");
        L.Bind(_fitButton, AutomationProperties.NameProperty, "Controls.Reference.FitName");
        L.Bind(_fitButton, ToolTipProperty, "Controls.Reference.FitName");
        _fitButton.Click += (_, _) => { _fit = true; ApplyZoom(); };
        AutomationProperties.SetLiveSetting(_zoomText, AutomationLiveSetting.Polite);
        foreach (var element in new FrameworkElement[] { zoomOut, _zoomText, zoomIn, _fitButton }) { DockPanel.SetDock(element, Dock.Left); footer.Children.Add(element); }
        var refresh = IconButton("", "Controls.Reference.Refresh", () => { _ = LoadNotebookAsync(); });
        DockPanel.SetDock(refresh, Dock.Right); footer.Children.Add(refresh);

        // The page sits on the workspace color with the same shadowed sheet as the editor.
        _view.Margin = new Thickness(0);
        _sheet = new Border
        {
            Child = _view, Background = Brushes.White, Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            LayoutTransform = _scale, Effect = TryFindResource("CardShadow") as System.Windows.Media.Effects.Effect, SnapsToDevicePixels = true
        };
        _scroll.Content = _sheet;
        var pageArea = new Grid { Background = Brush("Workspace", Brushes.Gainsboro) };
        pageArea.Children.Add(_scroll); pageArea.Children.Add(_status);
        var separator = new Border { BorderBrush = Brush("Stroke", Brushes.LightGray), BorderThickness = new Thickness(0, 1, 0, 1), Child = pageArea };
        root.Children.Add(separator);
        Content = root;

        _notebooks.SelectionChanged += async (_, _) => { if (!_changing) await LoadNotebookAsync(); };
        _pages.SelectionChanged += async (_, _) => { if (!_changing) { _scroll.ScrollToTop(); _scroll.ScrollToLeftEnd(); await RenderAsync(); } };
        // The viewport width is final only once the scroll viewer reports it, after its own size change.
        _scroll.ScrollChanged += (_, e) => { if (_fit && e.ViewportWidthChange != 0) ApplyZoom(); };
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            ZoomBy(e.Delta > 0 ? 1.1 : 1 / 1.1); e.Handled = true;
        };
        PreviewKeyDown += ReferenceKeyDown;
        _sharpen.Tick += async (_, _) => { _sharpen.Stop(); await RefreshBitmapsAsync(); };
        UpdateNavigation();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); ScheduleSharpening(); }

    /// <summary>The page shown, for tests and accessibility checks.</summary>
    public NotePage? DisplayedPage => _view.Page;
    public double Zoom => _zoom;
    public bool FitsWidth => _fit;
    /// <summary>Device pixels per page DIP of the PDF background and images now shown.</summary>
    public double BitmapScale => _bitmapScale;

    public async Task InitializeAsync()
    {
        try
        {
            var summaries = (await _repository.ListAsync()).ToList();
            var current = _current();
            if (current is not null && summaries.All(summary => summary.Id != current.Id)) summaries.Insert(0, new() { Id = current.Id, Title = current.Title, PageCount = current.Pages.Count });
            if (_disposed) return;
            _changing = true;
            try { _notebooks.ItemsSource = summaries; _notebooks.SelectedItem = summaries.FirstOrDefault(item => item.Id == current?.Id) ?? summaries.FirstOrDefault(); }
            finally { _changing = false; }
            await LoadNotebookAsync();
        }
        catch (Exception ex) { if (!_disposed) ShowStatus("Controls.Reference.LoadReferencesError", ex.Message); }
    }

    /// <summary>Reloads the selected notebook, keeping the page, so edits made since opening appear.</summary>
    public Task RefreshAsync() => LoadNotebookAsync();

    private async Task LoadNotebookAsync()
    {
        var revision = ++_loadRevision;
        _renderCancellation?.Cancel();
        if (_notebooks.SelectedItem is not NotebookSummary summary) { ShowStatus("Controls.Reference.CreateNotebook"); return; }
        var selectedId = _document?.Id == summary.Id && _pages.SelectedIndex >= 0 && _pages.SelectedIndex < _document.Pages.Count ? _document.Pages[_pages.SelectedIndex].Id : null;
        if (_view.Page is null) ShowStatus("Controls.Reference.Loading");
        try
        {
            var current = _current();
            var document = current?.Id == summary.Id ? current.Snapshot() : await _repository.LoadAsync(summary.Id);
            if (_disposed || revision != _loadRevision) return;
            _document = document?.Snapshot();
            _changing = true;
            try
            {
                var sections = _document?.Sections.ToDictionary(section => section.Id, section => section.Title) ?? [];
                _pages.ItemsSource = _document?.Pages.Select((page, index) => new ReferencePageChoice(index + 1,
                    string.IsNullOrWhiteSpace(page.Title) ? "" : $" · {page.Title}", sections.GetValueOrDefault(page.SectionId, "General"))).ToArray() ?? [];
                var index = _document?.Pages.FindIndex(page => page.Id == selectedId) ?? -1;
                _pages.SelectedIndex = _pages.Items.Count > 0 ? Math.Max(0, index) : -1;
            }
            finally { _changing = false; }
            await RenderAsync();
        }
        catch (Exception ex) { if (!_disposed && revision == _loadRevision) ShowStatus("Controls.Reference.LoadNotebookError", ex.Message); }
    }

    private void MovePage(int step)
    {
        var index = _pages.SelectedIndex + step;
        if (index >= 0 && index < _pages.Items.Count) _pages.SelectedIndex = index;
    }

    private void ZoomBy(double factor)
    {
        if (_view.Page is not { } page) return;
        // An extended page can fit below 20%. Keep each manual zoom step relative to that scale.
        var minimum = Math.Min(MinimumZoom, Math.Min(_zoom, WidthFitZoom(page)));
        _fit = false; _zoom = Math.Clamp(_zoom * factor, minimum, MaximumZoom); ApplyZoom();
    }

    private double WidthFitZoom(NotePage page)
    {
        // Leave one DIP for rounding. Fit mode disables horizontal scrolling, so never crop a wide page.
        var viewport = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _scroll.ActualWidth;
        var available = Math.Floor(viewport - _sheet.Margin.Left - _sheet.Margin.Right) - 1;
        return available > 0 ? Math.Min(available / page.Width, MaximumZoom) : _zoom;
    }

    /// <summary>
    /// Applies the zoom at once: ink, text and paper are vectors and stay sharp, while the PDF
    /// background and images are decoded again for the new size once zooming pauses.
    /// </summary>
    private void ApplyZoom()
    {
        if (_view.Page is { } page && _fit) _zoom = WidthFitZoom(page);
        _scale.ScaleX = _scale.ScaleY = _zoom;
        _scroll.HorizontalScrollBarVisibility = _fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        L.Bind(_zoomText, TextBlock.TextProperty, "Controls.Reference.ZoomLevel", _zoom);
        _fitButton.Style = TryFindResource(_fit ? "TonalButton" : "SecondaryButton") as Style;
        ScheduleSharpening();
    }

    private void ScheduleSharpening()
    {
        if (_view.Page is not { } page || page.Pdf is null && page.Images.Count == 0) return;
        var needed = NeededBitmapScale();
        if (_bitmapScale > 0 && needed <= _bitmapScale * 1.15 && needed >= _bitmapScale / 2) return;
        _sharpen.Stop(); _sharpen.Start();
    }

    private double NeededBitmapScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return _zoom * (double.IsFinite(dpi) && dpi > 0 ? dpi : 1);
    }

    private async Task RenderAsync()
    {
        if (_disposed) return;
        _renderCancellation?.Cancel();
        if (_document is null || _pages.SelectedIndex < 0 || _pages.SelectedIndex >= _document.Pages.Count)
        {
            _view.Show(null, null, []); _bitmapScale = 0; UpdateNavigation(); ShowStatus("Controls.Reference.Empty"); return;
        }
        var page = _document.Pages[_pages.SelectedIndex];
        UpdateNavigation();
        // Paper, ink and text appear at once; a PDF page or images follow when decoded.
        var keepBitmaps = _view.Page?.Id == page.Id;
        _view.Show(page, keepBitmaps ? _view.Background : null, keepBitmaps ? _view.Images : []);
        if (!keepBitmaps) _bitmapScale = 0;
        ApplyZoom();
        ShowStatus(null);
        if (page.Pdf is not null || page.Images.Count > 0) { _sharpen.Stop(); await RefreshBitmapsAsync(); }
    }

    private async Task RefreshBitmapsAsync()
    {
        if (_disposed || _view.Page is not { } page || page.Pdf is null && page.Images.Count == 0) return;
        _renderCancellation?.Cancel();
        var cancellation = new CancellationTokenSource(); _renderCancellation = cancellation;
        var scale = NeededBitmapScale();
        if (_view.Background is null && page.Pdf is not null) ShowStatus("Controls.Reference.LoadingPage");
        try
        {
            var background = await _renderer.RenderPdfBackgroundAsync(page, scale, cancellation.Token);
            var images = await _renderer.LoadImagesAsync(page, scale, ReferenceImagePixels, cancellation.Token);
            if (_disposed || cancellation.IsCancellationRequested || !ReferenceEquals(_view.Page, page)) return;
            _view.Show(page, background, images); _bitmapScale = scale;
            ShowStatus(null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_disposed && !cancellation.IsCancellationRequested) ShowStatus("Controls.Reference.DisplayError", ex.Message); }
        finally { if (ReferenceEquals(_renderCancellation, cancellation)) _renderCancellation = null; cancellation.Dispose(); }
    }

    private void UpdateNavigation()
    {
        _previous.IsEnabled = _pages.SelectedIndex > 0;
        _next.IsEnabled = _pages.SelectedIndex >= 0 && _pages.SelectedIndex + 1 < _pages.Items.Count;
    }

    private void ShowStatus(string? key, params object?[] arguments)
    {
        if (key is null) { BindingOperations.ClearBinding(_status, TextBlock.TextProperty); _status.Text = ""; _status.Visibility = Visibility.Collapsed; return; }
        L.Bind(_status, TextBlock.TextProperty, key, arguments);
        _status.Visibility = Visibility.Visible;
    }

    private void ReferenceKeyDown(object sender, KeyEventArgs e)
    {
        if (_notebooks.IsDropDownOpen || _pages.IsDropDownOpen) return;
        switch (e.Key)
        {
            case Key.Escape: ReturnToEditor?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.PageUp when Keyboard.Modifiers == ModifierKeys.None: MovePage(-1); e.Handled = true; break;
            case Key.PageDown when Keyboard.Modifiers == ModifierKeys.None: MovePage(1); e.Handled = true; break;
            case Key.OemPlus or Key.Add when Keyboard.Modifiers == ModifierKeys.Control: ZoomBy(1.25); e.Handled = true; break;
            case Key.OemMinus or Key.Subtract when Keyboard.Modifiers == ModifierKeys.Control: ZoomBy(1 / 1.25); e.Handled = true; break;
            case Key.D0 or Key.NumPad0 when Keyboard.Modifiers == ModifierKeys.Control: _fit = true; ApplyZoom(); e.Handled = true; break;
        }
    }

    /// <summary>A thin divider beside the paper that widens the pane when dragged, or with the arrow keys.</summary>
    private Thumb ResizeGrip()
    {
        var line = new FrameworkElementFactory(typeof(Border));
        line.SetValue(WidthProperty, 1d); line.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        line.SetValue(Border.BackgroundProperty, Brush("Stroke", Brushes.LightGray));
        var handle = new FrameworkElementFactory(typeof(Border));
        handle.SetValue(WidthProperty, 4d); handle.SetValue(HeightProperty, 36d); handle.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        handle.SetValue(Border.BackgroundProperty, Brush("MutedInk", Brushes.Gray)); handle.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        handle.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        var area = new FrameworkElementFactory(typeof(Grid)); area.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        area.AppendChild(line); area.AppendChild(handle);
        var grip = new Thumb { Width = 12, Cursor = Cursors.SizeWE, Focusable = true, Template = new ControlTemplate(typeof(Thumb)) { VisualTree = area } };
        L.Bind(grip, AutomationProperties.NameProperty, "Controls.Reference.Resize");
        L.Bind(grip, AutomationProperties.HelpTextProperty, "Controls.Reference.ResizeHelp");
        L.Bind(grip, ToolTipProperty, "Controls.Reference.ResizeHelp");
        grip.DragDelta += (_, e) => ResizeRequested?.Invoke(this, e.HorizontalChange);
        grip.KeyDown += (_, e) =>
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 64 : 16;
            if (e.Key == Key.Left) { ResizeRequested?.Invoke(this, -step); e.Handled = true; }
            else if (e.Key == Key.Right) { ResizeRequested?.Invoke(this, step); e.Handled = true; }
        };
        return grip;
    }

    private Button IconButton(string glyph, string nameKey, Action action)
    {
        var button = new Button { Content = glyph, Style = TryFindResource("IconButton") as Style, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent };
        if (button.Style is null) { button.Width = button.Height = 44; button.FontFamily = new FontFamily("Segoe Fluent Icons"); }
        L.Bind(button, AutomationProperties.NameProperty, nameKey);
        L.Bind(button, ToolTipProperty, nameKey);
        button.Click += (_, _) => action(); return button;
    }

    private Brush Brush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private sealed record ReferencePageChoice(int Number, string TitleSuffix, string Section)
    {
        public override string ToString() => L.Text("Controls.Reference.PageChoice", Number, TitleSuffix, Section);
    }

    public void Dispose() { _disposed = true; _loadRevision++; _sharpen.Stop(); _renderCancellation?.Cancel(); }
}

/// <summary>
/// A read-only page drawn as vectors in page DIP. Zoom is applied by the parent's layout transform,
/// so paper, ink and text are rasterized at the screen's own resolution.
/// </summary>
public sealed class ReferencePageView : FrameworkElement
{
    public NotePage? Page { get; private set; }
    public BitmapSource? Background { get; private set; }
    public IReadOnlyList<(NoteImage Placement, BitmapSource Image)> Images { get; private set; } = [];

    public ReferencePageView()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public void Show(NotePage? page, BitmapSource? background, IReadOnlyList<(NoteImage Placement, BitmapSource Image)> images)
    {
        Page = page; Background = background; Images = images;
        Width = page?.Width ?? 0; Height = page?.Height ?? 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Page is { } page) PagePreviewRenderer.DrawPage(dc, page, Background, Images);
    }
}
