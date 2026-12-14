using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Moye.Controls;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye;

/// <summary>Selection arranging that needs the shell: the crop dialog and locked-image status.</summary>
public partial class MainWindow
{
    private async void EditorCropRequested(object? sender, NoteImage image)
    {
        if (sender is PageEditor editor) await CropImageAsync(editor, image);
    }

    private async Task CropImageAsync(PageEditor editor, NoteImage image)
    {
        if (ViewModel.Document is not { } document) return;
        CommitEditors();
        BitmapSource? source = null;
        await RunAsync(L.Text("Shell.OpeningImage"), async () =>
        {
            var asset = await ViewModel.Repository.GetAssetAsync(image.AssetId);
            source = await Task.Run(() =>
            {
                using var stream = new MemoryStream(asset.Bytes, false);
                var width = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
                stream.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                // The dialog only needs a screen-sized preview of the original.
                if (width > 1600) bitmap.DecodePixelWidth = 1600;
                bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                return bitmap;
            });
        });
        // The page or notebook may have changed while the image loaded.
        if (source is null || !ReferenceEquals(document, ViewModel.Document) || !_editors.ContainsValue(editor) || !editor.Page.Images.Contains(image)) return;
        var dialog = new ImageCropDialog(this, source, new Rect(image.CropX, image.CropY, image.CropWidth, image.CropHeight));
        if (dialog.ShowDialog() == true && editor.SetImageCrop(image, dialog.SelectedCrop)) ViewModel.SetStatus("Shell.ImageCropped");
    }

    private void CropSelectedImage()
    {
        if (CurrentEditor is { SelectedImage: { } image } editor) _ = CropImageAsync(editor, image);
    }

    private void LockSelectedImages()
    {
        if (CurrentEditor?.LockSelectedImages() is > 0) ViewModel.SetStatus("Shell.ImagesLocked");
    }

    private void UnlockPageImages()
    {
        if (CurrentEditor?.UnlockAllImages() is > 0) ViewModel.SetStatus("Shell.ImagesUnlocked");
    }
}
