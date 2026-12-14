using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Paper size, orientation, color and guide spacing beside the template choice.</summary>
public sealed class PaperOptionsPanel : UserControl
{
    private static readonly double[] SpacingMillimeters = [4, 5, 6, 7, 8, 9, 10, 12];
    private static readonly string[] ColorKeys = ["White", "Ivory", "Green", "Gray", "Slate", "Dark"];
    private readonly ComboBox _size = new() { MinHeight = 44, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly RadioButton _portrait;
    private readonly RadioButton _landscape;
    private readonly Dictionary<string, RadioButton> _colors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ComboBox _spacing = new() { MinHeight = 44, MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sizeHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    private Size _customSize;
    private bool _loading;

    public event EventHandler? OptionsChanged;

    public PaperOptionsPanel()
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _size.SelectionChanged += (_, _) => Raise();
        L.Bind(_size, AutomationProperties.NameProperty, "Controls.PaperOptions.Size");
        var orientation = new StackPanel { Orientation = Orientation.Horizontal };
        var group = $"PaperOrientation_{Guid.NewGuid():N}";
        _portrait = Choice(group, "Controls.PaperOptions.Portrait", OrientationIcon(false));
        _landscape = Choice(group, "Controls.PaperOptions.Landscape", OrientationIcon(true));
        orientation.Children.Add(_portrait);
        orientation.Children.Add(_landscape);
        var sizeBlock = new StackPanel();
        sizeBlock.Children.Add(_size);
        var colors = new WrapPanel();
        var colorGroup = $"PaperColor_{Guid.NewGuid():N}";
        for (var index = 0; index < PageAppearance.PaperColors.Count; index++)
        {
            var color = PageAppearance.PaperColors[index];
            var swatch = new Ellipse
            {
                Width = 24, Height = 24, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
                Stroke = new SolidColorBrush(Color.FromRgb(200, 208, 201)), StrokeThickness = 1
            };
            var nameKey = $"Controls.PaperOptions.Color.{ColorKeys[index]}";
            var choice = new RadioButton
            {
                GroupName = colorGroup, Content = swatch, Width = 44, Height = 44, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 6),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Style = PaperTemplatePicker.ChoiceStyle(), Tag = color
            };
            L.Bind(choice, ToolTipProperty, nameKey);
            System.Windows.Data.BindingOperations.SetBinding(choice, AutomationProperties.NameProperty, L.FormatBinding("Controls.PaperOptions.ColorAccessible", L.Binding(nameKey)));
            choice.Checked += (_, _) => Raise();
            _colors[color] = choice;
            colors.Children.Add(choice);
        }
        _spacing.SelectionChanged += (_, _) => Raise();
        L.Bind(_spacing, AutomationProperties.NameProperty, "Controls.PaperOptions.Spacing");

        AddRow(grid, "Controls.PaperOptions.Size", sizeBlock);
        AddRow(grid, "Controls.PaperOptions.Orientation", orientation);
        var hintRow = new StackPanel(); hintRow.Children.Add(_sizeHint);
        Grid.SetRow(hintRow, grid.RowDefinitions.Count); Grid.SetColumn(hintRow, 1);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.Children.Add(hintRow);
        AddRow(grid, "Controls.PaperOptions.Color", colors);
        AddRow(grid, "Controls.PaperOptions.Spacing", _spacing);
        Content = grid;
        _sizeHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedInk");
        L.Bind(_sizeHint, TextBlock.TextProperty, "Controls.PaperOptions.SizeLocked");
        Load(PaperSetup.From(new NotePage()), true);
    }

    public bool CanChangeSize => _size.IsEnabled;

