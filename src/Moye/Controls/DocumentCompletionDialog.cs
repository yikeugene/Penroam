using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using L = Moye.Localization.LocalizationService;

namespace Moye.Controls;

public sealed class DocumentCompletionDialog : Window
{
    public DocumentCompletionDialog(Window owner, string path, int pages)
    {
        DialogKit.Prepare(this, null, L.Text("Controls.DocumentCompletion.Title"), 520, double.NaN);
        Owner = owner; ResizeMode = ResizeMode.NoResize;
        // A finished export is a short confirmation: what was written, where, and what to do next.
        var file = new DockPanel();
        var glyph = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = DialogKit.AccentSoft, Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock { Text = "\uE8A5", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18,
                Foreground = DialogKit.Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        file.Children.Add(glyph);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = Path.GetFileName(path), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        var folder = DialogKit.Hint(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ""); folder.Margin = new Thickness(0, 2, 0, 0); names.Children.Add(folder);
        file.Children.Add(names);
        var layout = DialogKit.Compose(this, L.Text("Controls.DocumentCompletion.Exported", pages, L.Text(pages == 1 ? "Controls.Common.PageSingular" : "Controls.Common.PagePlural")), null, DialogKit.CardBorder(file, 0));
        var error = layout.Message;
        void Add(string text, Action action)
        {
            var button = DialogKit.Secondary(text); button.Margin = new Thickness(0, 0, 8, 0);
            button.Click += (_, _) => { try { action(); } catch (Exception ex) { error.Text = ex.Message; } }; layout.Leading.Children.Add(button);
        }
        Add(L.Text("Controls.DocumentCompletion.Open"), () => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));
        Add(L.Text("Controls.DocumentCompletion.ShowFolder"), () => Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, Arguments = "/select,\"" + Path.GetFullPath(path) + "\"" }));
        var done = DialogKit.Primary(L.Text("Controls.Common.Done")); done.IsCancel = true;
        done.Click += (_, _) => DialogResult = true; layout.Actions.Children.Add(done);
    }
}
