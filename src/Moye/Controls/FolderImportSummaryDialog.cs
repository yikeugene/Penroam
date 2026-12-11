using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class FolderImportSummaryDialog : Window
{
    public bool ImportSuccessfulFiles { get; private set; }

    public FolderImportSummaryDialog(Window owner, FolderImportSummary summary)
    {
        DialogKit.Prepare(this, null, L.Text("Controls.FolderImport.Title"), 660, 580);
        Owner = owner; MinWidth = 440; MinHeight = 400; MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height - 24);
        var panel = new DockPanel();
        var layout = DialogKit.Compose(this, summary.NotebookTitle,
            L.Text("Controls.FolderImport.Summary", summary.ReadyCount, summary.FailedCount, summary.SkippedCount, summary.PageCount, L.Text(summary.PageCount == 1 ? "Controls.Common.PageSingular" : "Controls.Common.PagePlural")), panel);
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(header, Dock.Top); panel.Children.Add(header);
        header.Children.Add(new TextBlock
        {
            Text = summary.RequiresConfirmation
                ? L.Text("Controls.FolderImport.Confirmation")
                : summary.ReadyCount == 0
                    ? L.Text("Controls.FolderImport.Empty")
                    : L.Text("Controls.FolderImport.Order"),
            TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(DialogKit.Hint(L.Text("Controls.FolderImport.Scope")));
        var actions = layout.Actions;
        if (summary.RequiresConfirmation)
        {
            var cancel = ActionButton(L.Text("Controls.Common.Cancel"), false); cancel.IsCancel = true; actions.Children.Add(cancel);
            var accept = ActionButton(L.Text("Controls.FolderImport.Accept"), true); accept.IsDefault = true;
            accept.Click += (_, _) => { ImportSuccessfulFiles = true; DialogResult = true; };
            actions.Children.Add(accept);
        }
        else
        {
            var done = ActionButton(summary.ReadyCount == 0 ? L.Text("Controls.Common.Close") : L.Text("Controls.Common.Done"), true);
            done.IsDefault = true; done.IsCancel = true;
            done.Click += (_, _) => DialogResult = true; actions.Children.Add(done);
        }
        var list = new ListBox
        {
            ItemsSource = summary.Items.Select(item => new SummaryRow(item)).ToArray(),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6)
        };
        AutomationProperties.SetName(list, L.Text("Controls.FolderImport.Results"));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        var rowStyle = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style);
        rowStyle.Setters.Add(new Setter(MinHeightProperty, 44d));
        rowStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        rowStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        rowStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(SummaryRow.AccessibleName))));
        list.ItemContainerStyle = rowStyle;
        var row = new FrameworkElementFactory(typeof(StackPanel));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(SummaryRow.Name)));
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); row.AppendChild(name);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(SummaryRow.Detail)));
        detail.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        detail.SetValue(MarginProperty, new Thickness(0, 4, 0, 0)); detail.SetValue(TextBlock.FontSizeProperty, 12d);
        detail.SetValue(TextBlock.ForegroundProperty, DialogKit.Muted); row.AppendChild(detail);
        list.ItemTemplate = new DataTemplate { VisualTree = row };
        var card = DialogKit.CardBorder(list, 0); card.Padding = new Thickness(0);
        panel.Children.Add(card);
    }

    private Button ActionButton(string text, bool primary)
    {
        var button = new Button
        {
            Content = text, MinHeight = 44, MinWidth = 100, Margin = new Thickness(8, 0, 0, 0),
            Style = TryFindResource(primary ? "PrimaryButton" : "SecondaryButton") as Style
        };
        AutomationProperties.SetName(button, text);
        return button;
    }

    private sealed class SummaryRow(FolderImportItem item)
    {
        public string Name => item.Name;
        public string Detail => (item.Status == FolderImportItemStatus.Ready
            ? L.Text("Controls.FolderImport.ReadyCount", item.PageCount, L.Text(item.PageCount == 1 ? "Controls.Common.PageSingular" : "Controls.Common.PagePlural")) : item.Status switch
            {
                FolderImportItemStatus.Failed => L.Text("Controls.FolderImport.Failed"),
                FolderImportItemStatus.Skipped => L.Text("Controls.FolderImport.Skipped"),
                _ => item.Status.ToString()
            })
            + (string.IsNullOrWhiteSpace(item.Message) ? "" : "\n" + item.Message);
        public string AccessibleName => Name + ". " + Detail;
    }
}
