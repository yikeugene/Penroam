using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Moye.Localization;

namespace Moye.UiPreview;

/// <summary>Checks the native WPF controls and saved language in a disposable library.</summary>
internal sealed class BilingualDesktopCheck(string output)
{
    private readonly string _library = Path.Combine(output, "library");
    private readonly List<string> _checks = [];

    public static int Run(string artifacts)
    {
        var output = Path.Combine(artifacts, "bilingual-desktop", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        Console.WriteLine("Live desktop check results: " + output);
        var check = new BilingualDesktopCheck(output);
        string? error = null;
        try
        {
            check.RunSession(check.CheckChineseDialog);
            check.RunSession(check.CheckRestart);
        }
        catch (Exception ex)
        {
            error = ex.ToString();
            Console.Error.WriteLine(error);
        }
        File.WriteAllText(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(
            new { passed = error is null, checks = check._checks, error }, new JsonSerializerOptions { WriteIndented = true }));
        return error is null ? 0 : 1;
    }

    private void RunSession(Action<AutomationElement, Process> verify)
    {
        // Use the same host when the preview runs via a repository-local dotnet.
        var host = Environment.ProcessPath!;
        var useDotnet = string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(useDotnet ? host : Path.Combine(AppContext.BaseDirectory, "Penroam.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (useDotnet) start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Penroam.dll"));
        start.ArgumentList.Add("--data-dir");
        start.ArgumentList.Add(_library);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Penroam.");
        try
        {
            WaitFor(() =>
            {
                process.Refresh();
                if (process.HasExited) throw new InvalidOperationException($"Penroam exited during startup ({process.ExitCode}).");
                return process.MainWindowHandle != 0;
            }, "Isolated application window opened");
            var window = AutomationElement.FromHandle(process.MainWindowHandle);
            SetForegroundWindow(process.MainWindowHandle);
            WaitFor(() => FindById(window, "HomeLanguageSelector")?.Current.IsEnabled == true, "Language selector is ready");
            verify(window, process);
            ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
            if (!process.WaitForExit(20000) || process.ExitCode != 0)
                throw new InvalidOperationException("Penroam did not close cleanly.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
    }

    private void CheckChineseDialog(AutomationElement window, Process process)
    {
        WaitFor(() => HasHomeTitle(window, "en"), "Fresh library opens in English");
        var selector = SelectLanguage(window, "繁體中文");
        WaitFor(() => HasHomeTitle(window, "zh-TW") && StoredLanguage() == "zh-TW",
            "Home and saved preference switch to Traditional Chinese");
        Capture(process.MainWindowHandle, "home-zh-TW.png");
        selector.SetFocus();
        WaitFor(() => selector.Current.HasKeyboardFocus || selector.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true)) is not null, "Selector accepts keyboard focus");

        var open = (InvokePattern)RequireControl(window, "HomeNewNotebookButton").GetCurrentPattern(InvokePattern.Pattern);
        // WPF may keep this UIA call on the dialog's modal message loop until it closes.
        var opening = Task.Run(open.Invoke);
        var dialog = WaitForElement(() => FindNotebookDialog(window, process.Id), "New notebook dialog opened");
        var cancel = RequireControl(dialog, "NotebookCancelButton");
        WaitFor(() => cancel.Current.Name == LocalizationService.GetText("Controls.Common.Cancel", "zh-TW") &&
            RequireControl(dialog, "NotebookCreateButton").Current.Name == LocalizationService.GetText("Controls.Notebook.Create", "zh-TW"),
            "Dialog actions display Traditional Chinese labels");
        var title = (ValuePattern)RequireControl(dialog, "NotebookTitleInput").GetCurrentPattern(ValuePattern.Pattern);
        const string mixedTitle = "New notebook · 中文內容保留";
        title.SetValue(mixedTitle);
        WaitFor(() => title.Current.Value == mixedTitle, "Notebook title preserves mixed-language input");
        Capture(dialog.Current.NativeWindowHandle, "new-notebook-zh-TW.png");

        ((InvokePattern)cancel.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        opening.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        WaitFor(() => window.Current.IsEnabled && FindNotebookDialog(window, process.Id) is null,
            "Cancel dismisses the dialog and enables home");
    }

    private void CheckRestart(AutomationElement window, Process process)
    {
        WaitFor(() => HasHomeTitle(window, "zh-TW"), "Restart restores Traditional Chinese");
        SelectLanguage(window, "English");
        WaitFor(() => HasHomeTitle(window, "en") && StoredLanguage() == "en", "Home and saved preference switch back to English");
        Capture(process.MainWindowHandle, "home-en.png");
    }

    private AutomationElement SelectLanguage(AutomationElement window, string label)
    {
        var selector = RequireControl(window, "HomeLanguageSelector");
        selector.SetFocus();
        var combo = (ExpandCollapsePattern)selector.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        combo.Expand();
        var item = WaitForElement(() => selector.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, label)), "Language option is available: " + label);
        ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        if (combo.Current.ExpandCollapseState == ExpandCollapseState.Expanded) combo.Collapse();
        return selector;
    }

    private static AutomationElement? FindNotebookDialog(AutomationElement window, int processId)
    {
        var windows = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window));
        foreach (var candidates in new[] { window.FindAll(TreeScope.Descendants, windows),
                     AutomationElement.RootElement.FindAll(TreeScope.Children, windows) })
            foreach (AutomationElement candidate in candidates)
                if (candidate.Current.NativeWindowHandle != window.Current.NativeWindowHandle && FindById(candidate, "NotebookTitleInput") is not null)
                    return candidate;
        return null;
    }

    private static bool HasHomeTitle(AutomationElement window, string language) => window.FindFirst(TreeScope.Descendants,
        new AndCondition(new PropertyCondition(AutomationElement.NameProperty, LocalizationService.GetText("Shell.YourNotebooks", language)),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false))) is not null;

    private static AutomationElement? FindById(AutomationElement root, string id) =>
        root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

    private static AutomationElement RequireControl(AutomationElement root, string id) =>
        FindById(root, id) ?? throw new InvalidOperationException("Missing control: " + id);

    private string? StoredLanguage()
    {
        var path = Path.Combine(_library, "workspace-preferences.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var preferences = JsonDocument.Parse(File.ReadAllBytes(path));
            return preferences.RootElement.GetProperty("uiLanguage").GetString();
        }
        catch (IOException) { return null; }
    }

    private AutomationElement WaitForElement(Func<AutomationElement?> find, string description)
    {
        AutomationElement? result = null;
        WaitFor(() => (result = find()) is not null, description);
        return result!;
    }

    private void WaitFor(Func<bool> ready, string description)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(25))
        {
            if (ready())
            {
                _checks.Add(description);
                Console.WriteLine("PASS " + description);
                return;
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException(description);
    }

    private void Capture(nint windowHandle, string name)
    {
        if (!GetWindowRect(windowHandle, out var rect)) throw new InvalidOperationException("Window bounds unavailable.");
        using var image = new Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top);
        using (var graphics = Graphics.FromImage(image))
        {
            var dc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(windowHandle, dc, 2)) throw new InvalidOperationException("Window capture failed.");
            }
            finally { graphics.ReleaseHdc(dc); }
        }
        image.Save(Path.Combine(output, name), ImageFormat.Png);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out NativeRect bounds);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint handle, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
}
