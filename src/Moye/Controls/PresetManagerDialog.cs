using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Edits a private copy. Cancel never mutates active writing settings.</summary>
public sealed class PresetManagerDialog : Window
{
    private readonly ListBox _list = new() { DisplayMemberPath = nameof(WritingPreset.Name), MinWidth = 190 };
    private readonly TextBox _name = new() { MaxLength = 80, MinHeight = 44 };
    private readonly Button _color = new() { MinHeight = 44, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Border _colorSwatch = new() { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderBrush = DialogKit.StrongStroke, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
    private readonly StrokeWidthPicker _width = new();
    private readonly ComboBox _tool = new() { MinHeight = 44, ItemsSource = new[] { L.Text("Controls.Preset.Pen"), L.Text("Controls.Preset.Highlighter") } };
    private readonly TextBox _opacity = new() { MinHeight = 44, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 120 };
    private readonly CheckBox _pressure = Check(L.Text("Controls.Preset.Pressure")), _smoothing = Check(L.Text("Controls.Preset.Smoothing")), _favorite = Check(L.Text("Controls.Preset.Favorite"));
    private readonly TextBlock _error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MinHeight = 34 };
    private WritingPreset? _editing;
    private bool _loading;
    private Color _selectedColor;
    public WritingPreferences Preferences { get; }

    public PresetManagerDialog(Window owner, WritingPreferences preferences, string? focusSetting = null)
    {
        Preferences = preferences.Snapshot();
        DialogKit.Prepare(this, null, L.Text("Controls.Preset.Title"), 780, 760);
        Owner = owner; MinWidth = 600; MinHeight = 480; MaxHeight = Math.Max(500, SystemParameters.WorkArea.Height - 30);
        var body = new Grid();
        body.ColumnDefinitions.Add(new() { Width = new GridLength(250) }); body.ColumnDefinitions.Add(new() { Width = new GridLength(16) }); body.ColumnDefinitions.Add(new());
        var layout = DialogKit.Compose(this, L.Text("Controls.Preset.Heading"), L.Text("Controls.Preset.Subtitle"), body, padBody: false);
        layout.Body.Padding = new Thickness(DialogKit.Gutter, 20, 0, 0);

        // Left: the ordered pen list with its reorder, copy and delete actions.
        var left = new DockPanel();
        var actions = new WrapPanel { Margin = new Thickness(8, 6, 8, 6) };
        AddButton(actions, "\uE70E", () => Move(-1), L.Text("Controls.Preset.MoveUp"), icon: true); AddButton(actions, "\uE70D", () => Move(1), L.Text("Controls.Preset.MoveDown"), icon: true);
        AddButton(actions, "\uE8C8", Duplicate, L.Text("Controls.Common.Duplicate"), icon: true); AddButton(actions, "\uE74D", Delete, L.Text("Controls.Common.Delete"), icon: true);
        DockPanel.SetDock(actions, Dock.Bottom); left.Children.Add(actions);
        var rule = DialogKit.Divider(); rule.Margin = new Thickness(0); DockPanel.SetDock(rule, Dock.Bottom); left.Children.Add(rule);
        _list.DisplayMemberPath = null; _list.ItemTemplate = PresetRowTemplate(); _list.Padding = new Thickness(6);
        _list.ItemContainerStyle = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style);
        _list.ItemContainerStyle.Setters.Add(new Setter(MinHeightProperty, 48d));
        _list.ItemContainerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 10, 6)));
        left.Children.Add(_list);
        var listCard = DialogKit.CardBorder(left, 20); listCard.Padding = new Thickness(0); listCard.ClipToBounds = true;
        body.Children.Add(listCard);

        // Right: the selected pen, grouped the way people think about a pen.
        var form = new StackPanel { Margin = new Thickness(0, 0, DialogKit.Gutter, 4) };
        var pen = new StackPanel();
        pen.Children.Add(DialogKit.Field(L.Text("Controls.Preset.Name"), _name));
        var colorContent = new StackPanel { Orientation = Orientation.Horizontal };
        colorContent.Children.Add(_colorSwatch);
        colorContent.Children.Add(new TextBlock { Text = L.Text("Controls.Preset.ChooseColor"), VerticalAlignment = VerticalAlignment.Center });
        _color.Content = colorContent; _color.HorizontalContentAlignment = HorizontalAlignment.Left;
        System.Windows.Automation.AutomationProperties.SetName(_color, L.Text("Controls.Preset.ColorAccessible"));
        _color.Click += (_, _) => ChooseColor();
        pen.Children.Add(DialogKit.FieldPair((L.Text("Controls.Preset.Tool"), _tool, null), (L.Text("Controls.Common.Color"), _color, null)));
        _width.Margin = new Thickness(0, 16, 0, 0); pen.Children.Add(_width);
        form.Children.Add(DialogKit.Card(pen, L.Text("Controls.Preset.PenGroup")));
        form.Children.Add(DialogKit.Card(DialogKit.Field(L.Text("Controls.Preset.Opacity"), _opacity, L.Text("Controls.Preset.HighlighterHint"), 0), L.Text("Controls.Preset.InkGroup")));
        form.Children.Add(DialogKit.Card(DialogKit.Rows(_pressure, _smoothing, _favorite), L.Text("Controls.Preset.BehaviourGroup")));
        var scroll = DialogKit.Scroll(form); Grid.SetColumn(scroll, 2); body.Children.Add(scroll);

        _error.Foreground = DialogKit.Danger; _error.MinHeight = 0; _error.VerticalAlignment = VerticalAlignment.Center; _error.Margin = new Thickness(0, 0, 12, 0); _error.FontSize = 13;
        var footer = (Grid)layout.Message.Parent; footer.Children.Remove(layout.Message); Grid.SetColumn(_error, 1); footer.Children.Add(_error);
        layout.Actions.Children.Add(DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true));
        var save = DialogKit.Primary(L.Text("Controls.Preset.SaveUse"));
        save.Click += (_, _) => { if (CommitSelection()) DialogResult = true; }; layout.Actions.Children.Add(save);
        _list.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (!StoreEditor()) { _loading = true; _list.SelectedItem = _editing; _loading = false; return; }
            LoadEditor(_list.SelectedItem as WritingPreset);
        };
        _tool.SelectionChanged += (_, _) => { _opacity.IsEnabled = _tool.SelectedIndex == 0; UpdatePreview(); };
        _opacity.TextChanged += (_, _) => UpdatePreview();
        _pressure.Checked += (_, _) => UpdatePreview(); _pressure.Unchecked += (_, _) => UpdatePreview();
        _smoothing.Checked += (_, _) => UpdatePreview(); _smoothing.Unchecked += (_, _) => UpdatePreview();
        Refresh(Preferences.Presets.FirstOrDefault(p => p.Id == Preferences.LastPresetId) ?? Preferences.Presets[0]);
        Loaded += (_, _) =>
        {
            Control? focus = focusSetting switch { "Opacity" => _opacity.IsEnabled ? _opacity : _tool,
                "Pressure" => _pressure, "Smoothing" => _smoothing, "Favorite" => _favorite, _ => null };
            if (focus is not null) { focus.BringIntoView(); focus.Focus(); }
        };
    }

    private static CheckBox Check(string text) => DialogKit.Switch(text, null, false);
    private static void AddButton(Panel panel, string text, Action action, string? help = null, bool icon = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 2, 4, 2), ToolTip = help ?? text };
        if (icon && Application.Current?.TryFindResource("IconButton") is Style iconStyle) button.Style = iconStyle;
        System.Windows.Automation.AutomationProperties.SetName(button, help ?? text);
        button.Click += (_, _) => action(); panel.Children.Add(button);
    }
    /// <summary>A pen row: its colour as a dot, its name, and a star when it is a favourite.</summary>
    private static DataTemplate PresetRowTemplate()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        var dot = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse));
        dot.SetValue(WidthProperty, 18d); dot.SetValue(HeightProperty, 18d); dot.SetValue(MarginProperty, new Thickness(0, 0, 12, 0));
        dot.SetValue(System.Windows.Shapes.Shape.StrokeProperty, DialogKit.StrongStroke); dot.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty, 1d);
        dot.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(WritingPreset.Color)));
        row.AppendChild(dot);
        var star = new FrameworkElementFactory(typeof(TextBlock));
        star.SetValue(DockPanel.DockProperty, Dock.Right); star.SetValue(TextBlock.TextProperty, "\uE735");
        star.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets")); star.SetValue(TextBlock.FontSizeProperty, 12d);
        star.SetValue(TextBlock.ForegroundProperty, DialogKit.Accent); star.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var favourite = new Style(typeof(TextBlock));
        var hidden = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(WritingPreset.IsFavorite)), Value = false };
        hidden.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed)); favourite.Triggers.Add(hidden);
        star.SetValue(StyleProperty, favourite); row.AppendChild(star);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(WritingPreset.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(name);
        return new DataTemplate { VisualTree = row };
    }
    private void Refresh(WritingPreset selected)
    {
        _loading = true; _list.ItemsSource = null; _list.ItemsSource = Preferences.Presets; _list.SelectedItem = selected; _loading = false; LoadEditor(selected);
    }
    private void LoadEditor(WritingPreset? preset)
    {
        _editing = preset; if (preset is null) return;
        _loading = true;
        try
        {
            _name.Text = preset.Name;
            SetSelectedColor((Color)ColorConverter.ConvertFromString(preset.Color));
            // Keep the persisted DIP value exact; millimetres are display only.
            _width.StrokeWidth = preset.Width;
            _tool.SelectedIndex = preset.Tool == InkTool.Highlighter ? 1 : 0;
            _opacity.Text = (preset.Opacity * 100).ToString("0.######", CultureInfo.CurrentCulture);
            _pressure.IsChecked = preset.PressureSensitivity; _smoothing.IsChecked = preset.Smoothing;
            _favorite.IsChecked = preset.IsFavorite; _error.Text = "";
        }
        finally { _loading = false; }
        UpdatePreview();
    }
    private void ChooseColor()
    {
        var dialog = new ColorPickerDialog(this, _selectedColor, L.Text("Controls.Preset.ColorTitle"));
        if (dialog.ShowDialog() == true) SetSelectedColor(dialog.SelectedColor);
    }
    private void SetSelectedColor(Color color)
    {
        _selectedColor = color;
        _colorSwatch.Background = new SolidColorBrush(color);
        UpdatePreview();
    }
    private void UpdatePreview()
    {
        if (_loading || _editing is null) return;
        var highlighter = _tool.SelectedIndex == 1;
        var opacity = _editing.Opacity;
        if (double.TryParse(_opacity.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var percent) &&
            double.IsFinite(percent) && percent >= 10 && percent <= 100) opacity = percent / 100;
        _width.ConfigurePreview(_selectedColor, highlighter, highlighter ? .5 : opacity,
            _pressure.IsChecked == true, _smoothing.IsChecked == true);
    }
    private bool StoreEditor()
    {
        if (_editing is null) return true;
        if (string.IsNullOrWhiteSpace(_name.Text)) { _error.Text = L.Text("Controls.Preset.NameRequired"); return false; }
        if (!double.TryParse(_opacity.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var opacity) || !double.IsFinite(opacity) || opacity < 10 || opacity > 100)
        { _error.Text = L.Text("Controls.Preset.InvalidOpacity"); return false; }
        _editing.Name = _name.Text.Trim();
        _editing.Width = _width.StrokeWidth;
        _editing.Color = _selectedColor.ToString();
        _editing.Tool = _tool.SelectedIndex == 1 ? InkTool.Highlighter : InkTool.Pen;
        _editing.Opacity = _editing.Tool == InkTool.Highlighter ? .5 : opacity / 100;
        _editing.PressureSensitivity = _pressure.IsChecked == true; _editing.Smoothing = _smoothing.IsChecked == true; _editing.IsFavorite = _favorite.IsChecked == true;
        _error.Text = ""; return true;
    }
    private bool CommitSelection()
    {
        if (!StoreEditor()) return false;
        Preferences.LastPresetId = _editing?.Id ?? Preferences.Presets[0].Id;
        return true;
    }
    private void Move(int offset)
    {
        if (!StoreEditor() || _editing is null) return;
        var index = Preferences.Presets.IndexOf(_editing); var next = index + offset;
        if (next < 0 || next >= Preferences.Presets.Count) return;
        Preferences.Presets.RemoveAt(index); Preferences.Presets.Insert(next, _editing); Refresh(_editing);
    }
    private void Duplicate()
    {
        if (!StoreEditor() || _editing is null) return;
        if (Preferences.Presets.Count >= 40) { _error.Text = L.Text("Controls.Preset.Maximum"); return; }
        var copy = _editing.Snapshot(); copy.Id = Guid.NewGuid().ToString("N"); copy.Name = _editing.Name + " Copy";
        Preferences.Presets.Insert(Preferences.Presets.IndexOf(_editing) + 1, copy); Refresh(copy);
    }
    private void Delete()
    {
        if (_editing is null) return;
        if (Preferences.Presets.Count == 1) { _error.Text = L.Text("Controls.Preset.Minimum"); return; }
        var index = Preferences.Presets.IndexOf(_editing); Preferences.Presets.Remove(_editing);
        if (Preferences.LastPresetId == _editing.Id) Preferences.LastPresetId = Preferences.Presets[0].Id;
        _editing = null; Refresh(Preferences.Presets[Math.Min(index, Preferences.Presets.Count - 1)]);
    }
}
