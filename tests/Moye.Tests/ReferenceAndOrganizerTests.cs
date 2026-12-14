using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Controls;
using Moye.Models;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Tests;

public sealed class ReferenceAndOrganizerTests
{
    [Fact]
    public Task SelectAllTogglesAndTheSectionFilterShowsOnlyThatSection() => StaTests.Run(() =>
    {
        var document = new NotebookDocument
        {
            Sections = [new NoteSection { Id = "lectures", Title = "Lectures" }, new NoteSection { Id = "exercises", Title = "Exercises" }],
            Pages = [new NotePage { SectionId = "lectures" }, new NotePage { SectionId = "lectures" }, new NotePage { SectionId = "exercises" }]
        };
        NotebookStructure.Normalize(document);
        var owner = new Window();
        var dialog = new PageManagerDialog(owner, document, new Dictionary<string, BitmapSource>());
        try
        {
            var pages = Field<ListBox>(dialog, "_pages");
            var filter = Field<ComboBox>(dialog, "_filter");
            var selectAll = Field<Button>(dialog, "_selectAll");

            Click(selectAll);
            Assert.Equal(3, pages.SelectedItems.Count);
            Assert.Equal(L.Text("Controls.PageManager.ClearSelection"), selectAll.Content);
            Assert.Equal(L.Text("Controls.PageManager.ClearSelection"), System.Windows.Automation.AutomationProperties.GetName(selectAll));
            Click(selectAll);
            Assert.Empty(pages.SelectedItems);
            Assert.Equal(L.Text("Controls.Common.SelectAll"), selectAll.Content);

            filter.SelectedIndex = 2;
            Assert.Equal("exercises", dialog.VisibleSectionId);
            var exercise = document.Pages[2].Id;
            Assert.Equal([exercise], Cards(pages));
            Click(selectAll);
            Assert.Single(pages.SelectedItems);

            // Moving the shown page to another section takes it out of this view, not out of the notebook.
            Field<ComboBox>(dialog, "_sections").SelectedIndex = 0;
            Click(Buttons(dialog).Single(button => Equals(button.Content, L.Text("Controls.PageManager.MoveSection"))));
            Assert.Empty(pages.Items);
            Assert.Equal("lectures", dialog.EditedDocument.Pages.Single(page => page.Id == exercise).SectionId);
            Assert.Equal(L.Text("Controls.Common.SelectAll"), selectAll.Content);

            filter.SelectedIndex = 0;
            Assert.Null(dialog.VisibleSectionId);
            Assert.Equal(3, pages.Items.Count);
        }
        finally { dialog.Close(); owner.Close(); }
    });

