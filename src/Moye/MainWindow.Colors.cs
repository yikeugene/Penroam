using L = Moye.Localization.LocalizationService;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Moye.Models;

namespace Moye;

/// <summary>
/// Favorite and recent ink colors beside the fixed palette. Both lists are device-local
/// writing preferences: they never change notebook content or existing strokes.
/// </summary>
public partial class MainWindow
{
    private void RefreshColorRows()
    {
        if (FavoriteColorPalette is null) return;
        var current = _color.ToString();
        FavoriteColorPalette.Children.Clear();
        foreach (var color in _preferences.FavoriteColors)
            FavoriteColorPalette.Children.Add(CreateColorSwatch(color, current, favorite: true));
        var add = new Button
        {
            Width = 44, Height = 44, Padding = new Thickness(0), Margin = new Thickness(3, 0, 3, 0),
            Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 14 },
            IsEnabled = _preferences.FavoriteColors.Count < WritingPreferences.MaximumFavoriteColors &&
                        !_preferences.FavoriteColors.Contains(current, StringComparer.Ordinal)
        };
        L.Bind(add, FrameworkElement.ToolTipProperty, "Shell.AddFavoriteColor");
        L.Bind(add, AutomationProperties.NameProperty, "Shell.AddFavoriteColor");
        add.Click += (_, _) => AddFavoriteColor();
        FavoriteColorPalette.Children.Add(add);

        RecentColorPalette.Children.Clear();
        foreach (var color in _preferences.RecentColors)
            RecentColorPalette.Children.Add(CreateColorSwatch(color, current, favorite: false));
        var recent = RecentColorPalette.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentColorsLabel.Visibility = RecentColorPalette.Visibility = recent;
    }

    private Button CreateColorSwatch(string color, string current, bool favorite)
    {
        var value = (Color)ColorConverter.ConvertFromString(color);
        var selected = string.Equals(color, current, StringComparison.Ordinal);
        var button = new Button
        {
            Width = 44, Height = 44, Padding = new Thickness(0), Margin = new Thickness(3, 0, 3, 0), Tag = color,
            BorderThickness = new Thickness(selected ? 2 : 0), BorderBrush = (Brush)FindResource("Accent"),
            Content = new Ellipse { Width = 24, Height = 24, Fill = new SolidColorBrush(value), Stroke = (Brush)FindResource("StrongStroke"), StrokeThickness = .5 }
        };
        var name = DisplayColor(value);
        L.Bind(button, FrameworkElement.ToolTipProperty, favorite ? "Shell.FavoriteColorName" : "Shell.RecentColorName", name);
        L.Bind(button, AutomationProperties.NameProperty, favorite ? "Shell.FavoriteColorName" : "Shell.RecentColorName", name);
        button.Click += (_, _) => UseRememberedColor(value, favorite);
        if (favorite)
        {
            var remove = new MenuItem();
            L.Bind(remove, HeaderedItemsControl.HeaderProperty, "Shell.RemoveFavoriteColor");
            remove.Click += (_, _) => RemoveFavoriteColor(color);
            button.ContextMenu = new ContextMenu { Items = { remove } };
        }
        return button;
    }

    private static string DisplayColor(Color color) => color.A == 255 ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : color.ToString();

    private void UseRememberedColor(Color color, bool favorite)
    {
        _color = color;
        if (_tool is InkTool.Lasso or InkTool.Text or InkTool.Select) CurrentEditor?.ApplyColorToSelection(_color);
        if (!favorite) { _preferences.RememberRecentColor(color.ToString()); QueuePreferencesSave(); }
        RememberWorkingPreset(); UpdateTool();
    }

    /// <summary>A color chosen outside the fixed palette becomes the most recent color.</summary>
    private void RememberCustomColor(Color color)
    {
        if (ColorPalette.Children.OfType<Button>().Any(button => (Color)ColorConverter.ConvertFromString((string)button.Tag) == color)) return;
        _preferences.RememberRecentColor(color.ToString());
        QueuePreferencesSave();
    }

    private void AddFavoriteColor()
    {
        if (!_preferences.AddFavoriteColor(_color.ToString())) return;
        QueuePreferencesSave(); RefreshColorRows();
    }

    private void RemoveFavoriteColor(string color)
    {
        if (_preferences.FavoriteColors.Remove(color)) { QueuePreferencesSave(); RefreshColorRows(); }
    }
}
