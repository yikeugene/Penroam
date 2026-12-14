using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>
/// Arranging a selection: rotation, groups, image crop and lock. A small bar follows
/// the selection; it is counter-scaled so its buttons stay 44 DIP at every zoom.
/// </summary>
public sealed partial class PageEditor
{
    private sealed record RotationFrame(NoteItemFrame Frame, double X, double Y, double Rotation);
    private sealed record RotationStroke(Stroke Stroke, StylusPointCollection Points);
    private sealed class RotationDrag(Point center, double startAngle, RotationFrame[] frames, RotationStroke[] strokes)
    {
        public Point Center { get; } = center;
        public double StartAngle { get; } = startAngle;
        public RotationFrame[] Frames { get; } = frames;
        public RotationStroke[] Strokes { get; } = strokes;
        public double Degrees { get; set; }
    }

    public const double RotationSnapDegrees = 5;
    private readonly Canvas _overlay = new() { ClipToBounds = true };
    private readonly Border _selectionBar = new();
    private readonly StackPanel _selectionButtons = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<NoteItemFrame, Button> _lockBadges = [];
    private RotationDrag? _rotationDrag;
    private bool _expandingGroups;
    private Freezable? _observedZoom;

    /// <summary>Raised when the selected image should be cropped; the shell owns the dialog.</summary>
    public event EventHandler<NoteImage>? CropRequested;

    public NoteImage? SelectedImage => SelectedTargets().Frames is [{ Item: NoteImage image }] && SelectedTargets().Strokes.Count == 0 ? image : null;
    public bool CanGroupSelection { get { var (strokes, frames) = SelectedTargets(); return strokes.Count + frames.Length >= 2 && !IsSingleGroup(strokes, frames); } }
    public bool CanUngroupSelection { get { var (strokes, frames) = SelectedTargets(); return strokes.Any(stroke => InkGroups.Get(stroke) is not null) || frames.Any(frame => GroupOf(frame) is not null); } }
    public bool CanLockSelection => SelectedTargets().Frames.Any(frame => frame.Item is NoteImage);
    public bool HasLockedImages => Page.Images.Any(image => image.Locked);

