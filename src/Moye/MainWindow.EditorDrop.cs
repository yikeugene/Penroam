using L = Moye.Localization.LocalizationService;
using System.IO;
using System.Windows;
using Moye.Controls;
using Moye.Services;

namespace Moye;

public enum EditorDropKind { None, Images, Document }

/// <summary>
/// Files dragged from File Explorer onto the open notebook: PNG/JPEG images land where
/// they are dropped; a single PDF or Office document opens the normal import preview.
/// </summary>
public partial class MainWindow
{
    public const int MaximumDroppedImages = 20;

    private void InitializeEditorDrop()
    {
        Viewport.AllowDrop = true;
        Viewport.PreviewDragEnter += EditorDragOver;
        Viewport.PreviewDragOver += EditorDragOver;
        Viewport.PreviewDrop += EditorDrop;
    }

    private bool CanAcceptEditorDrop => _ready && !_closing && !ViewModel.IsBusy && ViewModel.IsEditorVisible && ViewModel.Document is not null && !AnyPenDown;

    public static bool IsDroppableImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// <summary>Images may arrive together; a document is imported on its own. Mixed or unknown files are refused.</summary>
    public static EditorDropKind ClassifyDrop(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return EditorDropKind.None;
        if (files.Count <= MaximumDroppedImages && files.All(IsDroppableImage)) return EditorDropKind.Images;
        return files.Count == 1 && DocumentImportService.IsSupported(files[0]) ? EditorDropKind.Document : EditorDropKind.None;
    }

    private static bool TryGetDroppedFiles(DragEventArgs e, out string[] files)
    {
        files = e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths.Where(File.Exists).ToArray() : [];
        return files.Length > 0;
    }

    private void EditorDragOver(object sender, DragEventArgs e)
    {
        e.Effects = CanAcceptEditorDrop && (e.AllowedEffects & DragDropEffects.Copy) != 0 && TryGetDroppedFiles(e, out var files)
            && ClassifyDrop(files) != EditorDropKind.None ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void EditorDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!CanAcceptEditorDrop || !TryGetDroppedFiles(e, out var files)) return;
        switch (ClassifyDrop(files))
        {
            case EditorDropKind.Images:
                var position = DropPosition(e);
                await RunAsync(L.M("Core.InsertingImage"), async () =>
                {
                    for (var index = 0; index < files.Length; index++)
                    {
                        var file = files[index];
                        var bytes = await AttachmentLimits.ReadAllBytesAsync(file);
                        var type = Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                        // Several images fan out slightly so none hides another.
                        var offset = new Vector(index * 24, index * 24);
                        await InsertImageAtAsync(bytes, Path.GetFileName(file), type, position is { } point ? point + offset : null);
                    }
                });
                break;
            case EditorDropKind.Document:
                await ImportDocumentFileAsync(files[0]);
                break;
        }
    }

    /// <summary>Selects the page under the drop point and returns that point in page coordinates.</summary>
    private Point? DropPosition(DragEventArgs e)
    {
        foreach (var editor in _editors.Values)
        {
            if (!editor.IsLoaded || editor.ActualWidth <= 0) continue;
            var point = e.GetPosition(editor);
            if (point.X < 0 || point.Y < 0 || point.X > editor.ActualWidth || point.Y > editor.ActualHeight) continue;
            var page = ViewModel.Pages.FirstOrDefault(candidate => ReferenceEquals(candidate.Page, editor.Page));
            if (page is null) continue;
            if (!ReferenceEquals(page, ViewModel.SelectedPage)) ViewModel.SelectedPage = page;
            return point;
        }
        return null;
    }
}
