using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>Only Crop publishes the new region; Cancel and closing keep the current crop.</summary>
public sealed class ImageCropDialog : Window
{
    public ImageCropEditor Editor { get; }
    public Rect SelectedCrop { get; private set; }

    public ImageCropDialog(Window owner, BitmapSource image, Rect crop)
    {
        var title = L.Text("Controls.Crop.Title");
        DialogKit.Prepare(this, null, title, 680, 640);
        Owner = owner; SelectedCrop = crop;
        MinWidth = 480; MinHeight = 480; ResizeMode = ResizeMode.CanResize;
        Editor = new ImageCropEditor(image, crop) { Margin = new Thickness(DialogKit.Gutter, 18, DialogKit.Gutter, 18) };
        var layout = DialogKit.Compose(this, title, L.Text("Controls.Crop.Subtitle"), Editor, padBody: false);
        layout.Body.Background = DialogKit.Surface;
        var reset = DialogKit.Secondary(L.Text("Controls.Crop.Reset"));
        reset.Click += (_, _) => Editor.Crop = new Rect(0, 0, 1, 1);
        layout.Leading.Children.Add(reset);
        var cancel = DialogKit.Secondary(L.Text("Controls.Common.Cancel"), isCancel: true);
        var apply = DialogKit.Primary(L.Text("Controls.Crop.Apply"));
        layout.Actions.Children.Add(cancel); layout.Actions.Children.Add(apply);
        apply.Click += (_, _) => { SelectedCrop = Editor.Crop; DialogResult = true; };
        Loaded += (_, _) => Editor.Corners[0].Focus();
    }
}

