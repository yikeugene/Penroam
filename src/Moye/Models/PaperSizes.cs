using System.IO;
using System.Windows;
using System.Windows.Ink;

namespace Moye.Models;

public enum PaperSizeKind { A4, A5, B5, Letter, Custom }

/// <summary>Paper sizes offered for new and blank pages, in 96-DPI page DIP.</summary>
public static class PaperSizes
{
    public const double DipPerMillimeter = 96 / 25.4;
    private const double Tolerance = .5;

    public static IReadOnlyList<PaperSizeKind> Standard { get; } = [PaperSizeKind.A4, PaperSizeKind.A5, PaperSizeKind.B5, PaperSizeKind.Letter];

    /// <summary>Portrait size; landscape swaps the sides.</summary>
    public static Size Of(PaperSizeKind kind, bool landscape)
    {
        var portrait = kind switch
        {
            PaperSizeKind.A5 => new Size(148 * DipPerMillimeter, 210 * DipPerMillimeter),
            PaperSizeKind.B5 => new Size(176 * DipPerMillimeter, 250 * DipPerMillimeter),
            PaperSizeKind.Letter => new Size(8.5 * 96, 11 * 96),
            _ => new Size(793.700787, 1122.519685)
        };
        return landscape ? new Size(portrait.Height, portrait.Width) : portrait;
    }

    public static (PaperSizeKind Kind, bool Landscape) Match(double width, double height)
    {
        var landscape = width > height + Tolerance;
        foreach (var kind in Standard)
        {
            var size = Of(kind, landscape);
            if (Math.Abs(size.Width - width) <= Tolerance && Math.Abs(size.Height - height) <= Tolerance) return (kind, landscape);
        }
        return (PaperSizeKind.Custom, landscape);
    }

    /// <summary>Pages without ink, text, images, a PDF or an extended canvas may change size.</summary>
    public static bool CanResize(NotePage page)
    {
        if (page.Pdf is not null || page.PaperLayout is not null || page.Texts.Count > 0 || page.Images.Count > 0 || page.Practice is not null) return false;
        if (page.InkData.Length == 0) return true;
        try { return new StrokeCollection(new MemoryStream(page.InkData, false)).Count == 0; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException) { return false; }
    }
}

/// <summary>A paper choice from the paper picker. Spacing zero keeps the template's own spacing.</summary>
public sealed record PaperSetup(PaperTemplate Template, double Width, double Height, string? Color, double Spacing)
{
    public static PaperSetup From(NotePage page) => new(page.Template, page.Width, page.Height, page.PaperColor, page.PaperSpacing);

    /// <summary>White stays the legacy null color, so untouched pages keep their original JSON.</summary>
    public string? StoredColor => Color is null || string.Equals(Color, "#FFFFFF", StringComparison.OrdinalIgnoreCase) ? null : Color.ToUpperInvariant();
}
