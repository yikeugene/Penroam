using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Moye.Controls;
using Moye.Models;
using Moye.Services;
using Moye.ViewModels;

namespace Moye.Tests;

public sealed class GuideAndPageRotationTests
{
    [Fact]
    public void RotatingAPageTurnsEveryCoordinateAndFourTurnsRestoreIt()
    {
        var ink = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(10, 20), new StylusPoint(110, 20) }) };
        var page = new NotePage
        {
            Width = 400, Height = 600, Template = PaperTemplate.Ruled, InkData = Save(ink),
            PaperLayout = new PaperPageLayout { X = 0, Y = 0, Width = 400, Height = 500 },
            Texts = [new NoteText { Id = "t", X = 50, Y = 60, Width = 100, Height = 40, Text = "A" }],
            Images = [new NoteImage { Id = "i", AssetId = "a", X = 200, Y = 300, Width = 120, Height = 80, Rotation = 30 }],
            StudyQuestions = [new StudyQuestion { Anchor = new StudyAnchor { X = 10, Y = 20, Width = 30, Height = 40 } }]
        };
        var original = page.Snapshot();
        var originalInk = page.InkData;
        var originalBytes = originalInk.ToArray();

        Assert.True(PageRotation.Rotate(page, clockwise: true));

        Assert.Equal((600, 400), (page.Width, page.Height));
        Assert.Equal(90, page.PaperRotation);
        Assert.NotSame(originalInk, page.InkData);
        Assert.Equal(originalBytes, originalInk);
        var turned = new StrokeCollection(new MemoryStream(page.InkData));
        // (x, y) → (oldHeight − y, x): the first point lands near the right edge, at the top.
        Assert.Equal(580, turned[0].StylusPoints[0].X, 1);
        Assert.Equal(10, turned[0].StylusPoints[0].Y, 1);
        Assert.Equal(90, page.Texts[0].Rotation);
        // A box turns about its center and keeps its own width and height.
        Assert.Equal((600 - 80 - 50, 100 - 20), (page.Texts[0].X, page.Texts[0].Y));
        Assert.Equal(120, page.Images[0].Rotation);
        Assert.Equal(new Rect(100, 0, 500, 400), Region(page.PaperLayout!));
        Assert.Equal(new Rect(540, 10, 40, 30), Anchor(page.StudyQuestions[0].Anchor!));

        for (var i = 0; i < 3; i++) Assert.True(PageRotation.Rotate(page, clockwise: true));
        Assert.Equal((original.Width, original.Height, 0), (page.Width, page.Height, page.PaperRotation));
        Assert.Equal(original.Texts[0].X, page.Texts[0].X, 6);
        Assert.Equal(original.Texts[0].Y, page.Texts[0].Y, 6);
        Assert.Equal(0, page.Texts[0].Rotation);
        Assert.Equal(30, page.Images[0].Rotation, 6);
        Assert.Equal(Region(original.PaperLayout!), Region(page.PaperLayout!));

        Assert.True(PageRotation.Rotate(page, clockwise: false));
        Assert.Equal(270, page.PaperRotation);
        Assert.Equal(270, page.Texts[0].Rotation);
        Assert.True(PageAppearance.IsValid(page));
        Assert.True(PaperPagePlacement.IsValid(page));
    }

    [Fact]
    public void PdfAndPracticePagesKeepTheirOrientation()
    {
        var pdf = new NotePage { Pdf = new PdfPageSource { AssetId = "p" } };
        Assert.False(PageRotation.CanRotate(pdf));
        Assert.False(PageRotation.Rotate(pdf, true));
        Assert.Equal(0, pdf.PaperRotation);
        Assert.False(PageRotation.CanRotate(new NotePage { Practice = new PracticeAttempt() }));
    }

    [Fact]
    public void RotatingThePageInTheNotebookIsOneUndoableEdit()
    {
        using var storage = new StorageTestDirectory();
        using var model = new MainViewModel(new SqliteNotebookRepository(storage.DatabasePath));
        model.ReplaceDocument(new NotebookDocument { Pages = [new NotePage { Width = 500, Height = 700, Template = PaperTemplate.Grid }] }, true);
        model.SelectedPage = model.Pages[0];
        var before = model.SelectedPage!.Page.Snapshot();

        Assert.True(model.RotatePage(clockwise: true));
        Assert.Equal((700, 500, 90), (model.SelectedPage!.Page.Width, model.SelectedPage.Page.Height, model.SelectedPage.Page.PaperRotation));
        Assert.True(model.CanUndo);
        model.Undo();
        Assert.Equal((before.Width, before.Height, 0), (model.SelectedPage!.Page.Width, model.SelectedPage.Page.Height, model.SelectedPage.Page.PaperRotation));
    }

    [Fact]
    public void RulerStrokesFollowTheEdgeTheyStartBesideAtTheCurrentZoom()
    {
        var ruler = new RulerGuide { Center = new Point(300, 300), Length = 400, Thickness = 60 };
        // The top edge is y = 270; ink of width 4 sits just outside it.
        var snap = ruler.Begin(new Point(150, 262), 1, 4);
        Assert.NotNull(snap);
        var line = snap.Outline([new Point(150, 262), new Point(220, 255), new Point(330, 268), new Point(120, 260)]);
        Assert.Equal([new Point(120, 268), new Point(330, 268)], line);
        Assert.NotNull(ruler.Begin(new Point(150, 332), 1, 4));
        Assert.Null(ruler.Begin(new Point(150, 300), 1, 4));
        Assert.Null(ruler.Begin(new Point(150, 240), 1, 4));
        // Twenty screen DIP is ten page DIP at 200% zoom.
        Assert.Null(ruler.Begin(new Point(150, 255), 2, 4));
        Assert.Null(ruler.Begin(new Point(560, 270), 1, 4));

        ruler.Angle = 90;
        var turned = ruler.Begin(new Point(330, 300), 1, 0)!.Outline([new Point(330, 250), new Point(331, 350)]);
        Assert.Equal(330, turned[0].X, 9);
        Assert.Equal(250, turned[0].Y, 9);
        Assert.Equal(350, turned[1].Y, 9);
    }

    [Fact]
    public void ProtractorRaysUseWholeDegreesAndArcsKeepTheirRadius()
    {
        var protractor = new ProtractorGuide { Center = new Point(200, 200), Radius = 100 };
        Assert.Equal(90, protractor.Reading(new Point(200, 100)), 9);
        Assert.Equal(0, protractor.Reading(new Point(300, 200)), 9);

        var ray = protractor.Begin(new Point(204, 198), 1, 2)!.Outline([new Point(204, 198), new Point(260, 120), new Point(270, 128)]);
        Assert.Equal(new Point(200, 200), ray[0]);
        var angle = Math.Atan2(200 - ray[1].Y, ray[1].X - 200) * 180 / Math.PI;
        Assert.Equal(Math.Round(angle), angle, 9);
        // The ray reaches as far as the pen went.
        Assert.Equal((new Point(270, 128) - new Point(200, 200)).Length, (ray[1] - ray[0]).Length, 9);

        var arcSnap = protractor.Begin(new Point(300, 200), 1, 2);
        Assert.NotNull(arcSnap);
        var arc = arcSnap.Outline([new Point(300, 200), new Point(271, 129), new Point(200, 101)]);
        Assert.All(arc, point => Assert.Equal(101, (point - protractor.Center).Length, 6));
        Assert.Equal(0, protractor.Reading(arc[0]), 0);
        Assert.Equal(90, protractor.Reading(arc[^1]), 0);
        // Below the baseline and away from the edge: ordinary ink.
        Assert.Null(protractor.Begin(new Point(200, 300), 1, 2));
        Assert.Null(protractor.Begin(new Point(240, 160), 1, 2));
    }

    [Fact]
    public Task APenStrokeAlongTheRulerIsCommittedAsItsStraightEdge() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 800, Height = 800 };
        var editor = new PageEditor(page, _ => throw new InvalidOperationException());
        editor.SetTool(InkTool.Pen, Colors.DarkGreen, 2);
        editor.ShowRuler = true;
        var ruler = editor.Ruler!;
        ruler.Center = new Point(400, 400); ruler.Angle = 0; ruler.Thickness = 60; ruler.Length = 500;
        var canvas = editor.InkCanvas;
        var samples = new StylusPointCollection { new StylusPoint(200, 366, .5f), new StylusPoint(300, 362, .7f), new StylusPoint(420, 369, .6f) };
        Assert.True((bool)typeof(PenInkCanvas).GetMethod("BeginGuide", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(canvas, [new StylusPointCollection { samples[0] }, null])!);
        typeof(PenInkCanvas).GetMethod("TrackGuide", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(canvas, [new StylusPointCollection { samples[1], samples[2] }]);
        Assert.NotNull(canvas.StraightLinePreview);

        var native = new Stroke(samples.Clone(), canvas.DefaultDrawingAttributes.Clone());
        canvas.Strokes.Add(native);
        typeof(PenInkCanvas).GetMethod("OnStrokeCollected", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(canvas, [new InkCanvasStrokeCollectedEventArgs(native)]);

        var saved = Assert.Single(new StrokeCollection(new MemoryStream(page.InkData)));
        Assert.Equal(Colors.DarkGreen, saved.DrawingAttributes.Color);
        Assert.All(saved.StylusPoints, point => Assert.InRange(point.Y, 368.9, 369.1));
        Assert.Equal(200, saved.StylusPoints[0].X, 1);
        Assert.Equal(420, saved.StylusPoints[^1].X, 1);
        Assert.Null(canvas.StraightLinePreview);

        // The guide steers only pen and highlighter strokes.
        editor.SetTool(InkTool.Shape, Colors.DarkGreen, 2);
        Assert.Null(canvas.GuideSnap!(new Point(200, 366), 1, 2));
    });

    [Fact]
    public Task GuideHandlesAreTouchSizedNamedAndHiddenFromThumbnails() => StaTests.Run(() =>
    {
        var page = new NotePage { Width = 600, Height = 800 };
        var editor = new PageEditor(page, _ => throw new InvalidOperationException()) { LayoutTransform = new ScaleTransform(2, 2) };
        editor.ShowRuler = true;
        editor.ShowProtractor = true;
        var handles = Descendants<Thumb>(editor).ToArray();
        Assert.Equal(4, handles.Length);
        Assert.All(handles, handle =>
        {
            Assert.True(handle.Width >= 44 && handle.Height >= 44);
            Assert.Equal(.5, Assert.IsType<ScaleTransform>(handle.LayoutTransform).ScaleX);
            Assert.False(string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(handle)));
        });
        editor.PlaceGuides(new Point(300, 300));
        Assert.Equal(new Point(300, 180), editor.Ruler!.Center);
        Assert.Equal(new Point(300, 460), editor.Protractor!.Center);

        var withGuides = editor.CreateThumbnailBitmap(120);
        editor.ShowRuler = false; editor.ShowProtractor = false;
        Assert.Empty(Descendants<Thumb>(editor));
        Assert.Equal(Pixels(editor.CreateThumbnailBitmap(120)), Pixels(withGuides));
    });

    private static Rect Region(PaperPageLayout layout) => new(layout.X, layout.Y, layout.Width, layout.Height);
    private static Rect Anchor(StudyAnchor anchor) => new(anchor.X, anchor.Y, anchor.Width, anchor.Height);

    private static byte[] Save(StrokeCollection strokes)
    {
        using var stream = new MemoryStream();
        strokes.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Pixels(System.Windows.Media.Imaging.BitmapSource bitmap)
    {
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
