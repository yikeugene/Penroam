using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Controls;
using Moye.Models;
using Moye.Services;
using Moye.ViewModels;

namespace Moye.Tests;

/// <summary>Paper size, orientation, color, guide spacing and turned guides.</summary>
public sealed class PaperOptionsTests
{
    [Theory]
    [InlineData(PaperSizeKind.A4, 210, 297)]
    [InlineData(PaperSizeKind.A5, 148, 210)]
    [InlineData(PaperSizeKind.B5, 176, 250)]
    public void StandardSizesMatchTheirMillimetersInBothOrientations(PaperSizeKind kind, double widthMm, double heightMm)
    {
        var portrait = PaperSizes.Of(kind, false);
        Assert.Equal(widthMm * PaperSizes.DipPerMillimeter, portrait.Width, 3);
        Assert.Equal(heightMm * PaperSizes.DipPerMillimeter, portrait.Height, 3);
        var landscape = PaperSizes.Of(kind, true);
        Assert.Equal(portrait.Height, landscape.Width);
        Assert.Equal((kind, false), PaperSizes.Match(portrait.Width, portrait.Height));
        Assert.Equal((kind, true), PaperSizes.Match(landscape.Width, landscape.Height));
    }

    [Fact]
    public void LegacyDefaultPageIsA4AndUnknownSizesAreCustom()
    {
        var page = new NotePage();
        Assert.Equal((PaperSizeKind.A4, false), PaperSizes.Match(page.Width, page.Height));
        Assert.Equal((PaperSizeKind.Letter, true), PaperSizes.Match(1056, 816));
        Assert.Equal((PaperSizeKind.Custom, true), PaperSizes.Match(1200, 700));
    }

    [Fact]
    public void OnlyBlankOrdinaryPagesMayChangeSize()
    {
        Assert.True(PaperSizes.CanResize(new NotePage()));
        var empty = new StrokeCollection();
        using (var stream = new MemoryStream()) { empty.Save(stream); Assert.True(PaperSizes.CanResize(new NotePage { InkData = stream.ToArray() })); }
        Assert.False(PaperSizes.CanResize(new NotePage { InkData = Ink() }));
        Assert.False(PaperSizes.CanResize(new NotePage { Texts = [new NoteText()] }));
        Assert.False(PaperSizes.CanResize(new NotePage { Images = [new NoteImage { AssetId = new string('a', 64) }] }));
        Assert.False(PaperSizes.CanResize(new NotePage { Pdf = new PdfPageSource { AssetId = new string('a', 64) } }));
        Assert.False(PaperSizes.CanResize(new NotePage { PaperLayout = new PaperPageLayout { Width = 10, Height = 10 } }));
    }

    [Theory]
    [InlineData(PaperTemplate.Ruled, 40.0)]
    [InlineData(PaperTemplate.Grid, 30.0)]
    [InlineData(PaperTemplate.Graph, 18.0)]
    [InlineData(PaperTemplate.Cornell, 28.0)]
    public void CustomSpacingSetsTheDistanceBetweenRepeatingGuides(PaperTemplate template, double spacing)
    {
        var style = PaperStyle.Default with { Spacing = spacing };
        var rows = PaperPattern.Lines(template, 793.7, 1122.5, style).Where(line => Math.Abs(line.Start.Y - line.End.Y) < .001 && line.Thickness < 1)
            .Select(line => line.Start.Y).Distinct().Order().ToArray();
        Assert.True(rows.Length > 3);
        Assert.Equal(spacing, rows[2] - rows[1], 6);
        var defaults = PaperPattern.Lines(template, 793.7, 1122.5, PaperStyle.Default with { Spacing = 2 }).ToArray();
        Assert.Equal(PaperPattern.Lines(template, 793.7, 1122.5).ToArray(), defaults);
    }

