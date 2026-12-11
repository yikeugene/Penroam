using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Models;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Shows the actual sheet grid before any destination file is written.</summary>
public sealed class PdfExportLayoutDialog : Window
{
    private readonly IReadOnlyList<NotePage> _pages;
    private readonly PagePreviewRenderer _renderer;
    private readonly ComboBox _layout = new() { MinHeight = 44, ItemsSource = new[] { L.Text("Controls.PdfLayout.Original"), L.Text("Controls.PdfLayout.A4") }, SelectedIndex = 0 };
    private readonly ComboBox _orientation = new() { MinHeight = 44, ItemsSource = new[] { L.Text("Controls.PdfLayout.AutoOrientation"), L.Text("Controls.PdfLayout.Portrait"), L.Text("Controls.PdfLayout.Landscape") }, SelectedIndex = 0 };
    private readonly TextBox _overlap = new() { MinHeight = 44, Text = "10", VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 8) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, Margin = new Thickness(0, 6, 0, 6) };
    private readonly SheetPreview _preview = new() { MinHeight = 200, Height = 240 };
    private readonly ComboBox _page = new() { MinHeight = 44 };
    private readonly Button _accept;
    private CancellationTokenSource? _previewCancellation;
    private IReadOnlyList<PdfExportTile> _tiles = [];
    private bool _closed;
    public PdfExportOptions Options { get; private set; } = PdfExportOptions.Original;
    public int OutputPageCount => _tiles.Count;

    public PdfExportLayoutDialog(Window owner, IReadOnlyList<NotePage> pages, PagePreviewRenderer renderer)
    {
        DialogKit.Prepare(this, null, L.Text("Controls.PdfLayout.Title"), 640, 720);
        Owner = owner; MinWidth = 520; MinHeight = 560; MaxHeight = SystemParameters.WorkArea.Height;
        _pages = pages; _renderer = renderer;
        var body = new StackPanel { Margin = new Thickness(DialogKit.Gutter, 20, DialogKit.Gutter, 8) };
        var layout = DialogKit.Compose(this, L.Text("Controls.PdfLayout.Heading"), L.Text("Controls.PdfLayout.Intro"), DialogKit.Scroll(body), padBody: false);
        layout.Actions.Children.Add(DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true));
        _accept = DialogKit.Primary(L.Text("Controls.PdfLayout.Save"));
        _accept.Click += (_, _) => { if (_accept.IsEnabled) DialogResult = true; }; layout.Actions.Children.Add(_accept);

        var settings = new StackPanel();
        settings.Children.Add(DialogKit.Field(L.Text("Controls.PdfLayout.Layout"), _layout));
        settings.Children.Add(DialogKit.FieldPair((L.Text("Controls.PdfLayout.Orientation"), _orientation, null), (L.Text("Controls.PdfLayout.Overlap"), _overlap, null)));
        // The sheet count is the decision this dialog exists for, so it reads as a highlighted result.
        _summary.Margin = new Thickness(0); _summary.FontWeight = FontWeights.SemiBold; _summary.Foreground = DialogKit.Accent;
        settings.Children.Add(new Border { Background = DialogKit.AccentSoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 16, 0, 0), Child = _summary });
        body.Children.Add(DialogKit.Card(settings));

        var preview = new StackPanel();
        preview.Children.Add(DialogKit.Field(L.Text("Controls.PdfLayout.PreviewPage"), _page, bottom: 12));
        preview.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = _preview });
        var hint = DialogKit.Hint(L.Text("Controls.PdfLayout.PrintHint")); hint.Margin = new Thickness(0, 10, 0, 0); preview.Children.Add(hint);
        body.Children.Add(DialogKit.Card(preview));
        _error.Foreground = DialogKit.Danger; _error.Margin = new Thickness(0, 0, 0, 8); body.Children.Add(_error);
        _page.ItemsSource = pages.Select((page, index) => L.Text("Controls.PdfLayout.PageSize", index + 1, page.Width / PdfExportPagination.DipsPerMillimeter, page.Height / PdfExportPagination.DipsPerMillimeter)).ToArray();
        _layout.SelectionChanged += (_, _) => UpdatePlan(); _orientation.SelectionChanged += (_, _) => UpdatePlan(); _overlap.TextChanged += (_, _) => UpdatePlan();
        _page.SelectionChanged += async (_, _) => await UpdatePreviewAsync();
        Closed += (_, _) => { _closed = true; _previewCancellation?.Cancel(); };
        UpdatePlan(); _page.SelectedIndex = 0;
    }

    private void UpdatePlan()
    {
        var tiled = _layout.SelectedIndex == 1; _orientation.IsEnabled = tiled; _overlap.IsEnabled = tiled;
        try
        {
            var overlap = 10d;
            if (tiled && (!double.TryParse(_overlap.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out overlap) || !double.IsFinite(overlap)))
                throw new ArgumentException(L.Text("Controls.PdfLayout.InvalidOverlap"));
            Options = new PdfExportOptions { Layout = tiled ? PdfExportLayout.A4Tiles : PdfExportLayout.OriginalSize, Orientation = (PdfTileOrientation)Math.Max(0, _orientation.SelectedIndex), OverlapMillimeters = overlap };
            _tiles = PdfExportPagination.Plan(_pages, Options); _accept.IsEnabled = _tiles.Count > 0; _error.Text = "";
            _summary.Text = L.Text("Controls.PdfLayout.PageCount", _pages.Count, L.Text(_pages.Count == 1 ? "Controls.Common.PageSingular" : "Controls.Common.PagePlural"), _tiles.Count, L.Text(_tiles.Count == 1 ? "Controls.Common.PageSingular" : "Controls.Common.PagePlural")) + (tiled ? L.Text("Controls.PdfLayout.A4Summary") : L.Text("Controls.PdfLayout.OriginalSummary"));
            UpdateGrid();
        }
        catch (ArgumentException ex) { _error.Text = ex.Message; _accept.IsEnabled = false; _summary.Text = L.Text("Controls.PdfLayout.CheckSettings"); _preview.Tiles = []; _preview.InvalidateVisual(); }
    }

    private void UpdateGrid()
    {
        _preview.Tiles = _tiles.Where(tile => tile.SourcePageIndex == _page.SelectedIndex).ToArray();
        _preview.PageSize = _page.SelectedIndex >= 0 ? new Size(_pages[_page.SelectedIndex].Width, _pages[_page.SelectedIndex].Height) : new Size(1, 1);
        _preview.InvalidateVisual();
    }

    private async Task UpdatePreviewAsync()
    {
        _previewCancellation?.Cancel();
        var cancellation = new CancellationTokenSource(); _previewCancellation = cancellation;
        _preview.Bitmap = null; UpdateGrid();
        if (_page.SelectedIndex < 0) return;
        try
        {
            var bitmap = await _renderer.RenderAsync(_pages[_page.SelectedIndex], 700, cancellation.Token);
            if (!_closed && !cancellation.IsCancellationRequested) { _preview.Bitmap = bitmap; _preview.InvalidateVisual(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_closed && !cancellation.IsCancellationRequested) _error.Text = L.Text("Controls.PdfLayout.ImageUnavailable"); }
        finally { if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null; cancellation.Dispose(); }
    }

    private sealed class SheetPreview : FrameworkElement
    {
        public BitmapSource? Bitmap { get; set; }
        public Size PageSize { get; set; } = new(1, 1);
        public IReadOnlyList<PdfExportTile> Tiles { get; set; } = [];
        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing); drawing.DrawRectangle(DialogKit.Brush("Workspace", 236, 237, 232), null, new Rect(RenderSize));
            if (ActualWidth <= 20 || ActualHeight <= 20) return;
            var width = Math.Max(PageSize.Width, Tiles.Count > 0 ? Tiles.Max(tile => tile.Bounds.Right) : 0);
            var height = Math.Max(PageSize.Height, Tiles.Count > 0 ? Tiles.Max(tile => tile.Bounds.Bottom) : 0);
            var scale = Math.Min((ActualWidth - 20) / width, (ActualHeight - 20) / height);
            var offset = new Point((ActualWidth - width * scale) / 2, (ActualHeight - height * scale) / 2);
            Rect Display(Rect bounds) => new(offset.X + bounds.X * scale, offset.Y + bounds.Y * scale, bounds.Width * scale, bounds.Height * scale);
            var source = Display(new Rect(new Point(), PageSize)); drawing.DrawRectangle(Brushes.White, null, source);
            if (Bitmap is not null) drawing.DrawImage(Bitmap, source);
            for (var index = 0; index < Tiles.Count; index++)
            {
                var tile = Display(Tiles[index].Bounds); drawing.DrawRectangle(null, new Pen(DialogKit.Accent, 1.25), tile);
                var label = new FormattedText((index + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, DialogKit.Accent, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var position = new Point(tile.Left + 2, tile.Top + 2); drawing.DrawRectangle(Brushes.White, null, new Rect(position, new Size(label.Width + 4, label.Height))); drawing.DrawText(label, new Point(position.X + 2, position.Y));
            }
        }
    }
}
