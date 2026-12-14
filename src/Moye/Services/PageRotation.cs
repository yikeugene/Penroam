using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using Moye.Models;

namespace Moye.Services;

/// <summary>
/// Turns an ordinary page a quarter turn: its size swaps and every stored coordinate,
/// the paper guides and the extended-paper region turn with it. PDF and practice pages
/// keep their source orientation and are not rotated here.
/// </summary>
public static class PageRotation
{
    public static bool CanRotate(NotePage page) =>
        page.Pdf is null && page.Practice is null && double.IsFinite(page.Width) && double.IsFinite(page.Height) && page.Width > 0 && page.Height > 0;

    /// <summary>Maps the current page onto the turned page, whose width is the old height.</summary>
    public static Matrix Transform(double width, double height, bool clockwise) =>
        clockwise ? new Matrix(0, 1, -1, 0, height, 0) : new Matrix(0, -1, 1, 0, 0, width);

    public static bool Rotate(NotePage page, bool clockwise)
    {
        if (!CanRotate(page)) return false;
        var matrix = Transform(page.Width, page.Height, clockwise);
        var turn = clockwise ? 90 : -90;
        if (page.InkData.Length > 0)
        {
            var strokes = new StrokeCollection(new MemoryStream(page.InkData, false));
            strokes.Transform(matrix, false);
            using var stream = new MemoryStream();
            strokes.Save(stream);
            // A new array: history and pending saves keep the old snapshot.
            page.InkData = stream.ToArray();
        }
        foreach (var text in page.Texts)
        {
            (text.X, text.Y) = TurnBox(matrix, text.X, text.Y, text.Width, text.Height);
            text.Rotation = PageAppearance.NormalizeRotation(text.Rotation + turn);
        }
        foreach (var image in page.Images)
        {
            (image.X, image.Y) = TurnBox(matrix, image.X, image.Y, image.Width, image.Height);
            image.Rotation = PageAppearance.NormalizeRotation(image.Rotation + turn);
        }
        if (page.PaperLayout is { } layout)
        {
            var region = TurnRegion(matrix, layout.X, layout.Y, layout.Width, layout.Height);
            page.PaperLayout = layout with { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
        }
        foreach (var question in page.StudyQuestions)
            if (question.Anchor is { } anchor) question.Anchor = TurnAnchor(matrix, anchor);
        if (page.ResumeHint?.Anchor is { } hint) page.ResumeHint = page.ResumeHint with { Anchor = TurnAnchor(matrix, hint) };
        page.PaperRotation = (int)PageAppearance.NormalizeRotation(page.PaperRotation + turn);
        (page.Width, page.Height) = (page.Height, page.Width);
        return true;
    }

    /// <summary>A box keeps its own size and turns about its center.</summary>
    private static (double X, double Y) TurnBox(Matrix matrix, double x, double y, double width, double height)
    {
        var center = matrix.Transform(new Point(x + width / 2, y + height / 2));
        return (center.X - width / 2, center.Y - height / 2);
    }

    private static Rect TurnRegion(Matrix matrix, double x, double y, double width, double height)
    {
        var region = new Rect(x, y, width, height);
        region.Transform(matrix);
        return region;
    }

    private static StudyAnchor TurnAnchor(Matrix matrix, StudyAnchor anchor)
    {
        var region = TurnRegion(matrix, anchor.X, anchor.Y, anchor.Width, anchor.Height);
        return anchor with { X = region.X, Y = region.Y, Width = region.Width, Height = region.Height };
    }
}
