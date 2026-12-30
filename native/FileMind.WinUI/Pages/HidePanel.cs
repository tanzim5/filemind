using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FileMind.Pages;

/// <summary>What to keep out of the gallery: the maps of 3D materials, small pictures, whole file types. The Library hosts the type chips separately in its sidebar. Nothing is deleted, and the Library says how many files are hidden.</summary>
public sealed partial class HidePanel : StackPanel
{
    private static readonly int[] Sizes = [0, 256, 300, 512, 720, 1080];
    private readonly ToggleSwitch _textures = new() { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _textureCount = new() { Style = Ui.Style("SecondaryText"), TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _size = new() { Width = 112, VerticalAlignment = VerticalAlignment.Center }, _side = new() { Width = 142, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _types = new() { Spacing = 6 };
    private bool _filling;

    private static AppSettings St => AppRuntime.Current.Settings;

    internal WrapPanel TypeChips => _types;
    internal readonly WrapPanel MoreTypes = new() { Columns = 2, Spacing = 6, Visibility = Visibility.Collapsed };
    internal readonly HyperlinkButton ToggleTypes = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(4, 0, 4, 0), MinHeight = 24, FontSize = 12 };
    private const int CompactCount = 8;
    private int _request;

    internal void ToggleMoreTypes()
    {
        MoreTypes.Visibility = MoreTypes.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateToggle();
    }

    private void UpdateToggle()
    {
        var extra = MoreTypes.Children.Count;
        if (extra == 0) MoreTypes.Visibility = Visibility.Collapsed;
        ToggleTypes.Visibility = extra > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToggleTypes.Content = MoreTypes.Visibility == Visibility.Visible ? "Show less" : $"Show {extra} more";
    }
    private readonly Dictionary<string, ToggleButton> _chips = new();

    public HidePanel() : this(true) { }

    internal HidePanel(bool includeTypes)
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
        if (!includeTypes)
        {
            _types.Columns = 2;
            ToggleTypes.Click += (_, _) => ToggleMoreTypes();
        }
        else Children.Add(new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "File types" }, new TextBlock { Text = "Tap a type to hide it.", Style = Ui.Style("SecondaryText"), Margin = new Thickness(0, -6, 0, 0) }, _types } });

        _textures.Toggled += async (_, _) => { if (!_filling) await SaveAsync(api => api.SetHideRulesAsync(textures: _textures.IsOn)); };
        _size.SelectionChanged += Size_Changed; _side.SelectionChanged += Size_Changed;
    }

    private static Grid Row(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(right, 1);
        g.Children.Add(left); g.Children.Add(right);
        return g;
    }

    internal async Task FillAsync(Action<HideRules>? onLoaded = null)
    {
        if (AppRuntime.Current.Api is not { } api) return;
        try
        {
            var request = ++_request;
            var r = await api.GetHideRulesAsync();
            if (request != _request) return;
            onLoaded?.Invoke(r);
            _filling = true;
            _textures.IsOn = r.Textures;
            _textureCount.Text = r.TextureCount == 0 ? "Colour, normal and roughness maps. None found so far." : $"Colour, normal and roughness maps: {r.TextureCount:N0} found.";
            _size.SelectedIndex = Math.Max(0, Array.IndexOf(Sizes, St.MinSide));
            _side.SelectedIndex = St.MinSideMode == "long" ? 1 : 0;
            // Keep focus and existing controls when counts or hide rules change.
            var hidden = r.Types.ToHashSet();
            var seen = new HashSet<string>();
            var index = 0;
            void Update(string type, int count)
            {
                if (!seen.Add(type)) return;
                if (!_chips.TryGetValue(type, out var chip))
                    _chips[type] = chip = Chip(type);
                chip.IsChecked = hidden.Contains(type);
                var label = (TextBlock)((StackPanel)chip.Content).Children[1];
                label.Text = count > 0 ? $"{count:N0}" : "";
                label.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
                var overflow = _types.Columns > 0 && index >= CompactCount;
                var target = overflow ? MoreTypes : _types;
                var slot = overflow ? index - CompactCount : index;
                if (slot >= target.Children.Count || target.Children[slot] != chip)
                {
                    // A collapsed panel may not yet report Parent. Detach from its actual collection.
                    var other = overflow ? _types : MoreTypes;
                    if (target.Children.Contains(chip)) target.Children.Remove(chip);
                    else if (other.Children.Contains(chip)) other.Children.Remove(chip);
                    if (slot == target.Children.Count) target.Children.Add(chip);
                    else target.Children.Insert(slot, chip);
                }
                index++;
            }
            foreach (var t in r.AllTypes) Update(t.Type, t.Count);
            foreach (var type in r.Types) Update(type, 0);
            foreach (var key in _chips.Keys.Where(k => !seen.Contains(k)).ToArray())
            {
                var obsolete = _chips[key];
                if (obsolete.Parent is Panel parent) parent.Children.Remove(obsolete);
                _chips.Remove(key);
            }
            UpdateToggle();
        }
        catch (Exception ex) { App.Log("hide-rules", ex, ex.Message); }
        finally { _filling = false; }
    }

    private ToggleButton Chip(string type)
    {
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = type.ToUpperInvariant(), FontSize = 12 } } };
        text.Children.Add(new TextBlock { FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
        var chip = new ToggleButton { Style = Ui.Style("GlassChip"), Content = text, Tag = type, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6) };
        if (_types.Columns > 0) chip.HorizontalAlignment = HorizontalAlignment.Stretch;
        chip.UseSystemFocusVisuals = true;
        AutomationProperties.SetName(chip, $"Hide {type.ToUpperInvariant()} files");
        ToolTipService.SetToolTip(chip, $"Toggle hiding {type.ToUpperInvariant()} files");
        chip.Click += async (_, _) =>
        {
            ++_request;
            var hidden = _chips.Values.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
            if (!await SaveAsync(api => api.SetHideRulesAsync(types: hidden))) chip.IsChecked = chip.IsChecked != true;
        };
        return chip;
    }

    private async void Size_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || _size.SelectedIndex < 0 || _side.SelectedIndex < 0) return;
        St.MinSide = Sizes[_size.SelectedIndex]; St.MinSideMode = _side.SelectedIndex == 1 ? "long" : "short";
        St.Save(AppRuntime.Current.Paths);
        await SaveAsync(api => api.SetMinSideAsync(St.MinSide, St.MinSideMode));
    }

    private static async Task<bool> SaveAsync(Func<ApiClient, Task> change)
    {
        if (AppRuntime.Current.Api is not { } api) return false;
        try { await change(api); LibraryPage.Current?.RefreshAfterPrefs(); return true; }
        catch (Exception ex) { App.Log("hide-rules", ex, ex.Message); return false; }
    }
}
