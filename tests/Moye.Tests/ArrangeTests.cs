using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Controls;
using Moye.Models;
using Moye.Services;

namespace Moye.Tests;

public sealed class ArrangeTests
{
    [Fact]
    public Task RotatingASelectionTurnsInkAndItemsAboutItsCenterAsOneEdit() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 600, Height = 600 };
        page.Texts.Add(new NoteText { Id = "t", X = 250, Y = 280, Width = 100, Height = 40, Text = "A" });
        page.InkData = Save(Line(new Point(200, 300), new Point(400, 300)));
        var editor = Editor(page);
        editor.SelectAllContent();
        var changes = 0;
        editor.ContentChanged += (_, _) => changes++;

        Assert.True(editor.RotateSelection(90));

        Assert.Equal(1, changes);
        var stroke = Assert.Single(new StrokeCollection(new MemoryStream(page.InkData)));
        Assert.Equal(300, stroke.StylusPoints[0].X, 1);
        Assert.Equal(200, stroke.StylusPoints[0].Y, 1);
        Assert.Equal(300, stroke.StylusPoints[^1].X, 1);
        Assert.Equal(400, stroke.StylusPoints[^1].Y, 1);
        var text = Assert.Single(page.Texts);
        Assert.Equal(90, text.Rotation);
        // Its center stays at the selection center, so its box does not move.
        Assert.Equal(250, text.X, 6);
        Assert.Equal(280, text.Y, 6);
        Assert.True(editor.HasSelection);

        Assert.True(editor.RotateSelection(-90));
        Assert.Equal(0, page.Texts[0].Rotation);
        Assert.Equal(2, changes);
        Assert.False(editor.RotateSelection(360));
        Assert.False(editor.RotateSelection(double.NaN));
    });

    [Fact]
    public Task RotatedContentNearTheEdgeSlidesBackOntoThePage() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 400, Height = 400, InkData = Save(Line(new Point(10, 5), new Point(390, 5))) };
        var editor = Editor(page);
        editor.SelectAllContent();
        Assert.True(editor.RotateSelection(90));
        var bounds = new StrokeCollection(new MemoryStream(page.InkData)).GetBounds();
        Assert.InRange(bounds.Top, -0.5, 400);
        Assert.InRange(bounds.Bottom, 0, 400.5);
    });

    [Theory]
    [InlineData(87, false, 90)]
    [InlineData(84, false, 84)]
    [InlineData(-3, false, 0)]
    [InlineData(37, true, 30)]
    [InlineData(38, true, 45)]
    public void RotationSnapsNearRightAnglesAndShiftUsesFifteenDegreeSteps(double degrees, bool shift, double expected)
        => Assert.Equal(expected, PageEditor.SnapRotation(degrees, shift));

    [Fact]
    public Task GroupsAreSavedSelectedTogetherAndCopiedAsNewGroups() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 600, Height = 600 };
        page.Texts.Add(new NoteText { Id = "t", X = 300, Y = 300, Width = 100, Height = 40, Text = "A" });
        var strokes = new StrokeCollection { Line(new Point(20, 20), new Point(80, 20)), Line(new Point(20, 60), new Point(80, 60)), Line(new Point(20, 400), new Point(80, 400)) };
        page.InkData = Save(strokes);
        var editor = Editor(page);
        var canvas = editor.InkCanvas;
        editor.SetTool(InkTool.Lasso, Colors.Black, 2);
        canvas.Select(new StrokeCollection { canvas.Strokes[0], canvas.Strokes[1] }, [Proxy(editor, 0)]);
        Assert.True(editor.CanGroupSelection);
        Assert.True(editor.GroupSelection());
        Assert.False(editor.CanGroupSelection);
        Assert.True(editor.CanUngroupSelection);
        var id = page.Texts[0].GroupId;
        Assert.NotNull(id);

        // Saved with the ink: reloading keeps the group.
        editor.Reload(page);
        canvas = editor.InkCanvas;
        editor.SetTool(InkTool.Lasso, Colors.Black, 2);
        Assert.Equal(id, InkGroups.Get(canvas.Strokes[0]));
        Assert.Null(InkGroups.Get(canvas.Strokes[2]));

        // Touching one member selects the whole group, and nothing else.
        canvas.Select(new StrokeCollection { canvas.Strokes[1] });
        Assert.Equal(2, canvas.GetSelectedStrokes().Count);
        Assert.Single(canvas.GetSelectedElements());

        editor.DuplicateSelection();
        var copies = canvas.GetSelectedStrokes();
        Assert.Equal(2, copies.Count);
        var copyId = InkGroups.Get(copies[0]);
        Assert.NotNull(copyId);
        Assert.NotEqual(id, copyId);
        Assert.Equal(copyId, InkGroups.Get(copies[1]));
        Assert.Equal(copyId, page.Texts[1].GroupId);

        Assert.True(editor.UngroupSelection());
        Assert.All(canvas.GetSelectedStrokes(), stroke => Assert.Null(InkGroups.Get(stroke)));
        Assert.Null(page.Texts[1].GroupId);
        Assert.Equal(id, page.Texts[0].GroupId);
    });

    [Fact]
    public Task LockedImagesIgnoreTheLassoUntilUnlocked() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 600, Height = 600, InkData = Save(Line(new Point(20, 20), new Point(80, 20))) };
        page.Images.Add(new NoteImage { Id = "i", AssetId = "a", X = 100, Y = 100, Width = 200, Height = 100 });
        var editor = Editor(page);
        editor.SetTool(InkTool.Select, Colors.Black, 2);
        SelectFrame(editor, 0);
        Assert.True(editor.CanLockSelection);
        Assert.Equal(1, editor.LockSelectedImages());
        Assert.True(page.Images[0].Locked);
        Assert.True(editor.HasLockedImages);
        Assert.False(editor.HasSelection);

        editor.SelectAllContent();
        Assert.Single(editor.InkCanvas.GetSelectedStrokes());
        Assert.Empty(editor.InkCanvas.GetSelectedElements());

        editor.Reload(page);
        editor.SelectAllContent();
        Assert.Empty(editor.InkCanvas.GetSelectedElements());

        Assert.Equal(1, editor.UnlockAllImages());
        Assert.False(page.Images[0].Locked);
        editor.SelectAllContent();
        Assert.Single(editor.InkCanvas.GetSelectedElements());
    });

    [Fact]
    public Task CroppingKeepsTheVisiblePartInPlaceAndTheOriginalAsset() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 800, Height = 800 };
        var image = new NoteImage { Id = "i", AssetId = "a", X = 100, Y = 100, Width = 400, Height = 200 };
        page.Images.Add(image);
        var editor = Editor(page);
        var changes = 0;
        editor.ContentChanged += (_, _) => changes++;

        Assert.True(editor.SetImageCrop(image, new Rect(.5, .25, .5, .5)));
        Assert.Equal(1, changes);
        Assert.Equal("a", image.AssetId);
        Assert.Equal((.5, .25, .5, .5), (image.CropX, image.CropY, image.CropWidth, image.CropHeight));
        // The right half, middle band: same scale, same place on the page.
        Assert.Equal(new Rect(300, 150, 200, 100), new Rect(image.X, image.Y, image.Width, image.Height));
        Assert.Equal(new Rect(100, 100, 400, 200), PageAppearance.ImageSourceRect(image));
        var view = Descendants<CroppedImageView>(editor).Single();
        Assert.Equal(new Rect(.5, .25, .5, .5), view.Crop);

        // Uncropping restores the whole image where it was.
        Assert.True(editor.SetImageCrop(image, new Rect(0, 0, 1, 1)));
        Assert.Equal(new Rect(100, 100, 400, 200), new Rect(image.X, image.Y, image.Width, image.Height));
        Assert.False(editor.SetImageCrop(image, new Rect(0, 0, 1, 1)));
        Assert.Equal(2, changes);
    });

    [Fact]
    public Task TheCropEditorKeepsItsRegionInsideTheImageWithTouchSizedHandles() => StaTests.Run(() =>
    {
        var bitmap = BitmapSource.Create(4, 2, 96, 96, PixelFormats.Bgra32, null, new byte[32], 16);
        var editor = new ImageCropEditor(bitmap, new Rect(.1, .1, .5, .5));
        editor.MoveCorner(0, -1, -1);
        Assert.Equal(new Rect(0, 0, .6, .6), editor.Crop);
        editor.MoveCorner(2, -2, -2);
        Assert.Equal(.05, editor.Crop.Width, 9);
        editor.Crop = new Rect(.2, .2, .5, .5);
        editor.MoveBy(1, 1);
        Assert.Equal(new Rect(.5, .5, .5, .5), editor.Crop);
        editor.Crop = new Rect(double.NaN, 0, 1, 1);
        Assert.Equal(new Rect(0, 0, 1, 1), editor.Crop);
        Assert.All(editor.Corners, corner => Assert.True(corner.Width >= 44 && corner.Height >= 44));
        Assert.All(editor.Corners.Append(editor.MoveHandle), handle => Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(handle))));
    });

    [Fact]
    public Task TheSelectionBarAppearsWithTheSelectionAndStaysTouchSizedAtEveryZoom() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 600, Height = 600, InkData = Save(Line(new Point(200, 200), new Point(300, 200))) };
        page.Images.Add(new NoteImage { Id = "i", AssetId = "a", X = 100, Y = 300, Width = 200, Height = 100 });
        var editor = Editor(page);
        var bar = Bar(editor);
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
        editor.LayoutTransform = new ScaleTransform(.5, .5);
        editor.SelectAllContent();
        Assert.Equal(Visibility.Visible, bar.Visibility);
        var scale = Assert.IsType<ScaleTransform>(bar.LayoutTransform);
        Assert.Equal(2, scale.ScaleX);
        var buttons = Descendants<Control>(bar).Where(control => control is Button or System.Windows.Controls.Primitives.Thumb).ToArray();
        Assert.All(buttons, button => Assert.True(button.Width >= 44 && button.Height >= 44));
        Assert.All(buttons, button => Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button))));
        // Ink and an image: grouping and locking are offered; cropping needs a single image.
        var names = buttons.Select(button => System.Windows.Automation.AutomationProperties.GetName(button)).ToArray();
        Assert.Contains(Localization.LocalizationService.Text("Controls.Selection.Group"), names);
        Assert.Contains(Localization.LocalizationService.Text("Controls.Selection.Lock"), names);
        Assert.DoesNotContain(Localization.LocalizationService.Text("Controls.Selection.Crop"), names);

        editor.SetTool(InkTool.Pen, Colors.Black, 2);
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
    });

    [Fact]
    public void ClipboardSelectionsRejectInvalidArrangeFields()
    {
        var asset = new AssetData("a", "a.png", "image/png", Png(2, 1));
        Assert.Throws<InvalidDataException>(() => new NoteSelection { Texts = [new NoteText { Width = 10, Height = 10, Rotation = 400 }] }.Validate());
        Assert.Throws<InvalidDataException>(() => new NoteSelection { Assets = [asset], Images = [new NoteImage { AssetId = "a", Width = 10, Height = 10, CropWidth = 0 }] }.Validate());
        Assert.Throws<InvalidDataException>(() => new NoteSelection { Assets = [asset], Images = [new NoteImage { AssetId = "a", Width = 10, Height = 10, GroupId = "bad id" }] }.Validate());
        new NoteSelection { Assets = [asset], Images = [new NoteImage { AssetId = "a", Width = 10, Height = 10, Rotation = 90, CropX = .5, CropWidth = .5, GroupId = "g1" }] }.Validate();
    }

    [Fact]
    public async Task CroppedAndRotatedImagesExportAndPreviewOnlyTheirVisiblePart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MoyeArrange-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var storage = new StorageTestDirectory();
            using var repository = new SqliteNotebookRepository(storage.DatabasePath);
            var asset = await repository.PutAssetAsync("halves.png", "image/png", Png(20, 10));
            var service = new PdfService(repository);
            // Left half red, right half blue; show only the blue half, turned upright-to-sideways.
            var image = new NoteImage { AssetId = asset.Id, X = 100, Y = 100, Width = 100, Height = 100, CropX = .5, CropWidth = .5, Rotation = 90 };
            var page = new NotePage { Width = 300, Height = 300, Images = [image] };

            var preview = await new PagePreviewRenderer(service, repository.GetAssetAsync).RenderAsync(page, 300);
            AssertBlue(Pixel(preview, 150, 150));
            AssertBlue(Pixel(preview, 110, 190));
            Assert.Equal(Colors.White, Pixel(preview, 90, 150));

            var output = Path.Combine(directory, "arranged.pdf");
            await service.ExportAsync(output, new NotebookDocument { Pages = [page] });
            var exported = await service.RenderAsync(Assert.Single(await service.ImportAsync(output)), 1);
            AssertBlue(Pixel(exported, 150, 150));
            AssertBlue(Pixel(exported, 110, 190));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void AssertBlue(Color color)
    {
        Assert.InRange(color.B, 200, 255);
        Assert.InRange(color.R, 0, 60);
    }

    private static PageEditor Editor(NotePage page) => new(page, _ => Task.FromResult(new AssetData("a", "a.png", "image/png", Png(2, 1))));

    private static Stroke Line(Point from, Point to) =>
        new(new StylusPointCollection(Enumerable.Range(0, 11).Select(i => from + (to - from) * (i / 10.0)).Select(p => new StylusPoint(p.X, p.Y))));

    private static byte[] Save(Stroke stroke) => Save(new StrokeCollection { stroke });

    private static byte[] Save(StrokeCollection strokes)
    {
        using var stream = new MemoryStream();
        strokes.Save(stream);
        return stream.ToArray();
    }

    private static UIElement Proxy(PageEditor editor, int index)
    {
        var frames = (System.Collections.IList)typeof(PageEditor).GetField("_frames", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
        var proxies = (System.Collections.IDictionary)typeof(PageEditor).GetField("_selectionProxies", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
        return (UIElement)proxies[frames[index]!]!;
    }

    private static void SelectFrame(PageEditor editor, int index)
    {
        var frames = (System.Collections.IList)typeof(PageEditor).GetField("_frames", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
        typeof(PageEditor).GetMethod("SelectItem", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [frames[index]]);
    }

    private static Border Bar(PageEditor editor) =>
        (Border)typeof(PageEditor).GetField("_selectionBar", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static byte[] Png(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                // BGRA: the left half red, the right half blue.
                if (x < width / 2) pixels[offset + 2] = 255; else pixels[offset] = 255;
                pixels[offset + 3] = 255;
            }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }

    private static Color Pixel(BitmapSource bitmap, int x, int y)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        converted.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }
}
