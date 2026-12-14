using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moye.Models;

namespace Moye.Controls;

/// <summary>
/// Paper color, guide spacing and guide rotation. The default is the original white,
/// template-spaced, upright paper, so legacy pages render exactly as before.
/// </summary>
public readonly record struct PaperStyle(Color Background, double Spacing, int Rotation)
{
    public static PaperStyle Default => new(Colors.White, 0, 0);
    public static PaperStyle Of(NotePage page) => new(PageAppearance.PaperColor(page), page.PaperSpacing, page.PaperRotation);
    public bool IsDark => PageAppearance.IsDark(Background);
    /// <summary>The template's own spacing unless a valid custom spacing was chosen.</summary>
    public double SpacingOr(double templateSpacing) =>
        double.IsFinite(Spacing) && Spacing >= PageAppearance.MinimumSpacing && Spacing <= PageAppearance.MaximumSpacing ? Spacing : templateSpacing;
}

/// <summary>Shared document-coordinate paper marks for screen, thumbnails, and vector PDF output.</summary>
public static class PaperPattern
{
    public readonly record struct Line(Point Start, Point End, Color Color, double Thickness);
    public readonly record struct Dot(Point Center, Color Color, double Radius);
    public readonly record struct Label(string Text, Point Position, double FontSize, Color Color);
    private static readonly Color RuleColor = Color.FromRgb(221, 231, 242);
    private static readonly Color GuideColor = Color.FromRgb(190, 207, 228);
    private static readonly Color DotColor = Color.FromRgb(174, 191, 212);
    private static readonly Color LabelColor = Color.FromRgb(91, 112, 134);
    // Dark paper: guides stay quiet next to light ink.
    private static readonly Color DarkRuleColor = Color.FromRgb(80, 91, 102);
    private static readonly Color DarkGuideColor = Color.FromRgb(108, 122, 137);
    private static readonly Color DarkDotColor = Color.FromRgb(112, 126, 141);
    private static readonly Color DarkLabelColor = Color.FromRgb(150, 164, 178);
    public const double DefaultRuleSpacing = 32;
    public const double DefaultGridSpacing = 24;
    public const double DefaultGraphSpacing = 12;

    /// <summary>Default spacing of a template's repeating guides; zero when it has none.</summary>
    public static double TemplateSpacing(PaperTemplate template) => template switch
    {
        PaperTemplate.Ruled or PaperTemplate.Cornell => DefaultRuleSpacing,
        PaperTemplate.Grid or PaperTemplate.DotGrid => DefaultGridSpacing,
        PaperTemplate.Graph => DefaultGraphSpacing,
        _ => 0
    };

    /// <summary>Unrotated guide-area size for a displayed size: a quarter turn swaps width and height.</summary>
    public static Size UnrotatedSize(double width, double height, int rotation) =>
        rotation is 90 or 270 ? new Size(height, width) : new Size(width, height);

    /// <summary>Maps unrotated guide coordinates to the displayed, clockwise-rotated area.</summary>
    public static Matrix RotationMatrix(int rotation, double displayWidth, double displayHeight) => rotation switch
    {
        90 => new Matrix(0, 1, -1, 0, displayWidth, 0),
        180 => new Matrix(-1, 0, 0, -1, displayWidth, displayHeight),
        270 => new Matrix(0, -1, 1, 0, 0, displayHeight),
        _ => Matrix.Identity
    };

    public static IEnumerable<Line> Lines(PaperTemplate template, double width, double height) => Lines(template, width, height, PaperStyle.Default);

