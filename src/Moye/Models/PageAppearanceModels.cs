using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;

namespace Moye.Models;

// Format 6 fields. Pages and objects saved by format 5 and earlier load with these
// defaults: white, template-spaced, upright paper and upright, whole, unlocked objects.
public sealed partial class NotePage
{
    /// <summary>#RRGGBB paper color. Null keeps the original white paper.</summary>
    public string? PaperColor { get; set; }
    /// <summary>Ruling, grid and dot spacing in DIP. Zero keeps each template's own spacing.</summary>
    public double PaperSpacing { get; set; }
    /// <summary>Clockwise turn of the paper guides after the page itself was rotated: 0, 90, 180 or 270.</summary>
    public int PaperRotation { get; set; }
}

public sealed partial record NoteText
{
    /// <summary>Clockwise degrees about the box center, in [0, 360).</summary>
    public double Rotation { get; set; }
    /// <summary>Objects and strokes sharing a group id are selected and moved together.</summary>
    public string? GroupId { get; set; }
}

public sealed partial record NoteImage
{
    /// <summary>Clockwise degrees about the frame center, in [0, 360).</summary>
    public double Rotation { get; set; }
    // The visible part of the original picture, as fractions of its size. The asset is never changed.
    public double CropX { get; set; }
    public double CropY { get; set; }
    public double CropWidth { get; set; } = 1;
    public double CropHeight { get; set; } = 1;
    /// <summary>A locked image stays put: lasso, select and typing tools pass over it.</summary>
    public bool Locked { get; set; }
    public string? GroupId { get; set; }
}

public static class PageAppearance
{
    public const double MinimumSpacing = 8;
    public const double MaximumSpacing = 160;
    public const double MinimumCropFraction = .01;
    public static readonly Color White = Colors.White;

    /// <summary>Suggested paper colors: white, ivory, pale green, light gray, slate and dark.</summary>
    public static IReadOnlyList<string> PaperColors { get; } = ["#FFFFFF", "#FBF6E9", "#EEF5EC", "#F1F2F4", "#3A4148", "#1E2125"];

    public static Color PaperColor(NotePage page) => ParsePaperColor(page.PaperColor);

    public static Color ParsePaperColor(string? color)
    {
        if (!NotebookAppearance.IsValidColor(color)) return White;
        return (Color)ColorConverter.ConvertFromString(color);
    }

    /// <summary>Dark paper uses lighter guides so ruling stays visible without overpowering ink.</summary>
    public static bool IsDark(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B) < .18;

    private static double Linear(byte channel)
    {
        var value = channel / 255d;
        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
    }

    public static double NormalizeRotation(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        var normalized = degrees % 360;
        if (normalized < 0) normalized += 360;
        // Values like 359.9999999 from accumulated drags round to upright.
        return Math.Abs(normalized - 360) < 1e-7 || Math.Abs(normalized) < 1e-7 ? 0 : normalized;
    }

    public static bool IsValidRotation(double degrees) => double.IsFinite(degrees) && degrees >= 0 && degrees < 360;

    public static bool IsValidGroupId(string? id) => id is null || id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public static bool IsCropped(NoteImage image) => image.CropX > 0 || image.CropY > 0 || image.CropWidth < 1 || image.CropHeight < 1;

    public static bool IsValidCrop(NoteImage image) =>
        double.IsFinite(image.CropX) && double.IsFinite(image.CropY) && double.IsFinite(image.CropWidth) && double.IsFinite(image.CropHeight)
        && image.CropX >= 0 && image.CropY >= 0 && image.CropWidth >= MinimumCropFraction && image.CropHeight >= MinimumCropFraction
        && image.CropX + image.CropWidth <= 1 + 1e-9 && image.CropY + image.CropHeight <= 1 + 1e-9;

    /// <summary>Rotation about the item's center, in page coordinates; identity when upright.</summary>
    public static Matrix ItemRotation(double x, double y, double width, double height, double rotation)
    {
        var matrix = Matrix.Identity;
        if (rotation != 0) matrix.RotateAt(rotation, x + width / 2, y + height / 2);
        return matrix;
    }

    public static Matrix ItemRotation(NoteText text) => ItemRotation(text.X, text.Y, text.Width, text.Height, text.Rotation);
    public static Matrix ItemRotation(NoteImage image) => ItemRotation(image.X, image.Y, image.Width, image.Height, image.Rotation);

    /// <summary>
    /// Where the whole source image is drawn so its crop region fills the placement.
    /// Clip to the placement rectangle when drawing it; the asset is never modified.
    /// </summary>
    public static Rect ImageSourceRect(NoteImage image)
    {
        var width = image.Width / Math.Max(MinimumCropFraction, image.CropWidth);
        var height = image.Height / Math.Max(MinimumCropFraction, image.CropHeight);
        return new Rect(image.X - image.CropX * width, image.Y - image.CropY * height, width, height);
    }

    /// <summary>The page-space bounds an item covers after rotation.</summary>
    public static Rect RotatedBounds(double x, double y, double width, double height, double rotation)
    {
        var rect = new Rect(x, y, width, height);
        if (rotation == 0) return rect;
        var matrix = ItemRotation(x, y, width, height, rotation);
        var bounds = Rect.Empty;
        foreach (var corner in new[] { rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft }) bounds.Union(matrix.Transform(corner));
        return bounds;
    }

    public static bool IsValid(NotePage page) =>
        (page.PaperColor is null || NotebookAppearance.IsValidColor(page.PaperColor))
        && double.IsFinite(page.PaperSpacing) && (page.PaperSpacing == 0 || page.PaperSpacing is >= MinimumSpacing and <= MaximumSpacing)
        && page.PaperRotation is 0 or 90 or 180 or 270
        && (page.Texts is null || page.Texts.All(text => text is null || IsValidRotation(text.Rotation) && IsValidGroupId(text.GroupId)))
        && (page.Images is null || page.Images.All(image => image is null || IsValidRotation(image.Rotation) && IsValidCrop(image) && IsValidGroupId(image.GroupId)));
}

/// <summary>Group membership of ink strokes, stored inside the ISF snapshot.</summary>
public static class InkGroups
{
    public static readonly Guid PropertyId = new("6f1d5d3a-8b2e-4c55-9e0b-3d1c8a7f42b1");

    public static string? Get(Stroke stroke) =>
        stroke.ContainsPropertyData(PropertyId) && stroke.GetPropertyData(PropertyId) is string id && PageAppearance.IsValidGroupId(id) ? id : null;

    public static void Set(Stroke stroke, string? id)
    {
        if (id is null) { if (stroke.ContainsPropertyData(PropertyId)) stroke.RemovePropertyData(PropertyId); }
        else stroke.AddPropertyData(PropertyId, id);
    }
}
