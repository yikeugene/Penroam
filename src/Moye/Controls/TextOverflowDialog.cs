using System.Windows;
using System.Windows.Controls;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class TextOverflowDialog : Window
{
    public TextFlow.TextOverflow? JumpTo { get; private set; }
    public bool ContinueExport { get; private set; }
    public TextOverflowDialog(Window owner, NotebookDocument snapshot, IReadOnlyList<TextFlow.TextOverflow> issues)
    {
        DialogKit.Prepare(this, null, L.Text("Controls.TextOverflow.Title"), 640, 480);
        Owner = owner; MinWidth = 480; MinHeight = 380; MaxHeight = Math.Max(380, SystemParameters.WorkArea.Height - 24);
        var list = new ListBox { ItemsSource = issues.Select(issue => new IssueChoice(issue, Label(snapshot, issue))).ToList(), DisplayMemberPath = nameof(IssueChoice.Label), SelectedIndex = 0, Padding = new Thickness(6) };
        var itemStyle = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style); itemStyle.Setters.Add(new Setter(MinHeightProperty, 44d)); list.ItemContainerStyle = itemStyle;
        var card = DialogKit.CardBorder(list, 0); card.Padding = new Thickness(0);
        var layout = DialogKit.Compose(this, L.Text("Controls.TextOverflow.Title"),
            L.Text(issues.Count == 1 ? "Controls.TextOverflow.IntroSingular" : "Controls.TextOverflow.IntroPlural", issues.Count), card);
        var export = DialogKit.Secondary(L.Text("Controls.TextOverflow.Export")); export.Margin = new Thickness(0);
        export.Click += (_, _) => { ContinueExport = true; DialogResult = true; }; layout.Leading.Children.Add(export);
        layout.Actions.Children.Add(DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true));
        var go = DialogKit.Primary(L.Text("Controls.TextOverflow.Go"));
        go.Click += (_, _) => { JumpTo = (list.SelectedItem as IssueChoice)?.Issue; DialogResult = true; }; layout.Actions.Children.Add(go);
    }
    private static string Label(NotebookDocument document, TextFlow.TextOverflow issue)
    {
        var text = document.Pages.First(page => page.Id == issue.PageId).Texts.First(item => item.Id == issue.TextId).Text.ReplaceLineEndings(" ");
        return L.Text("Controls.TextOverflow.Page", issue.PageNumber, text.Length > 65 ? text[..65] + "…" : text);
    }
    private sealed record IssueChoice(TextFlow.TextOverflow Issue, string Label);
}
