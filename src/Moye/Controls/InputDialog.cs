using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class InputDialog : Window
{
    private readonly List<TextBox> _inputs = [];
    public string[] Values => _inputs.Select(t => t.Text.Trim()).ToArray();
    public InputDialog(Window owner, string title, params (string Label, string Value)[] fields)
    {
        DialogKit.Prepare(this, null, title, 460, double.NaN);
        Owner = owner; ResizeMode = ResizeMode.NoResize;
        var panel = new StackPanel { Margin = new Thickness(DialogKit.Gutter, 20, DialogKit.Gutter, 8) };
        var layout = DialogKit.Compose(this, title, null, DialogKit.Scroll(panel), padBody: false);
        var error = layout.Message;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        foreach (var (label, value) in fields)
        {
            var input = new TextBox { Text = value, MaxLength = 160 };
            AutomationProperties.SetName(input, label);
            panel.Children.Add(DialogKit.Field(label, input));
            input.TextChanged += (_, _) => error.Text = "";
            _inputs.Add(input);
        }
        var cancel = DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true);
        var save = DialogKit.Primary(L.Text("Controls.Common.Save"));
        save.Click += (_, _) =>
        {
            var empty = _inputs.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Text));
            if (empty is not null)
            {
                error.Text = L.Text("Controls.Input.Required", AutomationProperties.GetName(empty));
                empty.Focus();
                return;
            }
            DialogResult = true;
        };
        layout.Actions.Children.Add(cancel); layout.Actions.Children.Add(save);
        Loaded += (_, _) => { if (_inputs.Count > 0) { _inputs[0].Focus(); _inputs[0].SelectAll(); } };
    }
}