    /// <summary>Shows the paper being edited; size and orientation are fixed unless the page may resize.</summary>
    public void Load(PaperSetup setup, bool canChangeSize)
    {
        _loading = true;
        try
        {
            var (kind, landscape) = PaperSizes.Match(setup.Width, setup.Height);
            _customSize = new Size(setup.Width, setup.Height);
            _size.Items.Clear();
            foreach (var standard in PaperSizes.Standard) _size.Items.Add(new ComboBoxItem { Content = L.Text($"Controls.PaperOptions.{standard}"), Tag = standard, MinHeight = 44 });
            if (kind == PaperSizeKind.Custom)
                _size.Items.Add(new ComboBoxItem
                {
                    Tag = PaperSizeKind.Custom, MinHeight = 44,
                    Content = L.Text("Controls.PaperOptions.CustomSize", Millimeters(setup.Width), Millimeters(setup.Height))
                });
            _size.SelectedItem = _size.Items.Cast<ComboBoxItem>().First(item => (PaperSizeKind)item.Tag == kind);
            _portrait.IsChecked = !landscape;
            _landscape.IsChecked = landscape;
            _size.IsEnabled = _portrait.IsEnabled = _landscape.IsEnabled = canChangeSize;
            _sizeHint.Visibility = canChangeSize ? Visibility.Collapsed : Visibility.Visible;

            var color = setup.StoredColor ?? PageAppearance.PaperColors[0];
            if (!_colors.ContainsKey(color)) color = PageAppearance.PaperColors[0];
            foreach (var (value, choice) in _colors) choice.IsChecked = string.Equals(value, color, StringComparison.OrdinalIgnoreCase);

            _spacing.Items.Clear();
            _spacing.Items.Add(new ComboBoxItem { Content = L.Text("Controls.PaperOptions.DefaultSpacing"), Tag = 0d, MinHeight = 44 });
            foreach (var millimeters in SpacingMillimeters)
                _spacing.Items.Add(new ComboBoxItem { Content = L.Text("Controls.PaperOptions.SpacingValue", millimeters.ToString("0.#", CultureInfo.CurrentCulture)), Tag = millimeters * PaperSizes.DipPerMillimeter, MinHeight = 44 });
            var spacing = setup.Spacing;
            if (spacing > 0 && !SpacingMillimeters.Any(mm => Math.Abs(mm * PaperSizes.DipPerMillimeter - spacing) < .01))
                _spacing.Items.Add(new ComboBoxItem { Content = L.Text("Controls.PaperOptions.SpacingValue", (spacing / PaperSizes.DipPerMillimeter).ToString("0.#", CultureInfo.CurrentCulture)), Tag = spacing, MinHeight = 44 });
            _spacing.SelectedItem = _spacing.Items.Cast<ComboBoxItem>().MinBy(item => Math.Abs((double)item.Tag - spacing));
        }
        finally { _loading = false; }
    }

    /// <summary>The chosen paper for <paramref name="template"/>.</summary>
    public PaperSetup Setup(PaperTemplate template)
    {
        var kind = _size.SelectedItem is ComboBoxItem { Tag: PaperSizeKind selected } ? selected : PaperSizeKind.A4;
        var landscape = _landscape.IsChecked == true;
        var size = kind == PaperSizeKind.Custom
            ? (landscape == _customSize.Width > _customSize.Height ? _customSize : new Size(_customSize.Height, _customSize.Width))
            : PaperSizes.Of(kind, landscape);
        var color = _colors.FirstOrDefault(pair => pair.Value.IsChecked == true).Key;
        var spacing = _spacing.SelectedItem is ComboBoxItem { Tag: double value } ? value : 0;
        return new PaperSetup(template, size.Width, size.Height, color, spacing);
    }

    private void Raise()
    {
        if (!_loading) OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string Millimeters(double dip) => Math.Round(dip / PaperSizes.DipPerMillimeter).ToString("0", CultureInfo.CurrentCulture);

    private RadioButton Choice(string group, string key, UIElement icon)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(icon);
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        L.Bind(text, TextBlock.TextProperty, key);
        content.Children.Add(text);
        var choice = new RadioButton
        {
            GroupName = group, Content = content, MinHeight = 44, MinWidth = 104, Padding = new Thickness(10, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center, Style = PaperTemplatePicker.ChoiceStyle()
        };
        L.Bind(choice, AutomationProperties.NameProperty, key);
        choice.Checked += (_, _) => Raise();
        return choice;
    }

    private static UIElement OrientationIcon(bool landscape) => new Rectangle
    {
        Width = landscape ? 22 : 16, Height = landscape ? 16 : 22, RadiusX = 2, RadiusY = 2,
        Stroke = new SolidColorBrush(Color.FromRgb(91, 112, 134)), StrokeThickness = 1.5, Fill = Brushes.White
    };

    private static void AddRow(Grid grid, string labelKey, UIElement content)
    {
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        L.Bind(label, TextBlock.TextProperty, labelKey);
        Grid.SetRow(label, row);
        grid.Children.Add(label);
        if (content is FrameworkElement element) element.Margin = new Thickness(0, 4, 0, 4);
        Grid.SetRow(content, row); Grid.SetColumn(content, 1);
        grid.Children.Add(content);
        AutomationProperties.SetLabeledBy(content, label);
    }
}
