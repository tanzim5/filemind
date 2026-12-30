using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileMind;

/// <summary>Development aid (FILEMIND_DEV_NAMES): lists what can be reached with the keyboard but would be read out without a name.</summary>
internal static class NameCheck
{
    public static readonly bool On = Environment.GetEnvironmentVariable("FILEMIND_DEV_NAMES") is { Length: > 0 };

    public static void Run(string where, DependencyObject root)
    {
        int seen = 0, small = 0;
        var bad = new Dictionary<string, int>();
        void Walk(DependencyObject at, string path)
        {
            if (at is UIElement { Visibility: Visibility.Collapsed }) return;
            if (at is TextBlock { Text.Length: > 0 } text && text.FontSize < 12 && !text.FontFamily.Source.Contains("Icons")) { small++; Count($"small text {text.FontSize}: {text.Text}"); }
            if (at is Control { IsTabStop: true, IsEnabled: true } c and not ScrollViewer and not Page and not UserControl)
            {
                seen++;
                var name = "";
                try { name = FrameworkElementAutomationPeer.CreatePeerForElement(c)?.GetName() ?? ""; } catch (Exception) { }
                if (name.Trim().Length == 0 || name.StartsWith("Microsoft.UI") || name.StartsWith("FileMind.")) Count($"no name: {c.GetType().Name} {c.Name} in {path}");
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
                Walk(VisualTreeHelper.GetChild(at, i), at is FrameworkElement { Name.Length: > 0 } f ? f.Name : path);
        }
        void Count(string what) => bad[what] = bad.GetValueOrDefault(what) + 1;
        Walk(root, "");
        App.Log("names", null, $"{where}: {seen} controls, {bad.Where(b => b.Key.StartsWith("no name")).Sum(b => b.Value)} without a name, {small} small texts" + string.Concat(bad.Select(b => $"\n    {b.Value}x {b.Key}")));
    }
}
