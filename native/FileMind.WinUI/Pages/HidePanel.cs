using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FileMind.Pages;

/// <summary>What to keep out of the gallery: the maps of 3D materials, small pictures, whole file types. The same controls sit in the
/// Library's Filters and in Settings. Nothing is deleted, and the Library says how many files are hidden.</summary>
public sealed partial class HidePanel : StackPanel
{
    private static readonly int[] Sizes = [0, 256, 300, 512, 720, 1080];
    private readonly ToggleSwitch _textures = new() { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _textureCount = new() { Style = Ui.Style("SecondaryText"), TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _size = new() { Width = 112, VerticalAlignment = VerticalAlignment.Center }, _side = new() { Width = 142, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _types = new() { Spacing = 6 };
    private bool _filling;

    private static AppSettings St => AppRuntime.Current.Settings;

    public HidePanel()
    {
        Spacing = 12;
        Children.Add(new TextBlock { Text = "Hide from the gallery", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        Children.Add(Row(new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "3D textures" }, _textureCount } }, _textures));

        foreach (var n in Sizes) _size.Items.Add(n == 0 ? "No limit" : $"{n} px");
        _side.Items.Add("Shorter side"); _side.Items.Add("Longer side");
        AutomationProperties.SetName(_textures, "Hide 3D textures");
        AutomationProperties.SetName(_size, "Hide pictures smaller than"); AutomationProperties.SetName(_side, "Which side is measured");
        Children.Add(new TextBlock { Text = "Pictures and clips smaller than" });
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, -4, 0, 0), Children = { _size, _side } });
        Children.Add(new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "File types" }, new TextBlock { Text = "Tap a type to hide it.", Style = Ui.Style("SecondaryText"), Margin = new Thickness(0, -6, 0, 0) }, _types } });

        _textures.Toggled += async (_, _) => { if (!_filling) await SaveAsync(api => api.SetHideRulesAsync(textures: _textures.IsOn)); };
        _size.SelectionChanged += Size_Changed; _side.SelectionChanged += Size_Changed;
        Loaded += async (_, _) => await FillAsync();
    }

    private static Grid Row(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        return g;
    }

    private async Task FillAsync()
    {
        if (AppRuntime.Current.Api is not { } api) return;
        try
        {
            var r = await api.GetHideRulesAsync();
            _filling = true;
            _textures.IsOn = r.Textures;
            _textureCount.Text = r.TextureCount == 0 ? "Colour, normal and roughness maps. None found so far." : $"Colour, normal and roughness maps: {r.TextureCount:N0} found.";
            _size.SelectedIndex = Math.Max(0, Array.IndexOf(Sizes, St.MinSide));
            _side.SelectedIndex = St.MinSideMode == "long" ? 1 : 0;
            _types.Children.Clear();
            // The ones the library holds most of, and whatever is hidden already.
            foreach (var t in r.AllTypes.Take(14).Concat(r.AllTypes.Skip(14).Where(t => r.Types.Contains(t.Type))).Concat(r.Types.Where(x => r.AllTypes.All(t => t.Type != x)).Select(x => new FileTypeCount { Type = x })))
                _types.Children.Add(Chip(t, r.Types.Contains(t.Type)));
        }
        catch (Exception ex) { App.Log("hide-rules", ex, ex.Message); }
        finally { _filling = false; }
    }

    private ToggleButton Chip(FileTypeCount t, bool on)
    {
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = t.Type.ToUpperInvariant(), FontSize = 12 } } };
        if (t.Count > 0) text.Children.Add(new TextBlock { Text = $"{t.Count:N0}", FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
        var chip = new ToggleButton { Style = Ui.Style("GlassChip"), Content = text, IsChecked = on, Tag = t.Type, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6) };
        AutomationProperties.SetName(chip, $"Hide {t.Type.ToUpperInvariant()} files");
        chip.Click += async (_, _) => await SaveAsync(api => api.SetHideRulesAsync(types: _types.Children.OfType<ToggleButton>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag)));
        return chip;
    }

    private async void Size_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _size.SelectedIndex < 0 || _side.SelectedIndex < 0) return;
        St.MinSide = Sizes[_size.SelectedIndex]; St.MinSideMode = _side.SelectedIndex == 1 ? "long" : "short";
        St.Save(AppRuntime.Current.Paths);
        await SaveAsync(api => api.SetMinSideAsync(St.MinSide, St.MinSideMode));
    }

    private static async Task SaveAsync(Func<ApiClient, Task> change)
    {
        if (AppRuntime.Current.Api is not { } api) return;
        try { await change(api); LibraryPage.Current?.RefreshAfterPrefs(); }
        catch (Exception ex) { App.Log("hide-rules", ex, ex.Message); }
    }
}
