using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FileMind.Pages;

/// <summary>Leaving a folder out of File Mind, from wherever a folder or one of its files is shown. Nothing on disk is touched.</summary>
internal static class LeaveOut
{
    /// <summary>The library folders: those are forgotten, not left out.</summary>
    public static IReadOnlyList<string> Roots { get; set; } = [];
    /// <summary>Something was left out or brought back.</summary>
    public static event Action? Changed;

    private const string Glyph = "\uED1A";
    public static string NameOf(string path) => Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path;

    /// <summary>"Leave this folder out", or a choice of the folders around it. Null when there is none to leave out.</summary>
    public static MenuFlyoutItemBase? Item(string folder)
    {
        var around = FolderOrder.Around(folder, Roots);
        if (around.Count == 0) return null;
        if (around.Count == 1)
        {
            var one = new MenuFlyoutItem { Text = $"Leave “{Short(NameOf(folder))}” out", Icon = new FontIcon { Glyph = Glyph } };
            one.Click += async (_, _) => await DoAsync(around[0]);
            return one;
        }
        var sub = new MenuFlyoutSubItem { Text = "Leave a folder out", Icon = new FontIcon { Glyph = Glyph } };
        foreach (var path in around)
        {
            var item = new MenuFlyoutItem { Text = Short(NameOf(path)) };
            ToolTipService.SetToolTip(item, path);
            item.Click += async (_, _) => await DoAsync(path);
            sub.Items.Add(item);
        }
        return sub;
    }

    private static string Short(string s) => s.Length > 34 ? s[..33] + "…" : s;

    public static async Task DoAsync(string path)
    {
        if (await SetAsync(path, true) is not { } now) return;
        var files = now.Out.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))?.Files ?? 0;
        App.Window?.Offer($"“{Short(NameOf(path))}” is left out{(files == 1 ? ", 1 file" : files > 0 ? $", {files:N0} files" : "")}. Nothing was deleted.", "Undo", async () => await SetAsync(path, null));
    }

    /// <summary>True: out. False: stays in although the folder around it is out. Null: no rule any more.</summary>
    public static async Task<LeftOut?> SetAsync(string path, bool? leave)
    {
        if (AppRuntime.Current.Api is not { } api) return null;
        try
        {
            var now = await api.LeaveOutAsync(path, leave);
            LibraryPage.Current?.RefreshAfterLeaveOut(leave == true ? path : null);
            Changed?.Invoke();
            return now;
        }
        catch (Exception ex)
        {
            App.Log("leave-out", ex, ex.Message);
            App.Window?.Offer("That didn't work: " + ex.Message, "OK", () => { });
            return null;
        }
    }
}

/// <summary>Settings: the folders that are left out, folders worth leaving out, and a way to pick one.</summary>
public sealed partial class LeftOutPanel : StackPanel
{
    private readonly StackPanel _out = new() { Spacing = 8 }, _ideas = new() { Spacing = 8 };

    public LeftOutPanel()
    {
        Spacing = 12;
        var pick = new Button { Content = "Leave out a folder…", Style = Ui.Style("GlassButton") };
        pick.Click += async (_, _) => { if (await PickAsync() is { } path) await LeaveOut.DoAsync(path); };
        Children.Add(new TextBlock { Text = "Left out", Style = Ui.Style("SectionLabel") });
        Children.Add(new TextBlock { Text = "They are not read, and nothing in them shows up anywhere. Your files stay where they are.", Style = Ui.Style("SecondaryText"), TextWrapping = TextWrapping.Wrap });
        Children.Add(_out); Children.Add(_ideas); Children.Add(pick);
        void Again() => DispatcherQueue.TryEnqueue(async () => await FillAsync());
        Loaded += async (_, _) => { LeaveOut.Changed += Again; await FillAsync(); };
        Unloaded += (_, _) => LeaveOut.Changed -= Again;
    }

    private static async Task<string?> PickAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async Task FillAsync()
    {
        if (AppRuntime.Current.Api is not { } api) return;
        try
        {
            var now = await api.GetLeftOutAsync();
            _out.Children.Clear(); _ideas.Children.Clear();
            foreach (var f in now.Out)
            {
                var inside = now.Kept.Where(k => k.StartsWith(f.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
                _out.Children.Add(Row(f.Path, f.Files == 1 ? "1 file" : $"{f.Files:N0} files",
                    ("Keep one inside", async () => { if (await PickAsync() is { } p) await LeaveOut.SetAsync(p, false); }), ("Bring back", async () => await LeaveOut.SetAsync(f.Path, null))));
                foreach (var k in inside)
                {
                    var row = Row(k, "Stays in", ("Leave out too", async () => await LeaveOut.SetAsync(k, null)));
                    row.Margin = new Thickness(20, 0, 0, 0);
                    _out.Children.Add(row);
                }
            }
            if (now.Suggested.Count == 0) return;
            _ideas.Children.Add(new TextBlock { Text = "Probably not yours", Margin = new Thickness(0, 4, 0, 0) });
            foreach (var f in now.Suggested) _ideas.Children.Add(Row(f.Path, $"{f.Files:N0} files. {f.Why}.", ("Leave out", async () => await LeaveOut.DoAsync(f.Path))));
        }
        catch (Exception ex) { App.Log("leave-out", ex, ex.Message); }
    }

    private static Grid Row(string path, string about, params (string Text, Func<Task> Do)[] actions)
    {
        var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition() } };
        var text = new StackPanel
        {
            Spacing = 1, VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = LeaveOut.NameOf(path), TextTrimming = TextTrimming.CharacterEllipsis }, new TextBlock { Text = about, Style = Ui.Style("SecondaryText"), FontSize = 12, TextWrapping = TextWrapping.Wrap } },
        };
        ToolTipService.SetToolTip(text, path);
        row.Children.Add(text);
        foreach (var (label, act) in actions)
        {
            var b = new Button { Content = new TextBlock { Text = label, FontSize = 12.5 }, Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 4, 10, 5), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(b, $"{label}: {LeaveOut.NameOf(path)}");
            b.Click += async (_, _) => await act();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(b, row.ColumnDefinitions.Count - 1);
            row.Children.Add(b);
        }
        return row;
    }
}