/// <summary>
/// The whole image with a movable crop region. Corners resize it; dragging inside moves it.
/// Every handle is a 44-DIP target and also responds to the arrow keys (Shift for larger steps).
/// </summary>
public sealed class ImageCropEditor : Grid
{
    private const double HandleSize = 44;
    private readonly Canvas _canvas = new() { ClipToBounds = false };
    private readonly Image _image;
    private readonly Path _shade = new() { Fill = new SolidColorBrush(Color.FromArgb(150, 20, 24, 28)), IsHitTestVisible = false };
    private readonly Rectangle _outline = new() { Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Thumb _move;
    private Rect _crop;

    public event EventHandler? CropChanged;
    public IReadOnlyList<Thumb> Corners { get; }
    public Thumb MoveHandle => _move;

    public ImageCropEditor(BitmapSource image, Rect crop)
    {
        _image = new Image { Source = image, Stretch = Stretch.Fill };
        _crop = Normalize(crop);
        _move = new Thumb { Cursor = Cursors.SizeAll, Focusable = true, IsTabStop = true, Template = Template(Colors.Transparent, false) };
        L.Bind(_move, AutomationProperties.NameProperty, "Controls.Crop.Area");
        L.Bind(_move, ToolTipProperty, "Controls.Crop.AreaHint");
        _move.DragDelta += (_, e) => MoveBy(e.HorizontalChange / Scale.Width, e.VerticalChange / Scale.Height);
        _move.KeyDown += (_, e) => e.Handled = Nudge(e, (dx, dy) => MoveBy(dx, dy));
        Corners = [Corner(0, "Controls.Crop.TopLeft"), Corner(1, "Controls.Crop.TopRight"), Corner(2, "Controls.Crop.BottomRight"), Corner(3, "Controls.Crop.BottomLeft")];
        _canvas.Children.Add(_image);
        _canvas.Children.Add(_shade);
        _canvas.Children.Add(_outline);
        _canvas.Children.Add(_move);
        foreach (var corner in Corners) _canvas.Children.Add(corner);
        // Leave half a handle around the image so corners at its edge stay fully reachable.
        Children.Add(new Border { Child = _canvas, Margin = new Thickness(HandleSize / 2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        SizeChanged += (_, _) => Layout();
    }

    /// <summary>The visible region as fractions of the image's width and height.</summary>
    public Rect Crop
    {
        get => _crop;
        set { _crop = Normalize(value); Layout(); CropChanged?.Invoke(this, EventArgs.Empty); }
    }

    private Size Scale => new(Math.Max(1, _canvas.Width), Math.Max(1, _canvas.Height));

    private static Rect Normalize(Rect crop)
    {
        var minimum = PageAppearance.MinimumCropFraction * 5;
        if (!double.IsFinite(crop.X) || !double.IsFinite(crop.Y) || !double.IsFinite(crop.Width) || !double.IsFinite(crop.Height)) return new Rect(0, 0, 1, 1);
        var x = Math.Clamp(crop.X, 0, 1 - minimum); var y = Math.Clamp(crop.Y, 0, 1 - minimum);
        return new Rect(x, y, Math.Clamp(crop.Width, minimum, 1 - x), Math.Clamp(crop.Height, minimum, 1 - y));
    }

    private Thumb Corner(int index, string name)
    {
        var thumb = new Thumb
        {
            Width = HandleSize, Height = HandleSize, Focusable = true, IsTabStop = true, Template = Template(Colors.White, true),
            Cursor = index is 0 or 2 ? Cursors.SizeNWSE : Cursors.SizeNESW
        };
        L.Bind(thumb, AutomationProperties.NameProperty, name);
        L.Bind(thumb, ToolTipProperty, "Controls.Crop.CornerHint");
        thumb.DragDelta += (_, e) => MoveCorner(index, e.HorizontalChange / Scale.Width, e.VerticalChange / Scale.Height);
        thumb.KeyDown += (_, e) => e.Handled = Nudge(e, (dx, dy) => MoveCorner(index, dx, dy));
        return thumb;
    }

    private static bool Nudge(KeyEventArgs e, Action<double, double> move)
    {
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .05 : .01;
        (double X, double Y)? delta = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => null };
        if (delta is not { } value) return false;
        move(value.X, value.Y);
        return true;
    }

    /// <summary>Moves one corner; the opposite corner stays fixed.</summary>
    public void MoveCorner(int index, double dx, double dy)
    {
        var minimum = PageAppearance.MinimumCropFraction * 5;
        double left = _crop.Left, top = _crop.Top, right = _crop.Right, bottom = _crop.Bottom;
        if (index is 0 or 3) left = Math.Clamp(left + dx, 0, right - minimum); else right = Math.Clamp(right + dx, left + minimum, 1);
        if (index is 0 or 1) top = Math.Clamp(top + dy, 0, bottom - minimum); else bottom = Math.Clamp(bottom + dy, top + minimum, 1);
        Crop = new Rect(left, top, right - left, bottom - top);
    }

    public void MoveBy(double dx, double dy) =>
        Crop = new Rect(Math.Clamp(_crop.X + dx, 0, 1 - _crop.Width), Math.Clamp(_crop.Y + dy, 0, 1 - _crop.Height), _crop.Width, _crop.Height);

    private void Layout()
    {
        if (_image.Source is not BitmapSource source || ActualWidth <= HandleSize || ActualHeight <= HandleSize) return;
        var fit = Math.Min((ActualWidth - HandleSize) / Math.Max(1, source.Width), (ActualHeight - HandleSize) / Math.Max(1, source.Height));
        _canvas.Width = _image.Width = Math.Max(1, source.Width * fit);
        _canvas.Height = _image.Height = Math.Max(1, source.Height * fit);
        var area = new Rect(_crop.X * _canvas.Width, _crop.Y * _canvas.Height, _crop.Width * _canvas.Width, _crop.Height * _canvas.Height);
        _shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, _canvas.Width, _canvas.Height)), new RectangleGeometry(area));
        Place(_outline, area.X, area.Y, area.Width, area.Height);
        Place(_move, area.X, area.Y, area.Width, area.Height);
        Point[] corners = [area.TopLeft, area.TopRight, area.BottomRight, area.BottomLeft];
        for (var i = 0; i < Corners.Count; i++) Place(Corners[i], corners[i].X - HandleSize / 2, corners[i].Y - HandleSize / 2, HandleSize, HandleSize);
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x); Canvas.SetTop(element, y);
        element.Width = Math.Max(0, width); element.Height = Math.Max(0, height);
    }

    private static ControlTemplate Template(Color fill, bool handle)
    {
        var border = new FrameworkElementFactory(typeof(Border), "Chrome");
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        border.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(handle ? 22 : 0));
        if (handle)
        {
            var dot = new FrameworkElementFactory(typeof(Ellipse));
            dot.SetValue(WidthProperty, 18.0); dot.SetValue(HeightProperty, 18.0);
            dot.SetValue(Shape.FillProperty, new SolidColorBrush(fill));
            dot.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromRgb(51, 111, 232)));
            dot.SetValue(Shape.StrokeThicknessProperty, 2.0);
            border.AppendChild(dot);
        }
        var template = new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(255, 196, 0)), "Chrome"));
        template.Triggers.Add(focus);
        return template;
    }
}
