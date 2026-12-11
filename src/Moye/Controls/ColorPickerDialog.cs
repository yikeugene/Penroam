using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Only Apply publishes a selected color; closing or Cancel retains the original value.</summary>
public sealed class ColorPickerDialog : Window
{
    public Color SelectedColor { get; private set; }
    public ColorPickerSurface Picker { get; }

    public ColorPickerDialog(Window owner, Color initialColor, string? title = null)
    {
        title ??= L.Text("Controls.ColorPicker.Title");
        DialogKit.Prepare(this, null, title, 480, 660);
        Owner = owner; SelectedColor = initialColor;
        MinWidth = 420; MinHeight = 480; MaxHeight = Math.Max(480, SystemParameters.WorkArea.Height - 24);
        ResizeMode = ResizeMode.CanResize;
        Picker = new ColorPickerSurface(initialColor);
        var body = new ScrollViewer
        {
            Content = new Border { Child = Picker, Margin = new Thickness(DialogKit.Gutter, 18, DialogKit.Gutter, 12) },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var layout = DialogKit.Compose(this, title, null, body, padBody: false);
        layout.Body.Background = DialogKit.Surface;
        var cancel = DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true);
        var apply = DialogKit.Primary(L.Text("Controls.Common.Apply"));
        layout.Actions.Children.Add(cancel); layout.Actions.Children.Add(apply);
        apply.Click += (_, _) => { SelectedColor = Picker.SelectedColor; DialogResult = true; };
        Loaded += (_, _) => Picker.ColorField.Focus();
    }
}
