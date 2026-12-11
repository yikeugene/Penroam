using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Models;
using Moye.Services;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public enum ImportDestinationKind { Section, NewSection, NewNotebook }
public sealed record ImportDestination(ImportDestinationKind Kind, string Title, string? SectionId = null);

/// <summary>Page choices are made on a private snapshot; closing the dialog changes nothing.</summary>
public sealed class DocumentSelectionDialog : Window
{
    private readonly List<PageChoice> _choices;
    private readonly ListCollectionView _view;
    private readonly bool _importing;
    private readonly ListBox _list = new();
    private readonly TextBlock _count = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBlock _empty = new() { Text = L.Text("Controls.DocumentSelection.NoMatches"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Firebrick, MinHeight = 24 };
    private readonly TextBlock _previewLabel = new() { Text = L.Text("Controls.DocumentSelection.PreviewHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };
    private readonly ComboBox _destination = new() { DisplayMemberPath = nameof(ImportDestination.Title), MinHeight = 44 };
    private ComboBox? _scope;
    private readonly TextBox _search = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _range = new() { Width = 160, MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _bookmarked = new() { Content = L.Text("Controls.DocumentSelection.BookmarkedOnly"), MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
    private Button? _selectAll, _clear;
    private HashSet<int>? _rangeIndexes;
    private string _appliedRange = "", _filterError = "";
    private bool _rangeValid = true;
    private readonly string? _currentPageId;
    private readonly ComboBox _position = new() { ItemsSource = new[] { L.Text("Controls.DocumentSelection.PositionEnd"), L.Text("Controls.DocumentSelection.PositionAfter") }, SelectedIndex = 0, MinHeight = 44 };
    private readonly TextBox _newTitle = new() { Text = "Imported document", MaxLength = 160, MinHeight = 44 };
    private readonly Button _accept;
    private readonly PagePreviewRenderer _renderer;
    private readonly SemaphoreSlim _thumbnailGate = new(2);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Queue<PageChoice> _thumbnailCache = new();
    private CancellationTokenSource? _previewCancellation;
    private bool _updating, _closed;
    private readonly string? _currentSectionId;
    public IReadOnlyList<NotePage> SelectedPages => _view.Cast<PageChoice>().Where(choice => choice.Included).Select(choice => choice.Page).ToArray();
    public ImportDestination? Destination => _destination.SelectedItem as ImportDestination;
    public string NewTitle => _newTitle.Text.Trim();
    public bool InsertAfterCurrent => _position.IsEnabled && _position.SelectedIndex == 1;

    public DocumentSelectionDialog(Window owner, string title, IReadOnlyList<NotePage> pages, PagePreviewRenderer renderer,
        NotebookDocument? notebook, string? currentPageId, string? currentSectionId, bool importing, string? suggestedTitle = null)
    {
        DialogKit.Prepare(this, null, title, 900, 740);
        Owner = owner; MinWidth = 660; MinHeight = 560;
        MaxWidth = Math.Max(660, SystemParameters.WorkArea.Width - 24); MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24);
        _renderer = renderer; _currentSectionId = currentSectionId; _currentPageId = currentPageId; _importing = importing;
        var sections = notebook?.Sections.ToDictionary(section => section.Id, section => section.Title) ?? [];
        _choices = pages.Select((page, index) => new PageChoice(page.Snapshot(), index + 1,
            L.Text("Controls.Common.PageNumber", index + 1),
            string.Join(" · ", new[] { page.Title, !importing && sections.TryGetValue(page.SectionId, out var section) ? section : "" }.Where(part => !string.IsNullOrWhiteSpace(part))))
            { Included = true }).ToList();
        _view = new ListCollectionView(_choices);

        var body = new Grid();
        body.RowDefinitions.Add(new() { Height = GridLength.Auto }); body.RowDefinitions.Add(new()); body.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var filters = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (!importing) AddExportFilters(filters, notebook);
        else
        {
            _range.ToolTip = L.Text("Controls.DocumentSelection.RangeHelp");
            Identify(_range, "ImportRangeSelection", L.Text("Controls.DocumentSelection.Range"));
            filters.Children.Add(RangeRow(L.Text("Controls.DocumentSelection.Range"), AddButton(null, L.Text("Controls.DocumentSelection.ApplyRange"), ApplyRange, "ApplyImportRange")));
        }
        body.Children.Add(filters);

        // One card holds the result count, the selectable list and the large preview.
        var results = new Grid();
        results.RowDefinitions.Add(new() { Height = GridLength.Auto }); results.RowDefinitions.Add(new() { Height = GridLength.Auto }); results.RowDefinitions.Add(new());
        var resultsHeader = new DockPanel { Margin = new Thickness(16, 8, 10, 8) };
        var selection = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(selection, Dock.Right);
        _selectAll = AddButton(selection, L.Text(importing ? "Controls.Common.SelectAll" : "Controls.DocumentSelection.SelectAllFiltered"), () => ApplySelection(_ => true), "SelectAllDocumentPages");
        _clear = AddButton(selection, L.Text(importing ? "Controls.DocumentSelection.Clear" : "Controls.DocumentSelection.ClearFiltered"), () => ApplySelection(_ => false), "ClearDocumentPages");
        _selectAll.Style = _clear.Style = TryFindResource("TonalButton") as Style;
        _clear.Margin = new Thickness(6, 0, 0, 0); _selectAll.Margin = new Thickness(0);
        resultsHeader.Children.Add(selection); _count.VerticalAlignment = VerticalAlignment.Center; resultsHeader.Children.Add(_count);
        results.Children.Add(resultsHeader);
        var rule = DialogKit.Divider(); rule.Margin = new Thickness(0); Grid.SetRow(rule, 1); results.Children.Add(rule);
        var split = new Grid(); Grid.SetRow(split, 2); results.Children.Add(split);
        split.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); split.ColumnDefinitions.Add(new() { Width = new GridLength(1) });
        split.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });

        _list.ItemsSource = _view; _list.HorizontalContentAlignment = HorizontalAlignment.Stretch; _list.Padding = new Thickness(6);
        Identify(_list, "DocumentPageList", L.Text("Controls.DocumentSelection.PageList"));
        VirtualizingPanel.SetIsVirtualizing(_list, true); VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(_list, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = PageRowTemplate();
        _list.SelectionChanged += async (_, _) =>
        {
            _previewCancellation?.Cancel(); _preview.Source = null; _previewLabel.Text = L.Text("Controls.DocumentSelection.PreviewHint");
            if (_list.SelectedItem is PageChoice choice) await PreviewAsync(choice);
        };
        _empty.Foreground = DialogKit.Muted; _empty.TextAlignment = TextAlignment.Center;
        var listPanel = new Grid(); listPanel.Children.Add(_list); listPanel.Children.Add(_empty); split.Children.Add(listPanel);
        var separator = new Border { Background = DialogKit.Stroke }; Grid.SetColumn(separator, 1); split.Children.Add(separator);
        var previewPanel = new DockPanel { Background = DialogKit.Brush("Workspace", 236, 237, 232) }; Grid.SetColumn(previewPanel, 2); split.Children.Add(previewPanel);
        _previewLabel.Margin = new Thickness(16, 12, 16, 8); _previewLabel.FontWeight = FontWeights.SemiBold; _previewLabel.Foreground = DialogKit.Ink;
        DockPanel.SetDock(_previewLabel, Dock.Top); previewPanel.Children.Add(_previewLabel);
        _preview.Margin = new Thickness(16, 0, 16, 16); _preview.HorizontalAlignment = HorizontalAlignment.Center;
        if (TryFindResource("PaperShadow") is System.Windows.Media.Effects.Effect shadow) _preview.Effect = shadow;
        previewPanel.Children.Add(new ScrollViewer { Content = _preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        var card = DialogKit.CardBorder(results, 0); card.Padding = new Thickness(0); card.ClipToBounds = true;
        Grid.SetRow(card, 1); body.Children.Add(card);

        var layout = DialogKit.Compose(this, title, L.Text(importing ? "Controls.DocumentSelection.ImportHint" : "Controls.DocumentSelection.ExportHint"), body);
        layout.Body.Padding = new Thickness(DialogKit.Gutter, 14, DialogKit.Gutter, 14);
        if (importing)
        {
            var destinations = notebook?.Sections.Select(section => new ImportDestination(ImportDestinationKind.Section, section.Title, section.Id)).ToList() ?? [];
            if (notebook is not null) destinations.Add(new(ImportDestinationKind.NewSection, L.Text("Controls.DocumentSelection.NewSection")));
            destinations.Add(new(ImportDestinationKind.NewNotebook, L.Text("Controls.DocumentSelection.NewNotebook")));
            _destination.ItemsSource = destinations;
            _destination.SelectedItem = destinations.FirstOrDefault(item => item.SectionId == currentSectionId) ?? destinations.Last();
            _newTitle.Text = suggestedTitle ?? "Imported document";
            AutomationProperties.SetName(_destination, L.Text("Controls.DocumentSelection.ImportDestination")); AutomationProperties.SetName(_position, L.Text("Controls.DocumentSelection.Placement")); AutomationProperties.SetName(_newTitle, L.Text("Controls.DocumentSelection.NewName"));
            var destination = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            destination.Children.Add(DialogKit.FieldPair((L.Text("Controls.DocumentSelection.Destination"), _destination, null), (L.Text("Controls.DocumentSelection.Placement"), _position, null)));
            _newTitle.Margin = new Thickness(0, 8, 0, 0); destination.Children.Add(_newTitle);
            Grid.SetRow(destination, 2); body.Children.Add(destination);
            _destination.SelectionChanged += (_, _) => UpdateDestination(); UpdateDestination();
        }
        _message.Foreground = DialogKit.Danger; _message.VerticalAlignment = VerticalAlignment.Center; _message.Margin = new Thickness(0, 0, 12, 0); _message.FontSize = 13;
        var footer = (Grid)layout.Message.Parent; footer.Children.Remove(layout.Message); Grid.SetColumn(_message, 1); footer.Children.Add(_message);
        layout.Actions.Children.Add(DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true));
        _accept = DialogKit.Primary(importing ? L.Text("Controls.DocumentSelection.Import") : L.Text("Controls.DocumentSelection.Export"));
        Identify(_accept, "AcceptDocumentPages", _accept.Content.ToString()!);
        _accept.Click += (_, _) =>
        {
            if (!_accept.IsEnabled) return;
            if (SelectedPages.Count == 0) { _message.Text = L.Text("Controls.DocumentSelection.SelectRequired"); return; }
            if (importing && Destination?.Kind != ImportDestinationKind.Section && string.IsNullOrWhiteSpace(NewTitle)) { _message.Text = L.Text("Controls.DocumentSelection.NameRequired"); return; }
            DialogResult = true;
        };
        layout.Actions.Children.Add(_accept);
        _range.TextChanged += (_, _) =>
        {
            if (_updating) return;
            if (_importing && string.IsNullOrWhiteSpace(_range.Text))
            {
                _appliedRange = ""; _rangeValid = true; _filterError = "";
            }
            UpdateCount();
        };
        _range.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ApplyRange(); } };
        foreach (var choice in _choices) choice.PropertyChanged += (_, e) =>
        {
            if (!_updating && e.PropertyName == nameof(PageChoice.Included)) { UpdateCount(); }
        };
        Closed += (_, _) => { _closed = true; _lifetime.Cancel(); _previewCancellation?.Cancel(); };
        if (importing) { UpdateCount(); if (_choices.Count > 0) _list.SelectedIndex = 0; }
        else RefreshFilter();
    }

    /// <summary>A page row: checkbox, framed thumbnail, page number and its title or section.</summary>
    private DataTemplate PageRowTemplate()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        var checkbox = new FrameworkElementFactory(typeof(CheckBox)); checkbox.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(PageChoice.Included)) { Mode = BindingMode.TwoWay });
        checkbox.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(PageChoice.Label))); checkbox.SetValue(MinWidthProperty, 44d); checkbox.SetValue(MinHeightProperty, 96d);
        checkbox.SetValue(PaddingProperty, new Thickness(0)); row.AppendChild(checkbox);
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.BackgroundProperty, Brushes.White); frame.SetValue(Border.BorderBrushProperty, DialogKit.StrongStroke);
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1)); frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        frame.SetValue(MarginProperty, new Thickness(4, 4, 14, 4)); frame.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var thumbnail = new FrameworkElementFactory(typeof(Image)); thumbnail.SetValue(WidthProperty, 64d); thumbnail.SetValue(HeightProperty, 90d); thumbnail.SetBinding(Image.SourceProperty, new Binding(nameof(PageChoice.Thumbnail)));
        thumbnail.AddHandler(LoadedEvent, new RoutedEventHandler(ThumbnailLoaded)); frame.AppendChild(thumbnail); row.AppendChild(frame);
        var text = new FrameworkElementFactory(typeof(StackPanel)); text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var heading = new FrameworkElementFactory(typeof(TextBlock)); heading.SetBinding(TextBlock.TextProperty, new Binding(nameof(PageChoice.Heading)));
        heading.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold); heading.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); text.AppendChild(heading);
        var detail = new FrameworkElementFactory(typeof(TextBlock)); detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(PageChoice.Detail)));
        detail.SetValue(TextBlock.ForegroundProperty, DialogKit.Muted); detail.SetValue(TextBlock.FontSizeProperty, 12d); detail.SetValue(MarginProperty, new Thickness(0, 3, 0, 0));
        detail.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); detail.SetValue(TextBlock.MaxHeightProperty, 54d); detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.AppendChild(detail); row.AppendChild(text);
        return new DataTemplate { VisualTree = row };
    }

    /// <summary>The page-range box with its inline label and action buttons.</summary>
    private WrapPanel RangeRow(string label, params Button[] actions)
    {
        var row = new WrapPanel();
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), FontSize = 13, FontWeight = FontWeights.SemiBold });
        _range.Width = 160; _range.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(_range);
        foreach (var action in actions) { action.Margin = new Thickness(0, 0, 6, 0); row.Children.Add(action); }
        return row;
    }

    private void AddExportFilters(Panel header, NotebookDocument? notebook)
    {
        var scopes = new List<SectionFilter> { new(L.Text("Controls.DocumentSelection.ScopeNotebook")), new(L.Text("Controls.DocumentSelection.ScopePage"), CurrentPage: true) };
        if (notebook is not null) scopes.AddRange(notebook.Sections.Select(section => new SectionFilter(section.Title, section.Id)));
        _scope = new ComboBox { ItemsSource = scopes, DisplayMemberPath = nameof(SectionFilter.Title), MinHeight = 44, SelectedIndex = Math.Max(0, scopes.FindIndex(scope => scope.SectionId is not null && scope.SectionId == _currentSectionId)) };
        Identify(_scope, "ExportSectionFilter", L.Text("Controls.DocumentSelection.SectionFilter"));
        Identify(_search, "ExportSearchFilter", L.Text("Controls.DocumentSelection.SearchFilter"));
        var filters = DialogKit.FieldPair((L.Text("Controls.DocumentSelection.SectionFilter"), _scope, null), (L.Text("Controls.DocumentSelection.SearchFilter"), _search, null), 12);
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Identify(_bookmarked, "ExportBookmarkedFilter", L.Text("Controls.DocumentSelection.BookmarkedOnly"));
        _bookmarked.Margin = new Thickness(0); Grid.SetColumn(_bookmarked, 4); Grid.SetRow(_bookmarked, 1); filters.Children.Add(_bookmarked);
        _bookmarked.Checked += (_, _) => RefreshFilter(); _bookmarked.Unchecked += (_, _) => RefreshFilter();
        header.Children.Add(filters);
        _range.ToolTip = L.Text("Controls.DocumentSelection.FilterRangeHelp");
        Identify(_range, "ExportRangeFilter", L.Text("Controls.DocumentSelection.FilterRangeHelp"));
        var apply = AddButton(null, L.Text("Controls.DocumentSelection.FilterRange"), ApplyRange, "ApplyExportRange");
        var reset = AddButton(null, L.Text("Controls.DocumentSelection.ResetFilters"), () =>
        {
            _updating = true;
            try { _scope.SelectedIndex = 0; _search.Clear(); _range.Clear(); _bookmarked.IsChecked = false; _appliedRange = ""; _rangeIndexes = null; _rangeValid = true; _filterError = ""; }
            finally { _updating = false; }
            RefreshFilter();
        }, "ResetExportFilters");
        reset.Style = TryFindResource("TonalButton") as Style;
        var range = RangeRow(L.Text("Controls.DocumentSelection.Range"), apply, reset); range.Margin = new Thickness(0, 10, 0, 0);
        header.Children.Add(range);
        _scope.SelectionChanged += (_, _) => RefreshFilter(); _search.TextChanged += (_, _) => RefreshFilter();
    }

    private void ApplyRange()
    {
        _appliedRange = _range.Text.Trim();
        if (_importing && _appliedRange.Length == 0) return;
        try
        {
            var indexes = _appliedRange.Length == 0 ? null : DocumentWorkflows.ParsePageRange(_appliedRange, _choices.Count).ToHashSet();
            _rangeValid = true; _filterError = "";
            if (_importing)
            {
                ApplySelection(choice => indexes!.Contains(choice.Number - 1));
                return;
            }
            _rangeIndexes = indexes;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _rangeValid = false; _filterError = ex.Message;
        }
        if (_importing) UpdateCount();
        else RefreshFilter();
    }

    private void RefreshFilter()
    {
        if (_updating) return;
        var scope = _scope?.SelectedItem as SectionFilter;
        var terms = _search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var selected = _list.SelectedItem;
        _view.Filter = item => item is PageChoice choice && _rangeValid &&
            (scope?.SectionId is null || choice.Page.SectionId == scope.SectionId) &&
            (scope?.CurrentPage != true || choice.Page.Id == _currentPageId) &&
            (_bookmarked.IsChecked != true || choice.Page.IsBookmarked) &&
            (_rangeIndexes is null || _rangeIndexes.Contains(choice.Number - 1)) &&
            terms.All(term => choice.Label.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        _empty.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        _list.SelectedItem = selected is not null && _view.Contains(selected) ? selected : _view.Cast<PageChoice>().FirstOrDefault();
        if (_list.SelectedItem is not null) _list.ScrollIntoView(_list.SelectedItem);
        UpdateCount();
    }

    private void UpdateDestination()
    {
        _newTitle.Visibility = Destination?.Kind == ImportDestinationKind.Section ? Visibility.Collapsed : Visibility.Visible;
        _position.IsEnabled = Destination?.Kind == ImportDestinationKind.Section && Destination.SectionId == _currentSectionId;
    }
    private void ApplySelection(Func<PageChoice, bool> predicate)
    {
        _updating = true; try { foreach (var choice in _view.Cast<PageChoice>()) choice.Included = predicate(choice); } finally { _updating = false; }
        UpdateCount();
    }
    private void UpdateCount()
    {
        var count = SelectedPages.Count;
        var pendingRange = _range.Text.Trim() != _appliedRange;
        _count.Text = _importing ? L.Text("Controls.DocumentSelection.SelectedCount", count, _choices.Count) : L.Text("Controls.DocumentSelection.FilteredCount", _view.Count, _choices.Count, count);
        if (_accept is not null) _accept.IsEnabled = count > 0 && _rangeValid && !pendingRange;
        if (_selectAll is not null) _selectAll.IsEnabled = !_view.IsEmpty;
        if (_clear is not null) _clear.IsEnabled = count > 0;
        _message.Text = pendingRange ? L.Text(_importing ? "Controls.DocumentSelection.ApplyImportRangeFirst" : "Controls.DocumentSelection.ApplyRangeFirst") : _filterError;
    }
    private static void Identify(DependencyObject control, string id, string name)
    {
        AutomationProperties.SetAutomationId(control, id); AutomationProperties.SetName(control, name);
    }
    private Button AddButton(Panel? panel, string text, Action action, string id)
    {
        var button = new Button { Content = text, MinHeight = 44, Margin = new Thickness(0, 0, 6, 0), Style = TryFindResource("SecondaryButton") as Style };
        Identify(button, id, text); button.Click += (_, _) => action(); panel?.Children.Add(button); return button;
    }
    private sealed record SectionFilter(string Title, string? SectionId = null, bool CurrentPage = false);
    private async void ThumbnailLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PageChoice choice } element || choice.Thumbnail is not null || choice.Loading || _closed) return;
        choice.Loading = true;
        try
        {
            await _thumbnailGate.WaitAsync(_lifetime.Token);
            try
            {
                if (!element.IsVisible || !ReferenceEquals(element.DataContext, choice)) return;
                choice.Thumbnail = await _renderer.RenderAsync(choice.Page, 64, _lifetime.Token); _thumbnailCache.Enqueue(choice);
                while (_thumbnailCache.Count > 128) _thumbnailCache.Dequeue().Thumbnail = null;
            }
            finally { _thumbnailGate.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* The full preview reports a readable error when this page is selected. */ }
        finally { choice.Loading = false; }
    }
    private async Task PreviewAsync(PageChoice choice)
    {
        _previewCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _previewCancellation = cancellation;
        _previewLabel.Text = L.Text("Controls.DocumentSelection.LoadingPreview", choice.Label);
        try
        {
            var image = await _renderer.RenderAsync(choice.Page, 700, cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested) return;
            _preview.Source = image; _previewLabel.Text = choice.Label;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_closed && !cancellation.IsCancellationRequested) { _preview.Source = null; _previewLabel.Text = L.Text("Controls.Common.PreviewUnavailable", ex.Message); } }
        finally { if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null; cancellation.Dispose(); }
    }
    private sealed class PageChoice(NotePage page, int number, string heading, string detail) : INotifyPropertyChanged
    {
        private bool _included; private BitmapSource? _thumbnail;
        public NotePage Page { get; } = page; public int Number { get; } = number;
        public string Heading { get; } = heading; public string Detail { get; } = detail;
        public string Label { get; } = detail.Length == 0 ? heading : $"{heading} · {detail}";
        public bool Loading { get; set; }
        public bool Included { get => _included; set { if (_included == value) return; _included = value; Changed(); } }
        public BitmapSource? Thumbnail { get => _thumbnail; set { _thumbnail = value; Changed(); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
    }
}
