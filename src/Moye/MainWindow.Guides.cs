using System.Windows;
using Moye.Controls;

namespace Moye;

/// <summary>Ruler and protractor: drawing aids shown over the pages, never saved.</summary>
public partial class MainWindow
{
    private void GuideToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        CommitEditors();
        foreach (var editor in _editors.Values) ApplyGuides(editor);
        // Guides steer pen and highlighter strokes, so showing one picks up the pen.
        if (sender is System.Windows.Controls.CheckBox { IsChecked: true } && _tool is not (Models.InkTool.Pen or Models.InkTool.Highlighter)) SetTool(Models.InkTool.Pen);
        // A newly shown guide starts in the middle of what the writer can see.
        if (sender is FrameworkElement { IsLoaded: true } && CurrentEditor is { } current && Viewport.ActualWidth > 0)
            current.PlaceGuides(Viewport.TranslatePoint(new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2), current));
    }

    private void ApplyGuides(PageEditor editor)
    {
        editor.ShowRuler = RulerToggle.IsChecked == true;
        editor.ShowProtractor = ProtractorToggle.IsChecked == true;
    }
}
