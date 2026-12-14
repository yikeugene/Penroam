using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Models;

namespace Moye.Controls;

/// <summary>
/// Shows the crop region of an image stretched over its frame. The whole source stays
/// loaded, so changing the crop never re-reads or alters the original asset.
/// </summary>
internal sealed class CroppedImageView : FrameworkElement
{
    private BitmapSource? _source;
    private Rect _crop = new(0, 0, 1, 1);

    public CroppedImageView() { SnapsToDevicePixels = true; ClipToBounds = true; }

    public BitmapSource? Source
    {
        get => _source;
        set { _source = value; InvalidateVisual(); }
    }

    /// <summary>The visible part of the source as fractions of its width and height.</summary>
    public Rect Crop
    {
        get => _crop;
        set { _crop = value; InvalidateVisual(); }
    }

    public void ShowCrop(NoteImage image) => Crop = new Rect(image.CropX, image.CropY, image.CropWidth, image.CropHeight);

    protected override void OnRender(DrawingContext context)
    {
        if (_source is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        var width = ActualWidth / Math.Max(PageAppearance.MinimumCropFraction, _crop.Width);
        var height = ActualHeight / Math.Max(PageAppearance.MinimumCropFraction, _crop.Height);
        context.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        context.DrawImage(_source, new Rect(-_crop.X * width, -_crop.Y * height, width, height));
        context.Pop();
    }
}
