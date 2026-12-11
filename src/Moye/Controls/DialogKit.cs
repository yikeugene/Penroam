using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Moye.Controls;

/// <summary>The three regions every dialog shares: a titled header, a body on the canvas tone and an action footer.</summary>
internal sealed class DialogLayout(Grid root, TextBlock title, TextBlock subtitle, Border body, TextBlock message, StackPanel leading, StackPanel actions)
{
    public Grid Root { get; } = root;
    public TextBlock Title { get; } = title;
    public TextBlock Subtitle { get; } = subtitle;
    public Border Body { get; } = body;
    /// <summary>Validation or status text shown beside the actions.</summary>
    public TextBlock Message { get; } = message;
    /// <summary>Secondary actions that sit at the left of the footer.</summary>
    public StackPanel Leading { get; } = leading;
    /// <summary>Closing actions, right-aligned with the primary action last.</summary>
    public StackPanel Actions { get; } = actions;
}

/// <summary>Builds dialogs that match the app's quiet card style without per-dialog styling code.</summary>
internal static class DialogKit
{
    internal const double Gutter = 24;
    private static readonly ConditionalWeakTable<Window, DialogLayout> Layouts = new();

    internal static Brush Brush(string key, byte r, byte g, byte b) =>
        Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(Color.FromRgb(r, g, b));
    internal static Brush Ink => Brush("Ink", 31, 42, 38);
    internal static Brush Muted => Brush("MutedInk", 102, 115, 109);
    internal static Brush Canvas => Brush("Canvas", 246, 246, 243);
    internal static Brush Surface => Brush("Surface", 255, 255, 255);
    internal static Brush Subtle => Brush("SubtleSurface", 241, 243, 239);
    internal static Brush Stroke => Brush("Stroke", 225, 229, 222);
    internal static Brush StrongStroke => Brush("StrongStroke", 200, 208, 201);
    internal static Brush Accent => Brush("Accent", 35, 100, 81);
    internal static Brush AccentSoft => Brush("AccentSoft", 228, 239, 232);
    internal static Brush Danger => Brush("Danger", 170, 65, 60);
    internal static Style? Style(string key) => Application.Current?.TryFindResource(key) as Style;

    /// <summary>Applies the shared window chrome. Pass NaN as height to size the window to its content.</summary>
    internal static void Prepare(Window window, Window? owner, string title, double width, double height)
    {
        window.Owner = owner?.IsLoaded == true ? owner : null; window.Title = title; window.Width = width;
        if (double.IsNaN(height)) window.SizeToContent = SizeToContent.Height; else window.Height = height;
        window.MaxHeight = SystemParameters.WorkArea.Height - 32; window.MaxWidth = SystemParameters.WorkArea.Width - 32;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner; window.ShowInTaskbar = false;
        window.Background = Canvas; window.Foreground = Ink; window.FontSize = 14;
        window.FontFamily = new FontFamily("Segoe UI, Microsoft JhengHei UI"); window.UseLayoutRounding = true;
    }

    /// <summary>Places the body between a header and a footer and makes the result the window's content. An empty title omits the header.</summary>
    internal static DialogLayout Compose(Window window, string title, string? subtitle, UIElement body, bool padBody = true)
    {
        var root = new Grid { Background = Canvas };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        var description = Hint(subtitle ?? ""); description.FontSize = 13; description.Margin = new Thickness(0, 6, 0, 0);
        description.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        var headerText = new StackPanel(); headerText.Children.Add(heading); headerText.Children.Add(description);
        // Tool palettes pass no title: the window caption names them and their search field leads.
        root.Children.Add(new Border
        {
            Background = Surface, BorderBrush = Stroke, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(Gutter, 20, Gutter, 16), Child = headerText,
            Visibility = string.IsNullOrWhiteSpace(title) ? Visibility.Collapsed : Visibility.Visible
        });

        var bodyHost = new Border { Child = body, Padding = padBody ? new Thickness(Gutter, 20, Gutter, 20) : new Thickness() };
        Grid.SetRow(bodyHost, 1); root.Children.Add(bodyHost);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var leading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var message = new TextBlock
        {
            Foreground = Danger, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0), FontSize = 13
        };
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(message, 1); Grid.SetColumn(actions, 2);
        footer.Children.Add(leading); footer.Children.Add(message); footer.Children.Add(actions);
        var footerHost = new Border
        {
            Background = Surface, BorderBrush = Stroke, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(Gutter, 12, Gutter, 12), Child = footer
        };
        Grid.SetRow(footerHost, 2); root.Children.Add(footerHost);

