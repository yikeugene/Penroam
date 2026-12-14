using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Moye.Controls;
using Moye.Models;

namespace Moye;

/// <summary>
/// The Shape tool: one toolbar button whose popup chooses the shape and the drawing
/// guides. Shapes use the current pen color and width and are stored as ordinary ink.
/// </summary>
public partial class MainWindow
{
    private bool _shapePopupDismissedOnButton;

    private void ShapeToolClick(object sender, RoutedEventArgs e)
    {
        var trigger = (Button)sender;
        if (_tool != InkTool.Shape)
        {
            SetTool(InkTool.Shape);
            _shapePopupDismissedOnButton = false;
            return;
        }
        // A second press opens the shape choices; pressing again closes them.
        var close = ShapeSettingsPopup.IsOpen || _shapePopupDismissedOnButton;
        _shapePopupDismissedOnButton = false;
        CloseSettingsPopups();
        PlaceWritingPopup(ShapeSettingsPopup, trigger);
        UpdateShapeUi();
        ShapeSettingsPopup.IsOpen = !close;
    }

    private void ShapePopupClosed(object? sender, EventArgs e)
    {
        // StaysOpen=False closes the popup before its trigger receives Click.
        var trigger = ShapeSettingsPopup.PlacementTarget as FrameworkElement ?? ShapeButton;
        var stylus = Stylus.CurrentStylusDevice;
        var pointer = stylus is { InAir: false } ? stylus.GetPosition(trigger) : Mouse.GetPosition(trigger);
        _shapePopupDismissedOnButton = (Mouse.LeftButton == MouseButtonState.Pressed || stylus is { InAir: false }) &&
            new Rect(trigger.RenderSize).Contains(pointer);
    }

    private void ShapeKindClick(object sender, RoutedEventArgs e)
    {
        SetShapeKind(Enum.Parse<ShapeKind>((string)((Button)sender).Tag));
        ShapeSettingsPopup.IsOpen = false;
        if (_tool != InkTool.Shape) SetTool(InkTool.Shape);
    }

    private void SetShapeKind(ShapeKind kind)
    {
        if (!Enum.IsDefined(kind)) return;
        _preferences.ShapeKind = kind;
        foreach (var editor in _editors.Values) editor.ShapeKind = kind;
        QueuePreferencesSave();
        UpdateShapeUi();
    }

    /// <summary>The Shape buttons show the chosen shape; the picker marks it.</summary>
    private void UpdateShapeUi()
    {
        if (ShapeKindPicker is null) return;
        var kind = _preferences.ShapeKind;
        foreach (var button in ShapeKindPicker.Children.OfType<Button>())
        {
            var selected = (string)button.Tag == kind.ToString();
            button.Background = selected ? (Brush)FindResource("AccentSoft") : Brushes.Transparent;
            button.BorderBrush = selected ? (Brush)FindResource("Accent") : (Brush)FindResource("StrongStroke");
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            if (selected && button.Content is StackPanel { Children: [System.Windows.Shapes.Path icon, ..] })
            {
                ShapeButtonIcon.Data = icon.Data;
                FocusShapeButtonIcon.Data = icon.Data;
            }
        }
    }
}