    public static IEnumerable<Line> Lines(PaperTemplate template, double width, double height, PaperStyle style)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) yield break;
        var ruleColor = style.IsDark ? DarkRuleColor : RuleColor;
        var guideColor = style.IsDark ? DarkGuideColor : GuideColor;
        if (template == PaperTemplate.Ruled && width > 80)
        {
            var rule = style.SpacingOr(DefaultRuleSpacing);
            for (double y = 80; y < height - 32; y += rule)
                yield return new(new Point(40, y), new Point(width - 40, y), ruleColor, .7);
        }
        else if (template is PaperTemplate.Grid or PaperTemplate.Graph)
        {
            var spacing = style.SpacingOr(template == PaperTemplate.Grid ? DefaultGridSpacing : DefaultGraphSpacing);
            for (var i = 1; i * spacing < width; i++)
            {
                var major = template == PaperTemplate.Graph && i % 5 == 0;
                yield return new(new Point(i * spacing, 0), new Point(i * spacing, height),
                    major ? guideColor : ruleColor, major ? 1 : template == PaperTemplate.Graph ? .5 : .7);
            }
            for (var i = 1; i * spacing < height; i++)
            {
                var major = template == PaperTemplate.Graph && i % 5 == 0;
                yield return new(new Point(0, i * spacing), new Point(width, i * spacing),
                    major ? guideColor : ruleColor, major ? 1 : template == PaperTemplate.Graph ? .5 : .7);
            }
        }
        else if (template == PaperTemplate.Meeting)
        {
            var scale = MeetingScale(height);
            var left = Math.Min(40, width * .1);
            foreach (var band in MeetingBands(height))
                for (var y = band.Top + 40 * scale; y <= band.Bottom + .01; y += 32 * scale)
                    yield return new(new Point(left, y), new Point(width - left, y), ruleColor, .7);
        }
        else if (template == PaperTemplate.Cornell)
        {
            var left = Math.Min(40, width * .1);
            var right = width - left;
            var top = Math.Min(80, height * .15);
            var bottom = height - Math.Min(40, height * .08);
            var summary = top + (bottom - top) * .78;
            var divider = left + (right - left) * .28;
            yield return new(new Point(left, top), new Point(right, top), guideColor, 1);
            yield return new(new Point(left, summary), new Point(right, summary), guideColor, 1);
            yield return new(new Point(divider, top), new Point(divider, summary), guideColor, 1);
            var notesLeft = divider + Math.Min(16, (right - divider) * .06);
            var rule = style.SpacingOr(DefaultRuleSpacing);
            for (var y = top + rule; y < summary - 8; y += rule)
                yield return new(new Point(notesLeft, y), new Point(right, y), ruleColor, .7);
        }
    }

    public static double MeetingScale(double height) => Math.Min(1, height / 1122.519685);

    private static IEnumerable<(string Name, double Top, double Bottom)> MeetingBands(double height)
    {
        var scale = MeetingScale(height);
        yield return ("TITLE", 64 * scale, 112 * scale);
        yield return ("DATE / TIME", 120 * scale, 168 * scale);
        yield return ("ATTENDEES", 176 * scale, 224 * scale);
        yield return ("AGENDA", 232 * scale, 304 * scale);
        yield return ("DISCUSSION / NOTES", 320 * scale, height - 352 * scale);
        yield return ("DECISIONS", height - 336 * scale, height - 224 * scale);
        yield return ("ACTION ITEMS  /  OWNER  /  DUE DATE", height - 208 * scale, height - 32 * scale);
    }

    public static IEnumerable<Label> Labels(PaperTemplate template, double width, double height) => Labels(template, width, height, PaperStyle.Default);

    public static IEnumerable<Label> Labels(PaperTemplate template, double width, double height, PaperStyle style)
    {
        if (template != PaperTemplate.Meeting || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) yield break;
        var scale = Math.Min(MeetingScale(height), width / 500);
        var left = Math.Min(40, width * .1);
        var color = style.IsDark ? DarkLabelColor : LabelColor;
        yield return new("MEETING NOTES", new Point(left, 28 * MeetingScale(height)), 20 * scale, color);
        foreach (var band in MeetingBands(height))
            yield return new(band.Name, new Point(left, band.Top), 11 * scale, color);
    }

    public static IEnumerable<Dot> Dots(PaperTemplate template, double width, double height) => Dots(template, width, height, PaperStyle.Default);

    public static IEnumerable<Dot> Dots(PaperTemplate template, double width, double height, PaperStyle style)
    {
        if (template != PaperTemplate.DotGrid || !double.IsFinite(width) || !double.IsFinite(height)) yield break;
        var spacing = style.SpacingOr(DefaultGridSpacing);
        var color = style.IsDark ? DarkDotColor : DotColor;
        for (double y = spacing; y <= height - spacing; y += spacing)
            for (double x = spacing; x <= width - spacing; x += spacing)
                yield return new(new Point(x, y), color, 1.3);
    }

    public static void Draw(DrawingContext drawing, PaperTemplate template, double width, double height) => Draw(drawing, template, width, height, PaperStyle.Default);

    public static void Draw(DrawingContext drawing, PaperTemplate template, double width, double height, PaperStyle style)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        var bounds = new Rect(0, 0, width, height);
        drawing.PushClip(new RectangleGeometry(bounds));
        drawing.DrawRectangle(BackgroundBrush(style), null, bounds);
        // Guides are generated for the unrotated paper, then turned with it.
        var size = UnrotatedSize(width, height, style.Rotation);
        drawing.PushTransform(new MatrixTransform(RotationMatrix(style.Rotation, width, height)));
        width = size.Width; height = size.Height;
        var pens = new Dictionary<(Color, double), Pen>();
        foreach (var line in Lines(template, width, height, style))
        {
            if (!pens.TryGetValue((line.Color, line.Thickness), out var pen))
            {
                pen = new Pen(new SolidColorBrush(line.Color), line.Thickness);
                pen.Freeze();
                pens[(line.Color, line.Thickness)] = pen;
            }
            drawing.DrawLine(pen, line.Start, line.End);
        }
        foreach (var label in Labels(template, width, height, style))
        {
            var formatted = new FormattedText(label.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), label.FontSize, new SolidColorBrush(label.Color), 1);
            drawing.DrawText(formatted, label.Position);
        }
        SolidColorBrush? dotBrush = null;
        foreach (var dot in Dots(template, width, height, style))
        {
            if (dotBrush is null || dotBrush.Color != dot.Color)
            {
                dotBrush = new SolidColorBrush(dot.Color);
                dotBrush.Freeze();
            }
            drawing.DrawEllipse(dotBrush, null, dot.Center, dot.Radius, dot.Radius);
        }
        drawing.Pop();
        drawing.Pop();
    }

    public static void Draw(DrawingContext drawing, PaperTemplate template, double width, double height, PaperPageLayout? layout)
        => Draw(drawing, template, width, height, layout, PaperStyle.Default);

    public static void Draw(DrawingContext drawing, PaperTemplate template, double width, double height, PaperPageLayout? layout, PaperStyle style)
    {
        if (layout is null) { Draw(drawing, template, width, height, style); return; }
        drawing.DrawRectangle(BackgroundBrush(style), null, new Rect(0, 0, width, height));
        drawing.PushTransform(new TranslateTransform(layout.X, layout.Y));
        Draw(drawing, template, layout.Width, layout.Height, style);
        drawing.Pop();
    }

    private static SolidColorBrush BackgroundBrush(PaperStyle style)
    {
        if (style.Background == Colors.White) return Brushes.White;
        var brush = new SolidColorBrush(style.Background);
        brush.Freeze();
        return brush;
    }
}

