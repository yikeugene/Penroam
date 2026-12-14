using System.Windows;
using Moye.Controls;
using Moye.Models;

namespace Moye;

/// <summary>Optional Pen gestures: scribble to erase and circle, then tap, to select.</summary>
public partial class MainWindow
{
    private void PenGestureChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        CommitEditors();
        foreach (var editor in _editors.Values)
        {
            editor.ScribbleToErase = ScribbleEraseToggle.IsChecked == true;
            editor.CircleToSelect = CircleSelectToggle.IsChecked == true;
        }
        QueuePreferencesSave();
    }

    /// <summary>A circled selection continues with the lasso so it can be moved at once.</summary>
    private void EditorLassoRequested(object? sender, EventArgs e)
    {
        if (_tool != InkTool.Lasso) SetTool(InkTool.Lasso);
    }
}
