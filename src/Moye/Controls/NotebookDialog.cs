using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Creates a notebook with an explicitly chosen first-page background.</summary>
public sealed class NotebookDialog : Window
{
    private readonly TextBox _title;
    private readonly TextBox _folder;
    private readonly PaperTemplatePicker _paper;

    public string NotebookTitle => _title.Text.Trim();
    public string Folder => _folder.Text.Trim();
    public PaperTemplate SelectedTemplate => _paper.SelectedTemplate;

    public NotebookDialog(Window owner, string title = "Untitled Notebook", string folder = "My Notes",
        PaperTemplate template = PaperTemplate.Ruled)
    {
        DialogKit.Prepare(this, null, L.Text("Controls.Notebook.Title"), 560, double.NaN);
        Owner = owner;
        MaxHeight = SystemParameters.WorkArea.Height;
        ResizeMode = ResizeMode.NoResize;
        Language = XmlLanguage.GetLanguage("en-US");

        var panel = new StackPanel { Margin = new Thickness(DialogKit.Gutter, 20, DialogKit.Gutter, 8) };
        var layout = DialogKit.Compose(this, L.Text("Controls.Notebook.Heading"), L.Text("Controls.Notebook.Intro"),
            new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false },
            padBody: false);

        _title = AddField(panel, L.Text("Controls.Notebook.Name"), title);
        _title.Name = "NotebookTitleInput";
        _folder = AddField(panel, L.Text("Controls.Common.Category"), folder);
        _folder.Name = "NotebookFolderInput";
        panel.Children.Add(new TextBlock { Text = L.Text("Controls.Notebook.Paper"), FontWeight = FontWeights.SemiBold, FontSize = 13 });
        panel.Children.Add(new TextBlock
        {
            Text = L.Text("Controls.Notebook.PaperHint"),
            FontSize = 12, Foreground = (Brush)FindResource("MutedInk"),
            Margin = new Thickness(0, 5, 0, 10), TextWrapping = TextWrapping.Wrap
        });
        _paper = new PaperTemplatePicker { SelectedTemplate = template, Margin = new Thickness(-3, 0, -3, 8) };
        panel.Children.Add(_paper);

        var error = layout.Message;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        _title.TextChanged += (_, _) => error.Text = "";
        _folder.TextChanged += (_, _) => error.Text = "";

        var cancel = new Button { Name = "NotebookCancelButton", Content = L.Text("Controls.Common.Cancel"), IsCancel = true, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("SecondaryButton") };
        var create = new Button
        {
            Name = "NotebookCreateButton", Content = L.Text("Controls.Notebook.Create"), IsDefault = true, MinWidth = 148,
            Margin = new Thickness(8, 0, 0, 0), Style = (Style)FindResource("PrimaryButton")
        };
        create.Click += (_, _) =>
        {
            var empty = string.IsNullOrWhiteSpace(_title.Text) ? _title : string.IsNullOrWhiteSpace(_folder.Text) ? _folder : null;
            if (empty is not null)
            {
                error.Text = empty == _title ? L.Text("Controls.Notebook.NameRequired") : L.Text("Controls.Notebook.CategoryRequired");
                empty.Focus();
                return;
            }
            DialogResult = true;
        };
        layout.Actions.Children.Add(cancel);
        layout.Actions.Children.Add(create);
        Loaded += (_, _) => { _title.Focus(); _title.SelectAll(); };
    }

    private static TextBox AddField(Panel panel, string label, string value)
    {
        var input = new TextBox { Text = value, MaxLength = 160 };
        AutomationProperties.SetName(input, label);
        panel.Children.Add(DialogKit.Field(label, input, bottom: 16));
        return input;
    }
}
