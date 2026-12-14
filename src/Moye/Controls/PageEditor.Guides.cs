using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Moye.Models;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

/// <summary>
/// Ruler and protractor over the page. They are drawing aids only: never saved, exported
/// or included in thumbnails. Their handles move and turn them; the pen draws through them.
/// </summary>
public sealed partial class PageEditor
{
    private readonly GuideVisual _guideVisual = new();
    private readonly List<(Thumb Handle, Func<Point> Anchor)> _guideHandles = [];
    private RulerGuide? _ruler;
    private ProtractorGuide? _protractor;

    public RulerGuide? Ruler => _ruler;
    public ProtractorGuide? Protractor => _protractor;

    public bool ShowRuler
    {
        get => _ruler is not null;
        set
        {
            if (value == ShowRuler) return;
            _ruler = value ? new RulerGuide { Center = new Point(Page.Width / 2, Page.Height * .4), Length = Math.Min(640, Page.Width * .8) } : null;
            UpdateGuides();
        }
    }

    public bool ShowProtractor
    {
        get => _protractor is not null;
        set
        {
            if (value == ShowProtractor) return;
            _protractor = value ? new ProtractorGuide { Center = new Point(Page.Width / 2, Page.Height * .6), Radius = Math.Min(150, Page.Width * .3) } : null;
            UpdateGuides();
        }
    }

    /// <summary>Moves the visible guides to a page point, such as the middle of the window.</summary>
    public void PlaceGuides(Point center)
    {
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y)) return;
        center = new Point(Math.Clamp(center.X, 0, Page.Width), Math.Clamp(center.Y, 0, Page.Height));
        if (_ruler is not null) _ruler.Center = new Point(center.X, Math.Max(0, center.Y - 120));
        if (_protractor is not null) _protractor.Center = new Point(center.X, Math.Min(Page.Height, center.Y + 160));
        UpdateGuides();
    }

    private void InitializeGuides()
    {
        _overlay.Children.Insert(0, _guideVisual);
        _ink.GuideSnap = (start, zoom, width) =>
            _tool is InkTool.Pen or InkTool.Highlighter ? _protractor?.Begin(start, zoom, width) ?? _ruler?.Begin(start, zoom, width) : null;
    }

    private void UpdateGuides()
    {
        // Rebuilding would drop the mouse capture of a handle being dragged.
        if (_guideHandles.Any(item => item.Handle.IsDragging)) { PositionGuideHandles(); return; }
        foreach (var (handle, _) in _guideHandles) _overlay.Children.Remove(handle);
        _guideHandles.Clear();
        _guideVisual.Ruler = _ruler;
        _guideVisual.Protractor = _protractor;
        _guideVisual.Width = Page.Width; _guideVisual.Height = Page.Height;
        _guideVisual.InvalidateVisual();
        const string move = "M12,3 L12,21 M3,12 L21,12 M12,3 L9,6 M12,3 L15,6 M12,21 L9,18 M12,21 L15,18 M3,12 L6,9 M3,12 L6,15 M21,12 L18,9 M21,12 L18,15";
        const string turn = "M20,12 A8,8 0 1 1 17,5.8 M20,3 L20,8 15,8";
        if (_ruler is { } ruler)
        {
            AddGuideHandle(move, "Controls.Guides.MoveRuler", () => ruler.Center, (dx, dy) => ruler.Center = Clamp(ruler.Center + new Vector(dx, dy)));
            AddGuideHandle(turn, "Controls.Guides.TurnRuler", () => ruler.Center + ruler.Axis * (ruler.Length / 2 - 30 / DisplayZoom),
                (_, _) => ruler.Angle = AngleTo(ruler.Center), turns: true);
        }
        if (_protractor is { } protractor)
        {
            AddGuideHandle(move, "Controls.Guides.MoveProtractor", () => protractor.Center - protractor.Direction(90) * (40 / DisplayZoom),
                (dx, dy) => protractor.Center = Clamp(protractor.Center + new Vector(dx, dy)));
            AddGuideHandle(turn, "Controls.Guides.TurnProtractor", () => protractor.Center + protractor.Direction(0) * (protractor.Radius + 30 / DisplayZoom),
                (_, _) => protractor.Angle = AngleTo(protractor.Center), turns: true);
        }
        PositionGuideHandles();
    }

    private double AngleTo(Point center)
    {
        var pointer = Mouse.GetPosition(this) - center;
        return SnapRotation(Math.Atan2(pointer.Y, pointer.X) * 180 / Math.PI, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private Point Clamp(Point point) => new(Math.Clamp(point.X, 0, Page.Width), Math.Clamp(point.Y, 0, Page.Height));

    private void PositionGuideHandles()
    {
        var zoom = DisplayZoom;
        foreach (var (handle, anchor) in _guideHandles)
        {
            var center = anchor();
            handle.LayoutTransform = new ScaleTransform(1 / zoom, 1 / zoom);
            Canvas.SetLeft(handle, center.X - 22 / zoom);
            Canvas.SetTop(handle, center.Y - 22 / zoom);
        }
        _guideVisual.InvalidateVisual();
    }

    private void AddGuideHandle(string icon, string label, Func<Point> anchor, Action<double, double> drag, bool turns = false)
    {
        var handle = new Thumb
        {
            Width = 44, Height = 44, Cursor = turns ? Cursors.Hand : Cursors.SizeAll, Focusable = true, IsTabStop = true,
            Template = IconTemplate(typeof(Thumb), icon, Color.FromArgb(235, 255, 255, 255))
        };
        L.Bind(handle, ToolTipProperty, label);
        L.Bind(handle, AutomationProperties.NameProperty, label);
        L.Bind(handle, AutomationProperties.HelpTextProperty, turns ? "Controls.Guides.TurnHelp" : "Controls.Guides.MoveHelp");
        // Thumb deltas are in the handle's counter-scaled space; convert them to page DIP.
        handle.DragDelta += (_, e) => { drag(e.HorizontalChange / DisplayZoom, e.VerticalChange / DisplayZoom); PositionGuideHandles(); };
        handle.KeyDown += (_, e) =>
        {
            if (turns)
            {
                // Arrow keys turn by one degree, or fifteen with Shift.
                var degrees = (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 15 : 1) * (e.Key is Key.Left or Key.Up ? -1 : e.Key is Key.Right or Key.Down ? 1 : 0);
                if (degrees == 0) return;
                if (label.EndsWith("Ruler", StringComparison.Ordinal) && _ruler is { } ruler) ruler.Angle += degrees;
                else if (_protractor is { } protractor) protractor.Angle += degrees;
            }
            else
            {
                var step = (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1) / DisplayZoom;
                (double X, double Y)? delta = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => null };
                if (delta is not { } value) return;
                drag(value.X, value.Y);
            }
            PositionGuideHandles();
            e.Handled = true;
        };
        _guideHandles.Add((handle, anchor));
        _overlay.Children.Add(handle);
    }
}