        window.Content = root;
        var layout = new DialogLayout(root, heading, description, bodyHost, message, leading, actions);
        Layouts.AddOrUpdate(window, layout);
        return layout;
    }

    /// <summary>Finds the layout of the dialog that contains the element, by walking up the logical tree.</summary>
    internal static DialogLayout? LayoutOf(DependencyObject element)
    {
        for (var current = element; current is not null; current = LogicalTreeHelper.GetParent(current))
            if (current is Window window && Layouts.TryGetValue(window, out var layout)) return layout;
        return null;
    }

    /// <summary>A vertical scroller for dialog bodies whose content can outgrow small windows.</summary>
    internal static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
    };

    /// <summary>A white rounded group with an optional heading and description.</summary>
    internal static Border Card(UIElement content, string? heading = null, string? description = null, double bottom = 16)
    {
        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(heading)) stack.Children.Add(Heading(heading));
        if (!string.IsNullOrWhiteSpace(description)) { var hint = Hint(description); hint.Margin = new Thickness(0, 2, 0, 0); stack.Children.Add(hint); }
        if (content is FrameworkElement element && stack.Children.Count > 0) element.Margin = new Thickness(element.Margin.Left, element.Margin.Top + 12, element.Margin.Right, element.Margin.Bottom);
        stack.Children.Add(content);
        return CardBorder(stack, bottom);
    }

    internal static Border CardBorder(UIElement child, double bottom = 16) => new()
    {
        Background = Surface, BorderBrush = Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, bottom), Child = child
    };

    internal static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(block, AutomationHeadingLevel.Level2);
        return block;
    }

    internal static TextBlock Hint(string text) => new()
    {
        Text = text, FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 18, Margin = new Thickness(0, 6, 0, 0)
    };

    /// <summary>A label above an input, with optional guidance below it. The label also names the input.</summary>
    internal static StackPanel Field(string label, FrameworkElement input, string? hint = null, double bottom = 14)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, bottom) };
        var caption = new Label
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, Target = input,
            Padding = new Thickness(0, 0, 0, 6), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ink
        };
        panel.Children.Add(caption); panel.Children.Add(input);
        if (!string.IsNullOrWhiteSpace(hint)) panel.Children.Add(Hint(hint));
        if (string.IsNullOrEmpty(AutomationProperties.GetName(input))) AutomationProperties.SetName(input, label);
        return panel;
    }

    /// <summary>An on/off setting row: label and description on the left, a switch on the right.</summary>
    internal static CheckBox Switch(string label, string? description, bool value)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Foreground = Ink });
        if (!string.IsNullOrWhiteSpace(description)) { var hint = Hint(description); hint.Margin = new Thickness(0, 2, 0, 0); text.Children.Add(hint); }
        var box = new CheckBox { Content = text, IsChecked = value, MinHeight = 52, VerticalContentAlignment = VerticalAlignment.Center };
        if (Style("SwitchCheckBox") is { } style) box.Style = style;
        AutomationProperties.SetName(box, label);
        if (!string.IsNullOrWhiteSpace(description)) AutomationProperties.SetHelpText(box, description);
        return box;
    }

    internal static Border Divider() => new() { Height = 1, Background = Stroke, Margin = new Thickness(0, 2, 0, 2), SnapsToDevicePixels = true };

    /// <summary>Stacks rows with hairline dividers between them, the way settings lists read.</summary>
    internal static StackPanel Rows(params UIElement[] rows)
    {
        var panel = new StackPanel();
        for (var index = 0; index < rows.Length; index++)
        {
            if (index > 0) panel.Children.Add(Divider());
            panel.Children.Add(rows[index]);
        }
        return panel;
    }

    internal static Button Primary(string text, bool isDefault = true) => FooterButton(text, "PrimaryButton", isDefault: isDefault);
    internal static Button Secondary(string text, bool isCancel = false) => FooterButton(text, "SecondaryButton", isCancel: isCancel);
    internal static Button Tonal(string text) => FooterButton(text, "TonalButton");

    private static Button FooterButton(string text, string style, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button
        {
            Content = text, IsDefault = isDefault, IsCancel = isCancel, MinHeight = 44, MinWidth = 96,
            Margin = new Thickness(8, 0, 0, 0)
        };
        if (Style(style) is { } resolved) button.Style = resolved;
        AutomationProperties.SetName(button, text);
        return button;
    }

    /// <summary>
    /// Two labelled inputs side by side. Labels, inputs and hints share rows so the inputs stay level
    /// even when one label wraps onto more lines than the other.
    /// </summary>
    internal static Grid FieldPair((string Label, FrameworkElement Input, string? Hint) left, (string Label, FrameworkElement Input, string? Hint) right, double gap = 16)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var row = 0; row < 3; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Add(int column, (string Label, FrameworkElement Input, string? Hint) field)
        {
            var caption = new Label
            {
                Content = new TextBlock { Text = field.Label, TextWrapping = TextWrapping.Wrap }, Target = field.Input, VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(0, 0, 0, 6), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ink
            };
            Grid.SetColumn(caption, column); grid.Children.Add(caption);
            Grid.SetColumn(field.Input, column); Grid.SetRow(field.Input, 1); grid.Children.Add(field.Input);
            if (string.IsNullOrEmpty(AutomationProperties.GetName(field.Input))) AutomationProperties.SetName(field.Input, field.Label);
            if (string.IsNullOrWhiteSpace(field.Hint)) return;
            var hint = Hint(field.Hint); Grid.SetColumn(hint, column); Grid.SetRow(hint, 2); grid.Children.Add(hint);
        }
        Add(0, left); Add(2, right);
        return grid;
    }
}