    [Fact]
    public Task ReferenceInkStaysSharpWhenZoomedIn() => StaTests.Run(() =>
    {
        var ink = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(50, 100), new StylusPoint(350, 100) },
            new DrawingAttributes { Color = Colors.Black, Width = 1, Height = 1, FitToCurve = false, IgnorePressure = true }) };
        var page = new NotePage { Width = 400, Height = 300, InkData = Save(ink) };
        var document = new NotebookDocument { Title = "Reference", Pages = [page] };
        NotebookStructure.Normalize(document);
        var pdf = new RecordingPdf();
        using var pane = new ReferencePane(new MemoryRepository(document), pdf, () => document);
        pane.InitializeAsync().GetAwaiter().GetResult();
        Assert.Equal(page.Id, pane.DisplayedPage?.Id);
        // Paper, ink and text draw as vectors: no page bitmap is made for an ordinary page.
        Assert.Empty(pdf.Scales);
        Assert.Equal(0, pane.BitmapScale);

        Invoke(pane, "ZoomBy", 4d);
        Assert.Equal(2.4, pane.Zoom, 6);
        Assert.False(pane.FitsWidth);

        var view = new ReferencePageView(); view.Show(page, null, []);
        var root = new Grid();
        root.Children.Add(new Border { Child = view, LayoutTransform = new ScaleTransform(pane.Zoom, pane.Zoom) });
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); root.Arrange(new Rect(root.DesiredSize));
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        Assert.Equal((960, 720), (bitmap.PixelWidth, bitmap.PixelHeight));
        // A 1-DIP stroke at 240% covers two or three dark pixel rows, not a gray blur.
        var column = Enumerable.Range(225, 30).Select(y => Luminance(bitmap, 480, y)).ToArray();
        Assert.True(column.Min() < 60, $"Darkest pixel {column.Min()}");
        Assert.InRange(column.Count(value => value < 160), 2, 4);
    });

    [Fact]
    public Task FitWidthShowsTheWholeExtendedPageInANarrowReference() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 2400, Height = 1200 };
        var document = new NotebookDocument { Pages = [page] };
        NotebookStructure.Normalize(document);
        using var pane = new ReferencePane(new MemoryRepository(document), new RecordingPdf(), () => document);
        pane.InitializeAsync().GetAwaiter().GetResult();
        pane.Measure(new Size(280, 600));
        pane.Arrange(new Rect(0, 0, 280, 600));
        pane.UpdateLayout();
        Invoke(pane, "ApplyZoom");
        var scroll = Field<ScrollViewer>(pane, "_scroll");
        var sheet = Field<Border>(pane, "_sheet");
        var available = scroll.ViewportWidth - sheet.Margin.Left - sheet.Margin.Right;
        Assert.InRange(page.Width * pane.Zoom, available - 2, available);

        var fitted = pane.Zoom;
        Invoke(pane, "ZoomBy", 1.25);
        Assert.Equal(fitted * 1.25, pane.Zoom, 6);
        Invoke(pane, "ZoomBy", .8);
        Assert.Equal(fitted, pane.Zoom, 6);
    });

    [Fact]
    public Task ReferencePdfBackgroundsAreRedrawnForTheCurrentZoom() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 400, Height = 300, Pdf = new PdfPageSource { AssetId = new string('a', 64) } };
        var document = new NotebookDocument { Title = "Slides", Pages = [page] };
        NotebookStructure.Normalize(document);
        var pdf = new RecordingPdf();
        using var pane = new ReferencePane(new MemoryRepository(document), pdf, () => document);
        pane.InitializeAsync().GetAwaiter().GetResult();
        // One device pixel per screen pixel: page DIP × zoom × display scale.
        var dpi = VisualTreeHelper.GetDpi(pane).DpiScaleX;
        Assert.Equal(pane.Zoom * dpi, Assert.Single(pdf.Scales), 6);

        Invoke(pane, "ZoomBy", 2d);
        ((Task)Invoke(pane, "RefreshBitmapsAsync")!).GetAwaiter().GetResult();
        Assert.Equal(pane.Zoom * dpi, pdf.Scales[^1], 6);
        Assert.Equal(pane.Zoom * dpi, pane.BitmapScale, 6);
    });

    [Fact]
    public Task ReferenceKeysTurnPagesAndEscapeReturnsToWriting() => StaTests.Run(() =>
    {
        var document = new NotebookDocument { Title = "Pages", Pages = [new NotePage(), new NotePage(), new NotePage()] };
        NotebookStructure.Normalize(document);
        using var pane = new ReferencePane(new MemoryRepository(document), new RecordingPdf(), () => document);
        pane.InitializeAsync().GetAwaiter().GetResult();
        var returned = false; pane.ReturnToEditor += (_, _) => returned = true;
        var previous = Field<Button>(pane, "_previous"); var next = Field<Button>(pane, "_next");
        Assert.False(previous.IsEnabled); Assert.True(next.IsEnabled);

        Invoke(pane, "ReferenceKeyDown", pane, Press(Key.PageDown));
        Invoke(pane, "ReferenceKeyDown", pane, Press(Key.PageDown));
        Assert.Equal(document.Pages[2].Id, pane.DisplayedPage?.Id);
        Assert.False(next.IsEnabled);
        Invoke(pane, "ReferenceKeyDown", pane, Press(Key.PageUp));
        Assert.Equal(document.Pages[1].Id, pane.DisplayedPage?.Id);
        Invoke(pane, "ReferenceKeyDown", pane, Press(Key.Escape));
        Assert.True(returned);
        Assert.All(new[] { previous, next }, button => Assert.True(button.Width >= 44 && button.Height >= 44));
    });

    [Fact]
    public async Task PaperBackgroundsAreCachedSeparatelyForEachAppearance()
    {
        using var storage = new StorageTestDirectory();
        using var repository = new SqliteNotebookRepository(storage.DatabasePath);
        var service = new PdfService(repository);
        var white = new NotePage { Width = 200, Height = 200, Template = PaperTemplate.Ruled };
        var dark = white.Snapshot(); dark.PaperColor = "#1E2125";

        var light = await service.RenderAsync(white, 1);
        var shaded = await service.RenderAsync(dark, 1);
        Assert.NotSame(light, shaded);
        Assert.True(Luminance(light, 5, 5) > 240);
        Assert.True(Luminance(shaded, 5, 5) < 60);
    }

    private static KeyEventArgs Press(Key key) =>
        new(Keyboard.PrimaryDevice, new FakePresentationSource(), 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };

    private sealed class FakePresentationSource : PresentationSource
    {
        protected override CompositionTarget GetCompositionTargetCore() => null!;
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
    }

    private static string[] Cards(ListBox pages) => pages.Items.Cast<PageManagerDialog.PageCard>().Select(card => card.Page.Id).ToArray();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is Button button) yield return button;
            foreach (var nested in Buttons(child)) yield return nested;
        }
    }

    private static double Luminance(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        // Transparent pixels count as white paper.
        var alpha = pixel[3] / 255d;
        double Channel(byte value) => value * alpha + 255 * (1 - alpha);
        return .2126 * Channel(pixel[2]) + .7152 * Channel(pixel[1]) + .0722 * Channel(pixel[0]);
    }

    private static byte[] Save(StrokeCollection strokes)
    {
        using var stream = new MemoryStream();
        strokes.Save(stream);
        return stream.ToArray();
    }

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static object? Invoke(object target, string name, params object?[] args)
    {
        try { return target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args); }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        { ExceptionDispatchInfo.Capture(exception.InnerException).Throw(); throw; }
    }

    /// <summary>Completes synchronously, so the pane's awaits stay on the test's STA thread.</summary>
    private sealed class MemoryRepository(NotebookDocument document) : INotebookRepository
    {
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<IReadOnlyList<NotebookSummary>> ListAsync() =>
            Task.FromResult<IReadOnlyList<NotebookSummary>>([new NotebookSummary { Id = document.Id, Title = document.Title, PageCount = document.Pages.Count }]);
        public Task<NotebookDocument?> LoadAsync(string id) => Task.FromResult<NotebookDocument?>(document.Snapshot());
        public Task SaveAsync(NotebookDocument value) => Task.CompletedTask;
        public Task DeleteAsync(string id) => Task.CompletedTask;
        public Task<AssetData> PutAssetAsync(string name, string contentType, byte[] bytes) => throw new NotSupportedException();
        public Task<AssetData> GetAssetAsync(string id) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class RecordingPdf : IPdfService
    {
        private readonly BitmapSource _bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 200, 200, 200, 255 }, 4);
        public List<double> Scales { get; } = [];
        public Task<BitmapSource> RenderAsync(NotePage page, double scale, CancellationToken cancellationToken = default)
        {
            Scales.Add(scale); return Task.FromResult(_bitmap);
        }
        public Task<IReadOnlyList<NotePage>> ImportAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ExportAsync(string path, NotebookDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