/// <summary>Paper is drawn in document DIP coordinates; it never owns input.</summary>
public sealed class PaperVisual : FrameworkElement
{
    private PaperTemplate _template;
    private BitmapSource? _pdf;
    private Rect? _pdfBounds;
    private PaperPageLayout? _paperLayout;
    private PaperStyle _style = PaperStyle.Default;
    public PaperTemplate Template { get => _template; set { _template = value; InvalidateVisual(); } }
    public PaperStyle Appearance { get => _style; set { _style = value; InvalidateVisual(); } }
    public BitmapSource? PdfBackground { get => _pdf; set { _pdf = value; InvalidateVisual(); } }
    public Rect? PdfBounds { get => _pdfBounds; set { _pdfBounds = value; InvalidateVisual(); } }
    public PaperPageLayout? PaperLayout { get => _paperLayout; set { _paperLayout = value; InvalidateVisual(); } }

    public PaperVisual() => IsHitTestVisible = false;

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(RenderSize);
        if (_pdf is not null)
        {
            dc.DrawRectangle(Brushes.White, null, bounds);
            dc.DrawImage(_pdf, _pdfBounds ?? bounds);
            return;
        }
        PaperPattern.Draw(dc, _template, ActualWidth, ActualHeight, _paperLayout, _style);
    }
}
