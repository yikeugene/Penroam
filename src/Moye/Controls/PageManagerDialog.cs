using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Models;
using Moye.ViewModels;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class PageManagerDialog : Window
{
    public sealed class PageCard : ObservableObject
    {
        public required NotePage Page { get; init; }
        public required string Section { get; init; }
        public required int Number { get; init; }
        private BitmapSource? _thumbnail;
        public BitmapSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }
        public string Caption => $"{(Page.IsBookmarked ? "★ " : "")}{Number} · {(Page.Title.Length == 0 ? (Page.Pdf is null ? PaperTemplatePicker.DisplayName(Page.Template) : "PDF") : Page.Title)}";
    }
    private readonly ListBox _pages = new() { SelectionMode = SelectionMode.Extended, AllowDrop = true, BorderThickness = new Thickness(0) };
    private readonly ComboBox _sections = new() { MinHeight = 44, MinWidth = 180, DisplayMemberPath = "Title", Margin = new Thickness(3) };
    private readonly ComboBox _filter = new() { MinHeight = 44, MinWidth = 200, Margin = new Thickness(3) };
    private readonly Button _selectAll;
    private readonly TextBlock _status = new() { Margin = new Thickness(3, 6, 3, 0), TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly Dictionary<string, BitmapSource> _thumbnails;
    private readonly ObservableCollection<PageCard> _cards = [];
    private readonly Func<NotePage, Task<BitmapSource?>>? _render;
    private readonly HashSet<string> _failedThumbnails = [];
    private Point _dragStart;
    private PageCard? _pendingSingleSelection;
    private bool _closed, _dragEligible, _rendering;
    public NotebookDocument EditedDocument { get; }
    public IReadOnlyList<string> TransferPageIds { get; private set; } = [];
    public bool TransferRequested => TransferPageIds.Count > 0;

    public PageManagerDialog(Window owner, NotebookDocument document, IReadOnlyDictionary<string, BitmapSource> thumbnails,
        Func<NotePage, Task<BitmapSource?>>? render = null)
    {
        DialogKit.Prepare(this, owner, L.Text("Controls.PageManager.Title"), 940, 720);
        MinWidth = 660; MinHeight = 440; MaxHeight = SystemParameters.WorkArea.Height;
        EditedDocument = document.Snapshot(); _thumbnails = new(thumbnails); _render = render;
        var root = new DockPanel(); var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) }; DockPanel.SetDock(header, Dock.Top);
        var layout = DialogKit.Compose(this, L.Text("Controls.PageManager.Title"), L.Text("Controls.PageManager.Intro"), root);
        layout.Body.Padding = new Thickness(DialogKit.Gutter, 14, DialogKit.Gutter, 14);
        // Which pages the grid shows; moving pages uses its own destination below.
        var filterRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        filterRow.Children.Add(Label("Controls.PageManager.ShowSection"));
        _filter.Items.Add(new ComboBoxItem { Content = L.Text("Controls.PageManager.AllSections") });
        foreach (var section in EditedDocument.Sections) _filter.Items.Add(new ComboBoxItem { Content = section.Title, Tag = section.Id });
        _filter.SelectedIndex = 0; AutomationProperties.SetName(_filter, L.Text("Controls.PageManager.FilterName"));
        _filter.SelectionChanged += (_, _) => Rebuild(Selection());
        filterRow.Children.Add(_filter); header.Children.Add(filterRow);
        var actions = new WrapPanel();
        void ActionButton(string text, Action action) => actions.Children.Add(OrganizationDialogUi.Button(this, text, action));
        _selectAll = OrganizationDialogUi.Button(this, L.Text("Controls.Common.SelectAll"), () =>
        {
            // A second press clears the selection, so the same button undoes Select all.
            if (AllSelected) _pages.UnselectAll(); else _pages.SelectAll();
        });
        actions.Children.Add(_selectAll);
        ActionButton(L.Text("Controls.PageManager.MoveUp"), () => Edit(ids => PageOrganization.MoveBy(EditedDocument, ids, -1)));
        ActionButton(L.Text("Controls.PageManager.MoveDown"), () => Edit(ids => PageOrganization.MoveBy(EditedDocument, ids, 1)));
        ActionButton(L.Text("Controls.Common.Duplicate"), () => { var ids = PageOrganization.Duplicate(EditedDocument, Selection()); Rebuild(ids); });
        ActionButton(L.Text("Controls.PageManager.Details"), () =>
        {
            if (_pages.SelectedItems.Count != 1) { _status.Text = L.Text("Controls.PageManager.SelectOne"); return; }
            var page = ((PageCard)_pages.SelectedItems[0]!).Page;
            var dialog = new PageOrganizationDetailsDialog(this, page);
            if (dialog.ShowDialog() == true) { page.Title = dialog.PageTitle; page.IsBookmarked = dialog.IsBookmarked; Rebuild([page.Id]); }
        });
        ActionButton(L.Text("Controls.PageManager.DeleteSelected"), () => Edit(ids => PageOrganization.Delete(EditedDocument, ids)));
        header.Children.Add(actions);
        var destinations = new WrapPanel(); _sections.ItemsSource = EditedDocument.Sections; _sections.SelectedIndex = 0;
        destinations.Children.Add(Label("Controls.PageManager.MoveSelectedTo"));
        AutomationProperties.SetName(_sections, L.Text("Controls.Common.DestinationSection")); destinations.Children.Add(_sections);
        destinations.Children.Add(OrganizationDialogUi.Button(this, L.Text("Controls.PageManager.MoveSection"), () => { if (_sections.SelectedItem is NoteSection section) Edit(ids => PageOrganization.MoveToSection(EditedDocument, ids, section.Id)); }));
        destinations.Children.Add(OrganizationDialogUi.Button(this, L.Text("Controls.PageManager.Transfer"), () =>
        {
            TransferPageIds = Selection();
            if (TransferPageIds.Count == 0) { _status.Text = L.Text("Controls.PageManager.SelectRequired"); return; }
            DialogResult = true;
        }));
        header.Children.Add(destinations); header.Children.Add(_status); root.Children.Add(header);
        var cancel = OrganizationDialogUi.Button(this, L.Text("Controls.Common.Cancel"), () => DialogResult = false); cancel.IsCancel = true;
        var apply = OrganizationDialogUi.Button(this, L.Text("Controls.PageManager.Apply"), () => DialogResult = true); apply.IsDefault = true;
        OrganizationDialogUi.Actions(this, root, cancel, apply);
        ScrollViewer.SetHorizontalScrollBarVisibility(_pages, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_pages, ScrollBarVisibility.Auto);
        _pages.ItemsSource = _cards; _pages.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        var card = new FrameworkElementFactory(typeof(StackPanel)); card.SetValue(FrameworkElement.WidthProperty, 154d); card.SetValue(FrameworkElement.MarginProperty, new Thickness(7));
        var select = new FrameworkElementFactory(typeof(CheckBox)); select.SetValue(ContentControl.ContentProperty, L.Text("Controls.PageManager.SelectPage")); select.SetValue(FrameworkElement.MinHeightProperty, 44d);
        select.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("IsSelected") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListBoxItem), 1), Mode = BindingMode.TwoWay }); card.AppendChild(select);
        var image = new FrameworkElementFactory(typeof(Image)); image.SetBinding(Image.SourceProperty, new Binding(nameof(PageCard.Thumbnail)));
        image.SetValue(FrameworkElement.HeightProperty, 160d); image.SetValue(Image.StretchProperty, Stretch.Uniform);
        var frame = new FrameworkElementFactory(typeof(Border)); frame.SetValue(Border.BackgroundProperty, DialogKit.Subtle);
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6)); frame.SetValue(Border.PaddingProperty, new Thickness(4));
        frame.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 6, 0, 0)); frame.AppendChild(image);
        var caption = new FrameworkElementFactory(typeof(TextBlock)); caption.SetBinding(TextBlock.TextProperty, new Binding(nameof(PageCard.Caption)));
        caption.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); caption.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); caption.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 6, 0, 0)); card.AppendChild(caption);
        var sectionLabel = new FrameworkElementFactory(typeof(TextBlock)); sectionLabel.SetBinding(TextBlock.TextProperty, new Binding(nameof(PageCard.Section)));
        sectionLabel.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); sectionLabel.SetValue(TextBlock.FontSizeProperty, 12d);
        sectionLabel.SetValue(TextBlock.ForegroundProperty, DialogKit.Muted); card.AppendChild(sectionLabel);
        card.AppendChild(frame);
        _pages.ItemTemplate = new DataTemplate { VisualTree = card }; AutomationProperties.SetName(_pages, L.Text("Controls.PageManager.Grid"));
        _pages.SelectionChanged += (_, _) => { _status.Text = L.Text("Controls.PageManager.SelectionSummary", _pages.SelectedItems.Count, _cards.Count); UpdateSelectAll(); };
        _pages.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var selected = FindCard(e.OriginalSource as DependencyObject);
            _dragStart = e.GetPosition(_pages); _dragEligible = selected is not null;
            _pendingSingleSelection = null;
            if (selected is not null && _pages.SelectedItems.Count > 1 && _pages.SelectedItems.Contains(selected) &&
                Keyboard.Modifiers == ModifierKeys.None && !FromCheckBox(e.OriginalSource as DependencyObject))
            { _pendingSingleSelection = selected; e.Handled = true; }
        };
        _pages.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_pendingSingleSelection is { } selected) { _pages.SelectedItem = selected; _pendingSingleSelection = null; e.Handled = true; }
            _dragEligible = false;
        };
        _pages.PreviewMouseMove += (_, e) =>
        {
            if (!_dragEligible || e.LeftButton != MouseButtonState.Pressed || _pages.SelectedItems.Count == 0) return;
            var at = e.GetPosition(_pages);
            if (Math.Abs(at.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(at.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragEligible = false; _pendingSingleSelection = null;
            DragDrop.DoDragDrop(_pages, new DataObject("Moye.PageIds", Selection().ToArray()), DragDropEffects.Move); e.Handled = true;
        };
        _pages.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("Moye.PageIds") && FindCard(e.OriginalSource as DependencyObject) is not null ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        _pages.Drop += (_, e) =>
        {
            if (e.Data.GetData("Moye.PageIds") is string[] ids && FindCard(e.OriginalSource as DependencyObject) is { } target)
            { PageOrganization.MoveBefore(EditedDocument, ids, target.Page.Id); Rebuild(ids); }
            e.Handled = true;
        };
        _pages.Background = DialogKit.Surface; _pages.Padding = new Thickness(6);
        var grid = DialogKit.CardBorder(_pages, 0); grid.Padding = new Thickness(0); grid.ClipToBounds = true;
        root.Children.Add(grid); Rebuild([]);
        Loaded += async (_, _) => await RenderMissingThumbnailsAsync(); Closed += (_, _) => _closed = true;
    }

    private IReadOnlyList<string> Selection() => _pages.SelectedItems.Cast<PageCard>().Select(card => card.Page.Id).ToArray();
    private bool AllSelected => _cards.Count > 0 && _pages.SelectedItems.Count == _cards.Count;
    /// <summary>The section the grid is limited to, or null for every section.</summary>
    public string? VisibleSectionId => (_filter.SelectedItem as ComboBoxItem)?.Tag as string;
    private void UpdateSelectAll()
    {
        var text = L.Text(AllSelected ? "Controls.PageManager.ClearSelection" : "Controls.Common.SelectAll");
        _selectAll.Content = text; AutomationProperties.SetName(_selectAll, text);
    }
    private static TextBlock Label(string key) => new()
    {
        Text = L.Text(key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 6, 0), Foreground = DialogKit.Muted
    };
    private void Edit(Action<IReadOnlyList<string>> edit)
    {
        var ids = Selection(); if (ids.Count == 0) { _status.Text = L.Text("Controls.PageManager.SelectRequired"); return; }
        edit(ids); Rebuild(ids);
    }
    private void Rebuild(IEnumerable<string> selection)
    {
        var ids = selection.ToHashSet(); _cards.Clear();
        var visible = VisibleSectionId;
        foreach (var section in EditedDocument.Sections.Where(section => visible is null || section.Id == visible))
        {
            var index = 0;
            foreach (var page in EditedDocument.Pages.Where(page => page.SectionId == section.Id))
                _cards.Add(new PageCard { Page = page, Section = section.Title, Number = ++index, Thumbnail = _thumbnails.GetValueOrDefault(page.Id) });
        }
        foreach (var card in _cards.Where(card => ids.Contains(card.Page.Id))) _pages.SelectedItems.Add(card);
        _status.Text = L.Text("Controls.PageManager.PendingSummary", _pages.SelectedItems.Count, _cards.Count);
        UpdateSelectAll();
        if (IsLoaded) _ = RenderMissingThumbnailsAsync();
    }
    private async Task RenderMissingThumbnailsAsync()
    {
        if (_render is null || _rendering) return;
        _rendering = true;
        try
        {
            while (!_closed && _cards.FirstOrDefault(card => card.Thumbnail is null && !_failedThumbnails.Contains(card.Page.Id)) is { } card)
            {
                try
                {
                    var bitmap = await _render(card.Page.Snapshot());
                    if (bitmap is null) _failedThumbnails.Add(card.Page.Id);
                    else { _thumbnails[card.Page.Id] = bitmap; foreach (var current in _cards.Where(candidate => candidate.Page.Id == card.Page.Id)) current.Thumbnail = bitmap; }
                }
                catch { _failedThumbnails.Add(card.Page.Id); /* Opening the page reports damaged assets. */ }
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
        }
        finally { _rendering = false; }
    }
    private static PageCard? FindCard(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is FrameworkElement { DataContext: PageCard card }) return card;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : null;
        }
        return null;
    }
    private static bool FromCheckBox(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is CheckBox) return true;
            if (element is ListBoxItem) return false;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : null;
        }
        return false;
    }
}