    private void InitializeArranging()
    {
        _selectionBar.Child = _selectionButtons;
        _selectionBar.Background = new SolidColorBrush(Color.FromArgb(246, 255, 255, 255));
        _selectionBar.BorderBrush = new SolidColorBrush(Color.FromRgb(188, 196, 208));
        _selectionBar.BorderThickness = new Thickness(1);
        _selectionBar.CornerRadius = new CornerRadius(12);
        _selectionBar.Padding = new Thickness(4);
        _selectionBar.Visibility = Visibility.Collapsed;
        _selectionBar.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = .18 };
        AutomationProperties.SetName(_selectionBar, L.Text("Controls.Selection.Bar"));
        _overlay.Children.Add(_selectionBar);
        // Keep the bar the same on-screen size when the shell zooms the page.
        LayoutUpdated += (_, _) =>
        {
            if (ReferenceEquals(_observedZoom, LayoutTransform)) return;
            if (_observedZoom is { IsFrozen: false }) _observedZoom.Changed -= ZoomChanged;
            _observedZoom = LayoutTransform;
            if (_observedZoom is { IsFrozen: false }) _observedZoom.Changed += ZoomChanged;
            UpdateSelectionOverlay();
            PositionGuideHandles();
        };
    }

    private void ZoomChanged(object? sender, EventArgs e) { UpdateSelectionOverlay(); PositionGuideHandles(); }

    private (StrokeCollection Strokes, NoteItemFrame[] Frames) SelectedTargets() => _tool switch
    {
        InkTool.Lasso => (_ink.GetSelectedStrokes(), _selectedFrames.ToArray()),
        InkTool.Select when _selectedItem is not null => (new StrokeCollection(), [_selectedItem]),
        _ => (new StrokeCollection(), [])
    };

    private static double RotationOf(NoteItemFrame frame) => frame.Item switch { NoteText text => text.Rotation, NoteImage image => image.Rotation, _ => 0 };
    private static string? GroupOf(NoteItemFrame frame) => frame.Item switch { NoteText text => text.GroupId, NoteImage image => image.GroupId, _ => null };

    private static void SetGroup(NoteItemFrame frame, string? id)
    {
        if (frame.Item is NoteText text) text.GroupId = id;
        else if (frame.Item is NoteImage image) image.GroupId = id;
    }

    private static void ShowRotation(NoteItemFrame frame)
    {
        var rotation = RotationOf(frame);
        frame.RenderTransformOrigin = new Point(.5, .5);
        frame.RenderTransform = rotation == 0 ? Transform.Identity : new RotateTransform(rotation);
    }

    private static Rect FrameBounds(NoteItemFrame frame) =>
        PageAppearance.RotatedBounds(Canvas.GetLeft(frame), Canvas.GetTop(frame), frame.Width, frame.Height, RotationOf(frame));

    private static Rect SelectionBounds(StrokeCollection strokes, IEnumerable<NoteItemFrame> frames)
    {
        var bounds = strokes.Count > 0 ? strokes.GetBounds() : Rect.Empty;
        foreach (var frame in frames) bounds.Union(FrameBounds(frame));
        return bounds;
    }

    /// <summary>Rotates the selection about its center as one undoable edit, keeping it on the page.</summary>
    public bool RotateSelection(double degrees)
    {
        var (strokes, frames) = SelectedTargets();
        if (!double.IsFinite(degrees) || PageAppearance.NormalizeRotation(degrees) == 0 || strokes.Count + frames.Length == 0 || IsTextComposing) return false;
        CommitPendingEdits();
        var bounds = SelectionBounds(strokes, frames);
        var drag = new RotationDrag(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), 0,
            frames.Select(frame => new RotationFrame(frame, Canvas.GetLeft(frame), Canvas.GetTop(frame), RotationOf(frame))).ToArray(),
            strokes.Select(stroke => new RotationStroke(stroke, stroke.StylusPoints.Clone())).ToArray());
        _rotationDrag = drag;
        ShowRotationPreview(drag, degrees);
        FinishRotation(commit: true);
        return true;
    }

    private void ShowRotationPreview(RotationDrag drag, double degrees)
    {
        drag.Degrees = degrees;
        var matrix = Matrix.Identity;
        matrix.RotateAt(degrees, drag.Center.X, drag.Center.Y);
        foreach (var item in drag.Strokes)
        {
            var points = item.Points.Clone();
            for (var i = 0; i < points.Count; i++)
            {
                var point = points[i];
                var moved = matrix.Transform(new Point(point.X, point.Y));
                point.X = moved.X; point.Y = moved.Y;
                points[i] = point;
            }
            item.Stroke.StylusPoints = points;
        }
        foreach (var item in drag.Frames)
        {
            var center = matrix.Transform(new Point(item.X + item.Frame.Width / 2, item.Y + item.Frame.Height / 2));
            Canvas.SetLeft(item.Frame, center.X - item.Frame.Width / 2);
            Canvas.SetTop(item.Frame, center.Y - item.Frame.Height / 2);
            item.Frame.RenderTransformOrigin = new Point(.5, .5);
            item.Frame.RenderTransform = new RotateTransform(PageAppearance.NormalizeRotation(item.Rotation + degrees));
        }
    }

    private void FinishRotation(bool commit)
    {
        if (_rotationDrag is not { } drag) return;
        _rotationDrag = null;
        var changed = commit && PageAppearance.NormalizeRotation(drag.Degrees) != 0;
        if (!changed) ShowRotationPreview(drag, 0);
        foreach (var item in drag.Frames)
        {
            var rotation = changed ? PageAppearance.NormalizeRotation(item.Rotation + drag.Degrees) : item.Rotation;
            if (item.Frame.Item is NoteText text) text.Rotation = rotation;
            else if (item.Frame.Item is NoteImage image) image.Rotation = rotation;
        }
        if (changed)
        {
            // Rotation must not push the selection off the page; slide it back in where it fits.
            var bounds = SelectionBounds(new StrokeCollection(drag.Strokes.Select(item => item.Stroke)), drag.Frames.Select(item => item.Frame));
            var dx = bounds.Left < 0 ? -bounds.Left : bounds.Right > Page.Width ? Math.Max(-bounds.Left, Page.Width - bounds.Right) : 0;
            var dy = bounds.Top < 0 ? -bounds.Top : bounds.Bottom > Page.Height ? Math.Max(-bounds.Top, Page.Height - bounds.Bottom) : 0;
            foreach (var item in drag.Strokes) if (dx != 0 || dy != 0) item.Stroke.Transform(new Matrix(1, 0, 0, 1, dx, dy), false);
            foreach (var item in drag.Frames)
            {
                SetFrameGeometry(item.Frame, Canvas.GetLeft(item.Frame) + dx, Canvas.GetTop(item.Frame) + dy, item.Frame.Width, item.Frame.Height);
                ShowRotation(item.Frame);
            }
            if (drag.Frames.Length > 0) MarkContentDirty();
            if (drag.Strokes.Length > 0) MarkInkDirty();
        }
        else foreach (var item in drag.Frames) ShowRotation(item.Frame);
        ReselectAfterArranging(drag.Strokes.Select(item => item.Stroke), drag.Frames.Select(item => item.Frame));
        // A cancelled or zero turn restored the original points: nothing to record.
        if (changed) FlushChanges(); else { _inkDirty = false; if (!_contentDirty) _editTimer.Stop(); }
        UpdateSelectionOverlay();
    }

    /// <summary>Rebuilds the native lasso adornment after its contents changed outside it.</summary>
    private void ReselectAfterArranging(IEnumerable<Stroke> strokes, IEnumerable<NoteItemFrame> frames)
    {
        if (_tool != InkTool.Lasso) return;
        _ink.Select(new StrokeCollection(strokes.Where(_ink.Strokes.Contains)),
            frames.Where(frame => _selectionProxies.ContainsKey(frame)).Select(frame => (UIElement)_selectionProxies[frame]).ToArray());
    }

    /// <summary>Joins the selection into one group, which the lasso then selects and moves together.</summary>
    public bool GroupSelection()
    {
        if (!CanGroupSelection) return false;
        CommitPendingEdits();
        var (strokes, frames) = SelectedTargets();
        var id = Guid.NewGuid().ToString("N");
        foreach (var stroke in strokes) InkGroups.Set(stroke, id);
        foreach (var frame in frames) SetGroup(frame, id);
        if (strokes.Count > 0) MarkInkDirty();
        if (frames.Length > 0) MarkContentDirty();
        FlushChanges();
        UpdateSelectionOverlay();
        return true;
    }

    public bool UngroupSelection()
    {
        if (!CanUngroupSelection) return false;
        CommitPendingEdits();
        var (strokes, frames) = SelectedTargets();
        foreach (var stroke in strokes) InkGroups.Set(stroke, null);
        foreach (var frame in frames) SetGroup(frame, null);
        if (strokes.Count > 0) MarkInkDirty();
        if (frames.Length > 0) MarkContentDirty();
        FlushChanges();
        UpdateSelectionOverlay();
        return true;
    }

    private static bool IsSingleGroup(StrokeCollection strokes, NoteItemFrame[] frames)
    {
        var ids = strokes.Select(InkGroups.Get).Concat(frames.Select(GroupOf)).Distinct().ToArray();
        return ids is [not null];
    }

    /// <summary>A lasso that touches part of a group selects all of it.</summary>
    private bool ExpandSelectionToGroups()
    {
        if (_expandingGroups || _tool != InkTool.Lasso) return false;
        var strokes = _ink.GetSelectedStrokes();
        var groups = strokes.Select(InkGroups.Get).Concat(_selectedFrames.Select(GroupOf)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (groups.Count == 0) return false;
        var allStrokes = _ink.Strokes.Where(stroke => strokes.Contains(stroke) || InkGroups.Get(stroke) is { } id && groups.Contains(id)).ToArray();
        var allFrames = _frames.Where(frame => _selectionProxies.ContainsKey(frame) &&
            (_selectedFrames.Contains(frame) || GroupOf(frame) is { } id && groups.Contains(id))).ToArray();
        if (allStrokes.Length == strokes.Count && allFrames.Length == _selectedFrames.Count) return false;
        _expandingGroups = true;
        try { _ink.Select(new StrokeCollection(allStrokes), allFrames.Select(frame => (UIElement)_selectionProxies[frame]).ToArray()); }
        finally { _expandingGroups = false; }
        return true;
    }

    /// <summary>Copies get their own groups, so a duplicate never joins its original.</summary>
    private static Func<string?, string?> GroupRemapper()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        return id => id is null ? null : map.TryGetValue(id, out var copy) ? copy : map[id] = Guid.NewGuid().ToString("N");
    }

    /// <summary>Locks the selected images in place; they ignore taps and the lasso until unlocked.</summary>
    public int LockSelectedImages()
    {
        var frames = SelectedTargets().Frames.Where(frame => frame.Item is NoteImage).ToArray();
        if (frames.Length == 0) return 0;
        CommitPendingEdits();
        // InkCanvas.Select switches to lasso mode, so only the lasso clears it here.
        if (_tool == InkTool.Lasso) _ink.Select(new StrokeCollection());
        SelectItem(null);
        foreach (var frame in frames)
        {
            ((NoteImage)frame.Item).Locked = true;
            if (_selectionProxies.Remove(frame, out var proxy)) _ink.Children.Remove(proxy);
            frame.IsHitTestVisible = false;
        }
        MarkContentDirty();
        FlushChanges();
        UpdateSelectionOverlay();
        return frames.Length;
    }

    public bool UnlockImage(NoteImage image)
    {
        var frame = _frames.FirstOrDefault(frame => ReferenceEquals(frame.Item, image));
        if (frame is null || !image.Locked) return false;
        CommitPendingEdits();
        image.Locked = false;
        AddSelectionProxy(frame);
        MarkContentDirty();
        FlushChanges();
        if (_tool == InkTool.Select) SelectItem(frame);
        else if (_tool == InkTool.Lasso) _ink.Select(new StrokeCollection(), [_selectionProxies[frame]]);
        UpdateSelectionOverlay();
        return true;
    }

    public int UnlockAllImages()
    {
        var locked = _frames.Where(frame => frame.Item is NoteImage { Locked: true }).ToArray();
        if (locked.Length == 0) return 0;
        CommitPendingEdits();
        foreach (var frame in locked) { ((NoteImage)frame.Item).Locked = false; AddSelectionProxy(frame); }
        MarkContentDirty();
        FlushChanges();
        UpdateSelectionOverlay();
        return locked.Length;
    }

    /// <summary>
    /// Shows only <paramref name="crop"/> of the image, as fractions of the original. The
    /// visible pixels keep their size and place on the page; the asset is never changed.
    /// </summary>
    public bool SetImageCrop(NoteImage image, Rect crop)
    {
        var frame = _frames.FirstOrDefault(frame => ReferenceEquals(frame.Item, image));
        if (frame is null || !double.IsFinite(crop.X) || !double.IsFinite(crop.Y) || !double.IsFinite(crop.Width) || !double.IsFinite(crop.Height)) return false;
        var minimum = PageAppearance.MinimumCropFraction;
        var x = Math.Clamp(crop.X, 0, 1 - minimum); var y = Math.Clamp(crop.Y, 0, 1 - minimum);
        var width = Math.Clamp(crop.Width, minimum, 1 - x); var height = Math.Clamp(crop.Height, minimum, 1 - y);
        if (Math.Abs(x - image.CropX) < 1e-9 && Math.Abs(y - image.CropY) < 1e-9 && Math.Abs(width - image.CropWidth) < 1e-9 && Math.Abs(height - image.CropHeight) < 1e-9) return false;
        CommitPendingEdits();
        var source = PageAppearance.ImageSourceRect(image);
        var newWidth = width * source.Width; var newHeight = height * source.Height;
        // Keep the visible region where it is, including on a rotated image.
        var center = PageAppearance.ItemRotation(image).Transform(new Point(source.X + (x + width / 2) * source.Width, source.Y + (y + height / 2) * source.Height));
        var fit = Math.Min(1, Math.Min(Page.Width / newWidth, Page.Height / newHeight));
        newWidth *= fit; newHeight *= fit;
        image.CropX = x; image.CropY = y; image.CropWidth = width; image.CropHeight = height;
        SetFrameGeometry(frame,
            Math.Clamp(center.X - newWidth / 2, 0, Math.Max(0, Page.Width - newWidth)),
            Math.Clamp(center.Y - newHeight / 2, 0, Math.Max(0, Page.Height - newHeight)), newWidth, newHeight);
        if (frame.ItemContent is CroppedImageView view) view.ShowCrop(image);
        MarkContentDirty();
        FlushChanges();
        if (_tool == InkTool.Lasso) ReselectAfterArranging([], [frame]);
        UpdateSelectionOverlay();
        return true;
    }

    private void UpdateSelectionOverlay()
    {
        if (_loading) return;
        var zoom = DisplayZoom;
        var scale = new ScaleTransform(1 / zoom, 1 / zoom);
        UpdateLockBadges(scale);
        var (strokes, frames) = SelectedTargets();
        if (strokes.Count + frames.Length == 0 || _selectionDrag is not null || _rotationDrag is not null || IsTextComposing || _ink.IsPenDown)
        {
            if (_rotationDrag is null)
            {
                _selectionBar.Visibility = Visibility.Collapsed;
                // No hidden buttons linger for keyboard focus or UI automation.
                _selectionButtons.Children.Clear();
            }
            return;
        }
        BuildSelectionButtons(strokes, frames);
        _selectionBar.LayoutTransform = scale;
        _selectionBar.Visibility = Visibility.Visible;
        _selectionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _selectionBar.DesiredSize;
        var bounds = SelectionBounds(strokes, frames);
        var gap = 12 / zoom;
        var x = Math.Clamp(bounds.X + bounds.Width / 2 - size.Width / 2, 0, Math.Max(0, Page.Width - size.Width));
        var y = bounds.Bottom + gap + size.Height <= Page.Height ? bounds.Bottom + gap
            : bounds.Top - gap - size.Height >= 0 ? bounds.Top - gap - size.Height
            : Math.Max(0, Page.Height - size.Height - gap);
        Canvas.SetLeft(_selectionBar, x);
        Canvas.SetTop(_selectionBar, y);
    }

    private void BuildSelectionButtons(StrokeCollection strokes, NoteItemFrame[] frames)
    {
        // Rebuild only when the offered actions change, so focus survives moves and resizes.
        var signature = string.Join(",", CanGroupSelection, CanUngroupSelection, strokes.Count == 0 && frames is [{ Item: NoteImage }], frames.Any(frame => frame.Item is NoteImage));
        if (_selectionButtons.Children.Count > 0 && Equals(_selectionButtons.Tag, signature)) return;
        _selectionButtons.Tag = signature;
        _selectionButtons.Children.Clear();
        _selectionButtons.Children.Add(RotateThumb());
        _selectionButtons.Children.Add(BarButton("M18,9 A7,7 0 1 0 19,16 M18,3 L18,9 12,9", "Controls.Selection.RotateLeft", () => RotateSelection(-90)));
        _selectionButtons.Children.Add(BarButton("M6,9 A7,7 0 1 1 5,16 M6,3 L6,9 12,9", "Controls.Selection.RotateRight", () => RotateSelection(90)));
        if (CanGroupSelection)
            _selectionButtons.Children.Add(BarButton("M3,3 L14,3 14,14 3,14 Z M10,10 L21,10 21,21 10,21 Z", "Controls.Selection.Group", () => GroupSelection()));
        if (CanUngroupSelection)
            _selectionButtons.Children.Add(BarButton("M2,2 L10,2 10,10 2,10 Z M14,14 L22,14 22,22 14,22 Z M13,5 L19,5 19,11 M5,13 L5,19 11,19", "Controls.Selection.Ungroup", () => UngroupSelection()));
        if (strokes.Count == 0 && frames is [{ Item: NoteImage }])
            _selectionButtons.Children.Add(BarButton("M6,2 L6,18 22,18 M2,6 L18,6 18,22", "Controls.Selection.Crop", () => { if (SelectedImage is { } image) CropRequested?.Invoke(this, image); }));
        if (frames.Any(frame => frame.Item is NoteImage))
            _selectionButtons.Children.Add(BarButton("M5,11 L19,11 19,22 5,22 Z M8,11 L8,7 A4,4 0 0 1 16,7 L16,11", "Controls.Selection.Lock", () => LockSelectedImages()));
        _selectionButtons.Children.Add(BarButton("M8,8 L21,8 21,21 8,21 Z M4,16 L4,3 17,3", "Controls.Selection.Duplicate", DuplicateSelection));
        _selectionButtons.Children.Add(BarButton("M4,6 L20,6 M9,6 L9,3 15,3 15,6 M6,6 L7,21 17,21 18,6", "Controls.Selection.Delete", DeleteSelection));
    }

    private Thumb RotateThumb()
    {
        var thumb = new Thumb
        {
            Width = 44, Height = 44, Margin = new Thickness(0, 0, 2, 0), Cursor = Cursors.Hand, Focusable = true, IsTabStop = true,
            Template = IconTemplate(typeof(Thumb), "M20,12 A8,8 0 1 1 17,5.8 M20,3 L20,8 15,8", Color.FromRgb(232, 240, 255))
        };
        L.Bind(thumb, ToolTipProperty, "Controls.Selection.Rotate");
        L.Bind(thumb, AutomationProperties.NameProperty, "Controls.Selection.Rotate");
        L.Bind(thumb, AutomationProperties.HelpTextProperty, "Controls.Selection.RotateHelp");
        thumb.DragStarted += (_, _) => BeginRotationDrag();
        thumb.DragDelta += (_, _) => UpdateRotationDrag(Mouse.GetPosition(this));
        thumb.DragCompleted += (_, e) => FinishRotation(!e.Canceled);
        return thumb;
    }

    private Button BarButton(string icon, string label, Action action)
    {
        var button = new Button
        {
            Width = 44, Height = 44, Margin = new Thickness(0, 0, 2, 0), Focusable = true, Cursor = Cursors.Hand,
            Template = IconTemplate(typeof(Button), icon, Colors.Transparent)
        };
        L.Bind(button, ToolTipProperty, label);
        L.Bind(button, AutomationProperties.NameProperty, label);
        button.Click += (_, e) => { e.Handled = true; action(); };
        return button;
    }

    private static ControlTemplate IconTemplate(Type target, string icon, Color background)
    {
        var border = new FrameworkElementFactory(typeof(Border), "Chrome");
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(background));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        border.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        var path = new FrameworkElementFactory(typeof(Path));
        path.SetValue(Path.DataProperty, Geometry.Parse(icon));
        path.SetValue(Path.StrokeProperty, new SolidColorBrush(Color.FromRgb(37, 51, 74)));
        path.SetValue(Path.StrokeThicknessProperty, 1.8);
        path.SetValue(Path.StrokeLineJoinProperty, PenLineJoin.Round);
        path.SetValue(Path.StrokeStartLineCapProperty, PenLineCap.Round);
        path.SetValue(Path.StrokeEndLineCapProperty, PenLineCap.Round);
        path.SetValue(WidthProperty, 24.0);
        path.SetValue(HeightProperty, 24.0);
        path.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        path.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(path);
        var template = new ControlTemplate(target) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(232, 238, 246)), "Chrome"));
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(51, 111, 232)), "Chrome"));
        template.Triggers.Add(hover);
        template.Triggers.Add(focus);
        return template;
    }

    private void BeginRotationDrag()
    {
        var (strokes, frames) = SelectedTargets();
        if (strokes.Count + frames.Length == 0) return;
        CommitPendingEdits();
        var bounds = SelectionBounds(strokes, frames);
        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        var pointer = Mouse.GetPosition(this);
        _rotationDrag = new RotationDrag(center, Math.Atan2(pointer.Y - center.Y, pointer.X - center.X) * 180 / Math.PI,
            frames.Select(frame => new RotationFrame(frame, Canvas.GetLeft(frame), Canvas.GetTop(frame), RotationOf(frame))).ToArray(),
            strokes.Select(stroke => new RotationStroke(stroke, stroke.StylusPoints.Clone())).ToArray());
    }

    private void UpdateRotationDrag(Point pointer)
    {
        if (_rotationDrag is not { } drag || (pointer - drag.Center).Length < 4) return;
        var degrees = Math.Atan2(pointer.Y - drag.Center.Y, pointer.X - drag.Center.X) * 180 / Math.PI - drag.StartAngle;
        ShowRotationPreview(drag, SnapRotation(degrees, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
    }

    /// <summary>Snaps near right angles; Shift turns in 15° steps.</summary>
    public static double SnapRotation(double degrees, bool steps)
    {
        if (!double.IsFinite(degrees)) return 0;
        if (steps) return Math.Round(degrees / 15) * 15;
        var right = Math.Round(degrees / 90) * 90;
        return Math.Abs(degrees - right) <= RotationSnapDegrees ? right : degrees;
    }

    private void UpdateLockBadges(ScaleTransform scale)
    {
        foreach (var badge in _lockBadges.Values) _overlay.Children.Remove(badge);
        _lockBadges.Clear();
        if (_tool is not (InkTool.Select or InkTool.Lasso)) return;
        foreach (var frame in _frames.Where(frame => frame.Item is NoteImage { Locked: true }))
        {
            var image = (NoteImage)frame.Item;
            var badge = BarButton("M5,11 L19,11 19,22 5,22 Z M8,11 L8,7 A4,4 0 0 1 16,7 L16,11", "Controls.Selection.Unlock", () => UnlockImage(image));
            badge.Template = IconTemplate(typeof(Button), "M5,11 L19,11 19,22 5,22 Z M8,11 L8,7 A4,4 0 0 1 16,7 L16,11", Color.FromArgb(230, 255, 255, 255));
            badge.LayoutTransform = scale;
            var bounds = FrameBounds(frame);
            Canvas.SetLeft(badge, Math.Clamp(bounds.Right - 48 * scale.ScaleX, 0, Math.Max(0, Page.Width - 44 * scale.ScaleX)));
            Canvas.SetTop(badge, Math.Clamp(bounds.Top + 4 * scale.ScaleX, 0, Math.Max(0, Page.Height - 44 * scale.ScaleX)));
            _lockBadges[frame] = badge;
            _overlay.Children.Add(badge);
        }
    }
}
