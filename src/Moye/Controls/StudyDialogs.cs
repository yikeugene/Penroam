using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Moye.Models;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class StudyQuestionDialog : Window
{
    private readonly StudyQuestion _original;
    private readonly TextBox _prompt, _explanation, _retry;
    private readonly ComboBox _status;
    public StudyQuestion Question => _original with
    {
        Prompt = _prompt.Text.Trim(), Explanation = _explanation.Text.Trim(), RetryNotes = _retry.Text.Trim(),
        Status = ((ComboBoxItem)_status.SelectedItem).Tag is StudyQuestionStatus status ? status : StudyQuestionStatus.NeedHelp
    };

    public StudyQuestionDialog(Window owner, StudyQuestion question, bool creating = false)
    {
        _original = StudyWorkflowService.Copy(question);
        var root = StudyDialogUi.Initialize(this, owner, creating ? L.Text("Controls.StudyQuestion.CreateTitle") : L.Text("Controls.StudyQuestion.EditTitle"), 640, 660);
        var content = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var link = DialogKit.Hint(question.Anchor is null ? L.Text("Controls.StudyQuestion.PageLink") : L.Text("Controls.StudyQuestion.RegionLink"));
        link.Margin = new Thickness(0, 0, 0, 14); link.FontSize = 13; content.Children.Add(link);
        _prompt = StudyDialogUi.Field(content, L.Text("Controls.StudyQuestion.Prompt"), question.Prompt, StudyWorkflowService.MaximumPromptLength, 76);

        _status = new ComboBox { MinHeight = 44 };
        AutomationProperties.SetName(_status, L.Text("Controls.StudyQuestion.ProgressAccessible"));
        foreach (var value in Enum.GetValues<StudyQuestionStatus>())
        {
            var item = new ComboBoxItem { Content = StudyWorkflowService.StatusLabel(value), Tag = value, MinHeight = 36 };
            _status.Items.Add(item); if (value == question.Status) _status.SelectedItem = item;
        }
        content.Children.Add(DialogKit.Field(L.Text("Controls.StudyQuestion.Progress"), _status));
        _explanation = StudyDialogUi.Field(content, L.Text("Controls.StudyQuestion.Explanation"), question.Explanation, StudyWorkflowService.MaximumNotesLength, 96);
        _retry = StudyDialogUi.Field(content, L.Text("Controls.StudyQuestion.Retry"), question.RetryNotes, StudyWorkflowService.MaximumNotesLength, 96);
        var error = new TextBlock { Foreground = DialogKit.Danger, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive); content.Children.Add(error);
        var actions = StudyDialogUi.Actions(root);
        var cancel = OrganizationDialogUi.Button(this, L.Text("Controls.Common.Cancel"), () => DialogResult = false); cancel.IsCancel = true;
        var save = OrganizationDialogUi.Button(this, creating ? L.Text("Controls.StudyQuestion.Add") : L.Text("Controls.Common.Save"), () =>
        {
            if (string.IsNullOrWhiteSpace(_prompt.Text)) { error.Text = L.Text("Controls.StudyQuestion.Required"); _prompt.Focus(); return; }
            DialogResult = true;
        });
        save.IsDefault = true; actions.Children.Add(cancel); actions.Children.Add(save);
        root.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Loaded += (_, _) => _prompt.Focus();
    }
}

public sealed class StudyResumeDialog : Window
{
    private readonly ResumeHint _original;
    private readonly TextBox _next;
    public bool Remove { get; private set; }
    public ResumeHint Hint => _original with { NextStep = _next.Text.Trim() };
    public StudyResumeDialog(Window owner, ResumeHint? hint, StudyAnchor? anchor = null)
    {
        _original = hint is null ? new ResumeHint() : StudyWorkflowService.Copy(hint);
        if (anchor is not null) _original.Anchor = anchor with {};
        var root = StudyDialogUi.Initialize(this, owner, L.Text("Controls.StudyResume.Title"), 600, 440);
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        panel.Children.Add(new TextBlock { Text = L.Text("Controls.StudyResume.Intro"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        _next = StudyDialogUi.Field(panel, L.Text("Controls.StudyResume.Prompt"), hint?.NextStep ?? "", StudyWorkflowService.MaximumResumeLength, 150);
        var error = new TextBlock { Foreground = DialogKit.Danger, TextWrapping = TextWrapping.Wrap }; panel.Children.Add(error);
        var actions = StudyDialogUi.Actions(root);
        if (hint is not null) actions.Children.Add(OrganizationDialogUi.Button(this, L.Text("Controls.StudyResume.Clear"), () => { Remove = true; DialogResult = true; }));
        var cancel = OrganizationDialogUi.Button(this, L.Text("Controls.Common.Cancel"), () => DialogResult = false); cancel.IsCancel = true; actions.Children.Add(cancel);
        var save = OrganizationDialogUi.Button(this, L.Text("Controls.Common.Save"), () =>
        {
            if (string.IsNullOrWhiteSpace(_next.Text)) { error.Text = L.Text("Controls.StudyResume.Required"); _next.Focus(); return; }
            DialogResult = true;
        });
        save.IsDefault = true; actions.Children.Add(save);
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Loaded += (_, _) => { _next.Focus(); _next.CaretIndex = _next.Text.Length; };
    }
}

internal static class StudyDialogUi
{
    public static DockPanel Initialize(Window window, Window owner, string title, double width, double height)
    {
        DialogKit.Prepare(window, owner, title, width, height);
        window.MinWidth = 480; window.MinHeight = 350; window.MaxHeight = SystemParameters.WorkArea.Height;
        var root = new DockPanel();
        // The right gutter is shared with the body's scrollbar so fields never touch it.
        DialogKit.Compose(window, title, null, root).Body.Padding = new Thickness(DialogKit.Gutter, 16, 12, 16);
        return root;
    }
    /// <summary>The dialog footer, where closing actions live.</summary>
    public static StackPanel Actions(DockPanel root)
    {
        if (DialogKit.LayoutOf(root) is { } layout) return layout.Actions;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions); return actions;
    }
    public static TextBox Field(Panel panel, string label, string value, int maxLength, double height)
    {
        var input = new TextBox { Text = value, MaxLength = maxLength, Height = height, MinHeight = 44, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        panel.Children.Add(DialogKit.Field(label, input)); return input;
    }
}