    [Fact]
    public void DotSpacingAndDarkPaperGuidesFollowTheStyle()
    {
        var dots = PaperPattern.Dots(PaperTemplate.DotGrid, 400, 400, PaperStyle.Default with { Spacing = 40 }).ToArray();
        Assert.Equal(new Point(40, 40), dots[0].Center);
        Assert.Equal(new Point(80, 40), dots[1].Center);
        var dark = new PaperStyle(PageAppearance.ParsePaperColor("#1E2125"), 0, 0);
        var light = PaperPattern.Lines(PaperTemplate.Ruled, 400, 400).First().Color;
        var darkRule = PaperPattern.Lines(PaperTemplate.Ruled, 400, 400, dark).First().Color;
        Assert.NotEqual(light, darkRule);
        Assert.True(darkRule.R < 128 && darkRule.R > 0x1E);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void RotationMatrixTurnsTheUnrotatedPaperOntoTheDisplayedPage(int rotation)
    {
        const double width = 300, height = 200; // displayed
        var paper = PaperPattern.UnrotatedSize(width, height, rotation);
        var matrix = PaperPattern.RotationMatrix(rotation, width, height);
        var corners = new[] { new Point(0, 0), new Point(paper.Width, 0), new Point(0, paper.Height), new Point(paper.Width, paper.Height) }
            .Select(matrix.Transform).ToArray();
        Assert.All(corners, corner => Assert.True(corner.X is >= -1e-9 and <= width + 1e-9 && corner.Y is >= -1e-9 and <= height + 1e-9));
        // Clockwise: the original top-left corner lands on the top-right, bottom-right or bottom-left.
        var expected = rotation switch { 90 => new Point(width, 0), 180 => new Point(width, height), _ => new Point(0, height) };
        Assert.Equal(expected, corners[0]);
    }

    [Fact]
    public async Task ColoredPaperRendersAndExportsWithItsBackground()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MoyePaperOptions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var storage = new StorageTestDirectory();
            using var repository = new SqliteNotebookRepository(storage.DatabasePath);
            var service = new PdfService(repository);
            var page = new NotePage { Width = 320, Height = 240, Template = PaperTemplate.Ruled, PaperColor = "#1E2125", PaperRotation = 90 };
            var rendered = await service.RenderAsync(page, 1);
            Assert.Equal(Color.FromRgb(0x1E, 0x21, 0x25), Pixel(rendered, 5, 5));
            var output = Path.Combine(directory, "dark.pdf");
            await service.ExportAsync(output, new NotebookDocument { Pages = [page] });
            var imported = Assert.Single(await service.ImportAsync(output));
            Assert.Equal(320, imported.Width, 1);
            Assert.Equal(240, imported.Height, 1);
            var exported = Pixel(await service.RenderAsync(imported, 1), 5, 5);
            Assert.InRange(exported.R, 0x1C, 0x20);
            Assert.InRange(exported.B, 0x23, 0x27);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void AddedPagesUseTheChosenSizeAndAppliedPaperNeverResizesContent()
    {
        using var storage = new StorageTestDirectory();
        using var model = new MainViewModel(new SqliteNotebookRepository(storage.DatabasePath));
        var written = new NotePage { InkData = Ink(), Template = PaperTemplate.Ruled };
        var blank = new NotePage();
        var pdf = new NotePage { Pdf = new PdfPageSource { AssetId = new string('c', 64) } };
        model.ReplaceDocument(new NotebookDocument { Pages = [written, blank, pdf] }, true);
        model.SelectedPage = model.Pages[0];

        var a5Landscape = PaperSizes.Of(PaperSizeKind.A5, true);
        model.AddPage(new PaperSetup(PaperTemplate.Grid, a5Landscape.Width, a5Landscape.Height, "#FBF6E9", 30));
        var added = model.SelectedPage!.Page;
        Assert.Equal((a5Landscape.Width, a5Landscape.Height), (added.Width, added.Height));
        Assert.Equal(("#FBF6E9", 30d, PaperTemplate.Grid), (added.PaperColor, added.PaperSpacing, added.Template));
        model.Undo();
        Assert.Equal(3, model.Document!.Pages.Count);

        model.SelectedPage = model.Pages.First(page => page.Page.Id == written.Id);
        var letter = PaperSizes.Of(PaperSizeKind.Letter, true);
        model.ApplyPaper(new PaperSetup(PaperTemplate.Graph, letter.Width, letter.Height, "#FFFFFF", 3), wholeSection: true);
        var pages = model.Document.Pages;
        Assert.Equal(new NotePage().Width, pages[0].Width); // Content keeps its page.
        Assert.All(pages.Take(2), page => Assert.Equal(PaperTemplate.Graph, page.Template));
        Assert.All(pages.Take(2), page => Assert.Null(page.PaperColor)); // White keeps the legacy value.
        Assert.All(pages.Take(2), page => Assert.Equal(0, page.PaperSpacing)); // Out-of-range spacing is not stored.
        Assert.NotEqual(PaperTemplate.Graph, pages[2].Template);

        model.SelectedPage = model.Pages.First(page => page.Page.Id == blank.Id);
        model.ApplyPaper(new PaperSetup(PaperTemplate.Plain, letter.Width, letter.Height, "#3A4148", 0), wholeSection: false);
        Assert.Equal((letter.Width, letter.Height), (model.Document.Pages[1].Width, model.Document.Pages[1].Height));
        Assert.Equal("#3A4148", model.Document.Pages[1].PaperColor);
        Assert.Null(model.Document.Pages[0].PaperColor);
    }

    [Fact]
    public async Task PaperOptionsLockSizeForPagesWithContentAndReportTheChosenSetup()
    {
        await StaTests.Run(() =>
        {
            var panel = new PaperOptionsPanel();
            panel.Load(new PaperSetup(PaperTemplate.Ruled, 1056, 816, "#EEF5EC", 8 * PaperSizes.DipPerMillimeter), canChangeSize: false);
            Assert.False(panel.CanChangeSize);
            var setup = panel.Setup(PaperTemplate.Cornell);
            Assert.Equal((1056d, 816d), (setup.Width, setup.Height));
            Assert.Equal("#EEF5EC", setup.StoredColor);
            Assert.Equal(8 * PaperSizes.DipPerMillimeter, setup.Spacing, 6);
            Assert.Equal(PaperTemplate.Cornell, setup.Template);
            panel.Load(new PaperSetup(PaperTemplate.Plain, 1200, 700, null, 0), canChangeSize: true);
            Assert.True(panel.CanChangeSize);
            var custom = panel.Setup(PaperTemplate.Plain);
            Assert.Equal((1200d, 700d, (string?)null, 0d), (custom.Width, custom.Height, custom.StoredColor, custom.Spacing));
            panel.Measure(new Size(456, double.PositiveInfinity));
            panel.Arrange(new Rect(panel.DesiredSize));
            panel.UpdateLayout();
            foreach (var control in Descendants<System.Windows.Controls.Control>(panel).Where(control => control.IsVisible && control is System.Windows.Controls.ComboBox or System.Windows.Controls.RadioButton))
                Assert.True(control.ActualHeight >= 44 && control.ActualWidth >= 44, $"{control} is smaller than a touch target.");
            Assert.True(panel.ActualWidth <= 456);
        });
    }

    internal static byte[] Ink()
    {
        var strokes = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(10, 10), new StylusPoint(30, 40) }) };
        using var stream = new MemoryStream();
        strokes.Save(stream);
        return stream.ToArray();
    }

    private static Color Pixel(BitmapSource bitmap, int x, int y)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        converted.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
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

/// <summary>Runs WPF work on a dedicated STA thread with its own dispatcher.</summary>
internal static class StaTests
{
    public static Task Run(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }
}
