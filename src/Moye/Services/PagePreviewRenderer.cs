using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Controls;
using Moye.Models;

namespace Moye.Services;

/// <summary>Draws a bounded, read-only page image including annotations; does not create an editable canvas.</summary>
public sealed class PagePreviewRenderer(IPdfService pdf, Func<string, Task<AssetData>> loadAsset)
{
    /// <summary>Largest decoded width for a preview image.</summary>
    public const int PreviewImagePixels = 1600;

    public async Task<BitmapSource> RenderAsync(NotePage original, double width, CancellationToken cancellationToken = default)
    {
        var page = original.Snapshot();
        var scale = Math.Min(Math.Clamp(width, 48, 1600) / page.Width,
            Math.Min(2200 / page.Height, Math.Sqrt(3_000_000d / (page.Width * page.Height))));
        var background = await pdf.RenderAsync(page, scale, cancellationToken);
        var images = await LoadImagesAsync(page, scale, PreviewImagePixels, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            DrawPage(dc, page, background, images);
            dc.Pop();
        }
        var result = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(page.Width * scale)),
            Math.Max(1, (int)Math.Ceiling(page.Height * scale)), 96, 96, PixelFormats.Pbgra32);
        result.Render(visual); result.Freeze(); return result;
    }

    /// <summary>The PDF background at <paramref name="scale"/> device pixels per page DIP, or null for paper, which draws as vectors.</summary>
    public async Task<BitmapSource?> RenderPdfBackgroundAsync(NotePage page, double scale, CancellationToken cancellationToken = default)
        => page.Pdf is null ? null : await pdf.RenderAsync(page, scale, cancellationToken);

    /// <summary>
    /// Decodes the page's images for drawing at <paramref name="scale"/> device pixels per page DIP,
    /// never larger than their original pixels or <paramref name="maximumPixels"/>.
    /// </summary>
    public async Task<IReadOnlyList<(NoteImage Placement, BitmapSource Image)>> LoadImagesAsync(NotePage page, double scale,
        int maximumPixels, CancellationToken cancellationToken = default)
    {
        var images = new List<(NoteImage Placement, BitmapSource Image)>();
        foreach (var image in page.Images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var asset = await loadAsset(image.AssetId);
            using var stream = new MemoryStream(asset.Bytes, false);
            var original = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
            stream.Position = 0;
            var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = Math.Clamp((int)Math.Ceiling(PageAppearance.ImageSourceRect(image).Width * scale), 1, Math.Max(1, Math.Min(original, maximumPixels)));
            bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
            images.Add((image, bitmap));
        }
        return images;
    }

    /// <summary>
    /// Draws a page in page DIP. Without a background bitmap, paper is drawn as vectors,
    /// so ink, text and guides stay sharp at any zoom.
    /// </summary>
    public static void DrawPage(DrawingContext dc, NotePage page, BitmapSource? background,
        IReadOnlyList<(NoteImage Placement, BitmapSource Image)> images)
    {
        var bounds = new Rect(0, 0, page.Width, page.Height);
        dc.PushClip(new RectangleGeometry(bounds));
        dc.DrawRectangle(Brushes.White, null, bounds);
        if (background is not null) dc.DrawImage(background, PageExtensionService.GetPdfBounds(page));
        else if (page.Pdf is null) PaperPattern.Draw(dc, page.Template, page.Width, page.Height, page.PaperLayout, PaperStyle.Of(page));
        foreach (var (placement, picture) in images)
        {
            // Rotated about its center and clipped to its crop, as in the editor.
            dc.PushTransform(new MatrixTransform(PageAppearance.ItemRotation(placement)));
            dc.PushClip(new RectangleGeometry(new Rect(placement.X, placement.Y, placement.Width, placement.Height)));
            dc.DrawImage(picture, PageAppearance.ImageSourceRect(placement));
            dc.Pop(); dc.Pop();
        }
        foreach (var text in page.Texts)
        {
            if (string.IsNullOrEmpty(text.Text)) continue;
            dc.PushTransform(new MatrixTransform(PageAppearance.ItemRotation(text)));
            var formatted = new FormattedText(text.Text, CultureInfo.GetCultureInfo("zh-HK"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily(text.FontFamily), text.Italic ? FontStyles.Italic : FontStyles.Normal,
                    text.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), text.FontSize,
                new SolidColorBrush((Color)ColorConverter.ConvertFromString(text.Color)), 1)
            {
                MaxTextWidth = NoteTextLayout.ContentWidth(text.Width), MaxTextHeight = Math.Max(1, text.Height + NoteTextLayout.LineHeight(text)),
                LineHeight = NoteTextLayout.LineHeight(text),
                TextAlignment = text.Alignment switch { NoteTextAlignment.Center => TextAlignment.Center, NoteTextAlignment.Right => TextAlignment.Right, _ => TextAlignment.Left }
            };
            dc.PushClip(new RectangleGeometry(new Rect(text.X, text.Y, text.Width, text.Height)));
            dc.DrawText(formatted, new Point(text.X + NoteTextLayout.HorizontalInset, text.Y)); dc.Pop(); dc.Pop();
        }
        if (page.InkData.Length > 0)
        {
            using var stream = new MemoryStream(page.InkData, false);
            new StrokeCollection(stream).Draw(dc);
        }
        dc.Pop();
    }
}
