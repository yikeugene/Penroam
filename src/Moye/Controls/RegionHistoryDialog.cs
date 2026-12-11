using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Moye.Models;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class RegionHistoryDialog : Window
{
    private readonly ComboBox _versions = new() { MinHeight = 44 };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _use;
    private readonly IReadOnlyList<NotePage> _pages;
    private readonly PagePreviewRenderer _renderer;
    private int _revision;
    public NotePage? Result => _versions.SelectedIndex < 0 ? null : _pages[_versions.SelectedIndex];

    public RegionHistoryDialog(Window owner, IReadOnlyList<NotePage> pages, PagePreviewRenderer renderer)
    {
        DialogKit.Prepare(this, owner, L.Text("Controls.RegionHistory.Title"), 660, 660);
        MinWidth = 450; MinHeight = 420; MaxHeight = SystemParameters.WorkArea.Height; _pages = pages; _renderer = renderer;
        var root = new DockPanel(); var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) }; DockPanel.SetDock(heading, Dock.Top);
        var layout = DialogKit.Compose(this, Title, L.Text("Controls.RegionHistory.Intro"), root);
        for (var i = 0; i < pages.Count; i++) _versions.Items.Add(L.Text("Controls.RegionHistory.Version", i + 1, pages[i].Texts.Count, pages[i].Images.Count));
        heading.Children.Add(_versions); heading.Children.Add(_status); root.Children.Add(heading);
        var cancel = OrganizationDialogUi.Button(this, L.Text("Controls.Common.Cancel"), () => DialogResult = false); cancel.IsCancel = true;
        _use = OrganizationDialogUi.Button(this, L.Text("Controls.RegionHistory.ChooseArea"), () => { if (Result is not null) DialogResult = true; }); _use.IsEnabled = false;
        _use.Style = DialogKit.Style("PrimaryButton") ?? _use.Style;
        OrganizationDialogUi.Actions(this, root, cancel, _use);
        _preview.Margin = new Thickness(12);
        root.Children.Add(new Border { Background = DialogKit.Brush("Workspace", 236, 237, 232), CornerRadius = new CornerRadius(12), Child = _preview });
        _versions.SelectionChanged += async (_, _) =>
        {
            var revision = ++_revision; _use.IsEnabled = false; _status.Text = L.Text("Controls.RegionHistory.Loading");
            try
            {
                if (Result is not { } page) return;
                var bitmap = await _renderer.RenderAsync(page, 600);
                if (revision != _revision) return; _preview.Source = bitmap; _status.Text = ""; _use.IsEnabled = true;
            }
            catch (Exception ex) { if (revision == _revision) _status.Text = L.Text("Controls.Common.PreviewUnavailable", ex.Message); }
        };
        Loaded += (_, _) => _versions.SelectedIndex = 0; Closed += (_, _) => _revision++;
    }
}
