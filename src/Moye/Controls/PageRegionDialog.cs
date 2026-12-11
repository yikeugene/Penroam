using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Selection is expressed in original page coordinates, independent of preview resolution.</summary>
public sealed class PageRegionDialog : Window
{
    private readonly Canvas _canvas;
    private readonly Rectangle _selection = new() { Stroke = Brushes.SeaGreen, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(35, 30, 130, 90)), IsHitTestVisible = false };
    private readonly double _scale;
    private Point? _start;
    private readonly NotePage _page;
    private readonly TextBlock _size = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox[] _coordinates;
    public Rect Region { get; private set; }

    public PageRegionDialog(Window owner, NotePage page, BitmapSource preview, string title, Rect? initial = null)
    {
        DialogKit.Prepare(this, owner, title, 680, 720);
        MinWidth = 470; MinHeight = 420; MaxHeight = SystemParameters.WorkArea.Height;
        _page = page; _scale = Math.Min(580 / page.Width, 410 / page.Height);
        var root = new DockPanel();
        var layout = DialogKit.Compose(this, title, L.Text("Controls.PageRegion.Intro"), root);
        layout.Body.Padding = new Thickness(DialogKit.Gutter, 14, DialogKit.Gutter, 14);
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom);
        var coordinateRow = new WrapPanel();
        _coordinates = new[] { L.Text("Controls.PageRegion.Left"), L.Text("Controls.PageRegion.Top"), L.Text("Controls.PageRegion.Width"), L.Text("Controls.PageRegion.Height") }.Select(label =>
        {
            var field = new TextBox { Width = 104, MinHeight = 44, Margin = new Thickness(0, 0, 10, 0) };
            AutomationProperties.SetName(field, L.Text("Controls.PageRegion.CoordinateName", label));
            var group = new StackPanel(); group.Children.Add(new Label { Content = label, Target = field }); group.Children.Add(field); coordinateRow.Children.Add(group); return field;
        }).ToArray();
        _size.Foreground = DialogKit.Muted; _size.FontSize = 13; _size.Margin = new Thickness(0, 8, 0, 0);
        footer.Children.Add(coordinateRow); footer.Children.Add(_size);
        var whole = OrganizationDialogUi.Button(this, L.Text("Controls.PageRegion.WholePage"), () => SetRegion(new Rect(0, 0, page.Width, page.Height)));
        whole.Margin = new Thickness(0); layout.Leading.Children.Add(whole);
        var cancel = OrganizationDialogUi.Button(this, L.Text("Controls.Common.Cancel"), () => DialogResult = false); cancel.IsCancel = true;
        var use = OrganizationDialogUi.Button(this, L.Text("Controls.PageRegion.Use"), () =>
        {
            var values = new double[4];
            for (var i = 0; i < 4; i++)
                if (!double.TryParse(_coordinates[i].Text, out values[i]) || !double.IsFinite(values[i])) { _size.Text = L.Text("Controls.PageRegion.InvalidNumbers"); return; }
            if (values[0] < 0 || values[1] < 0 || values[2] < 1 || values[3] < 1 || values[0] + values[2] > page.Width + .01 || values[1] + values[3] > page.Height + .01)
            { _size.Text = L.Text("Controls.PageRegion.InvalidRegion"); return; }
            Region = new Rect(values[0], values[1], Math.Min(values[2], page.Width - values[0]), Math.Min(values[3], page.Height - values[1]));
            DialogResult = true;
        });
        use.Style = DialogKit.Style("PrimaryButton") ?? use.Style;
        OrganizationDialogUi.Actions(this, root, cancel, use);
        footer.Margin = new Thickness(0, 12, 0, 0); root.Children.Add(footer);
        _canvas = new Canvas { Width = page.Width * _scale, Height = page.Height * _scale, Background = Brushes.White, Cursor = Cursors.Cross, ClipToBounds = true };
        _canvas.Children.Add(new Image { Source = preview, Width = _canvas.Width, Height = _canvas.Height, Stretch = Stretch.Fill, IsHitTestVisible = false });
        _canvas.Children.Add(_selection);
        _canvas.MouseLeftButtonDown += (_, e) => { _start = Position(e); _canvas.CaptureMouse(); e.Handled = true; };
        _canvas.MouseMove += (_, e) => { if (_start is { } start) SetRegion(new Rect(start, Position(e))); };
        _canvas.MouseLeftButtonUp += (_, e) => { if (_start is { } start) SetRegion(new Rect(start, Position(e))); _start = null; _canvas.ReleaseMouseCapture(); e.Handled = true; };
        _canvas.LostMouseCapture += (_, _) => _start = null;
        root.Children.Add(new Border
        {
            Background = DialogKit.Brush("Workspace", 236, 237, 232), CornerRadius = new CornerRadius(12), Padding = new Thickness(12),
            Child = new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        });
        SetRegion(initial is { IsEmpty: false } rect ? Rect.Intersect(rect, new Rect(0, 0, page.Width, page.Height)) : new Rect(0, 0, page.Width, page.Height));
    }

    private Point Position(MouseEventArgs e)
    {
        var point = e.GetPosition(_canvas);
        return new(Math.Clamp(point.X / _scale, 0, _page.Width), Math.Clamp(point.Y / _scale, 0, _page.Height));
    }

    private void SetRegion(Rect rect)
    {
        if (rect.IsEmpty) return;
        Region = rect; Canvas.SetLeft(_selection, rect.X * _scale); Canvas.SetTop(_selection, rect.Y * _scale);
        _selection.Width = rect.Width * _scale; _selection.Height = rect.Height * _scale;
        var values = new[] { rect.X, rect.Y, rect.Width, rect.Height };
        for (var i = 0; i < 4; i++) _coordinates[i].Text = values[i].ToString("0.######");
        _size.Text = L.Text("Controls.PageRegion.ScaleHint");
    }
}
