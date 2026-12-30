using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileMind.Pages;

/// <summary>The chips and swatches of the filter panel. They are made once and stay: a click changes a tick or a number on them.
/// Making them anew for every click meant forty new controls per click, the one under the pointer included.</summary>
public sealed partial class LibraryPage
{
    /// <summary>A chip that should be there now.</summary>
    private sealed record ChipOf(string Key, string Text, bool On, Func<Task> Click, string? Dot = null, int? Count = null, string? Tip = null, bool Compact = false);

    /// <summary>The chip that is there.</summary>
    private sealed class KeptChip
    {
        public required FrameworkElement Element;
        public required ChipOf Now;
    }

    private readonly Dictionary<string, Dictionary<string, KeptChip>> _keptChips = [];

    /// <summary>The chips of one panel, in this order: the ones it already has with their new state, and new ones only for what is new.</summary>
    private List<FrameworkElement> Chips(string panel, IEnumerable<ChipOf> wanted)
    {
        if (!_keptChips.TryGetValue(panel, out var kept)) _keptChips[panel] = kept = [];
        var next = new Dictionary<string, KeptChip>();
        var row = new List<FrameworkElement>();
        foreach (var want in wanted)
        {
            if (!kept.TryGetValue(want.Key, out var chip) || chip.Now.Text != want.Text || chip.Now.Dot != want.Dot || (chip.Now.Count is null) != (want.Count is null))
            {
                var fresh = new KeptChip { Element = null!, Now = want };
                fresh.Element = Chip(want.Text, want.On, () => fresh.Now.Click(), want.Dot, want.Count, want.Tip, want.Compact);
                chip = fresh;
            }
            else
            {
                var b = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)chip.Element;
                if (b.IsChecked != want.On) b.IsChecked = want.On;             // a click ticks it by itself, whatever comes of the click
                if (chip.Now.Count != want.Count && ((Grid)b.Content).Children[^1] is TextBlock number) { number.Text = want.Count!.Value.ToString("N0"); Ui.Name(b); }
                if (chip.Now.Tip != want.Tip) ToolTipService.SetToolTip(b, want.Tip ?? want.Text);
                chip.Now = want;
            }
            next[want.Key] = chip;
            row.Add(chip.Element);
        }
        _keptChips[panel] = next;
        return row;
    }

    // ------------------------------------------------------------------ sources
    private (List<SourceEntry> Sources, string? Selected, int Rows, bool Expanded)? _sourceView;
    private HyperlinkButton? _moreSources, _byName;

    /// <summary>The Sources chips: the sources in view, most files first, six to begin with.</summary>
    private void BuildSourceChips()
    {
        if (_sourceView == (_sources, _q.Source, _sideRows, _expandedSources)) return;
        _sourceView = (_sources, _q.Source, _sideRows, _expandedSources);
        var all = _sources.Where(x => x.Count > 0 || _q.Source == x.Key).OrderByDescending(x => x.Count).ToList();
        // The one in use is always in sight. Where it already is it stays put: a chip that jumps away under the pointer is no fun.
        if (all.FindIndex(x => x.Key == _q.Source) is var used && used >= _sideRows * 2) { var it = all[used]; all.RemoveAt(used); all.Insert(0, it); }
        var shown = all.Take(_sideRows * 2).ToList();
        ChipOf Of(SourceEntry x) => new(x.Key, x.Label, _q.Source == x.Key, () => GoAsync(() =>
        {
            _expandedSources = false;
            _q.Source = _q.Source == x.Key ? null : x.Key; _q.Pattern = null; _title = "";
        }), x.Color, x.Count, x.Label, true);
        var chips = Chips("sources", (_expandedSources ? all : shown).Select(Of));
        if (all.Count > shown.Count)
        {
            if (_moreSources is null)
            {
                _moreSources = new HyperlinkButton { FontSize = 12, Padding = new Thickness(4) };
                _moreSources.Click += (_, _) =>
                {
                    _expandedSources = !_expandedSources;
                    NameRows.Visibility = Visibility.Collapsed;
                    BuildSourceChips();
                };
            }
            _moreSources.Content = !_expandedSources ? $"Show {all.Count - shown.Count} more" : "Show less";
        }
        if (_byName is null)
        {
            _byName = new HyperlinkButton { FontSize = 12, Padding = new Thickness(6, 4, 6, 4), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new LineIcon { Kind = "text", Size = 12 }, new TextBlock { Text = "By file name" } } } };
            Ui.Name(_byName);
            _byName.Click += NameGroups_Click;
        }
        var extra = chips.Skip(shown.Count).ToList();
        if (extra.Count > 0)
        {
            var panel = SourceExtra.Children.OfType<WrapPanel>().FirstOrDefault();
            if (panel is null) SourceExtra.Children.Add(panel = new WrapPanel { Columns = 2, Spacing = 6 });
            var first = chips.Take(shown.Count).ToList();
            SourceChips.ItemsSource = Ends(first);                       // a chip can only sit in one panel: out of the first one before it goes into the other
            panel.ItemsSource = extra;
        }
        else
        {
            foreach (var panel in SourceExtra.Children.OfType<WrapPanel>()) panel.ItemsSource = null;
            SourceChips.ItemsSource = Ends(chips);
        }
        SourceExtra.Visibility = extra.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        List<FrameworkElement> Ends(List<FrameworkElement> row) => all.Count > shown.Count ? [.. row, _moreSources!, _byName] : [.. row, _byName];
    }

    // ------------------------------------------------------------------ colours
    private static readonly (string Key, string Hex)[] QuickHues =
    [
        ("red", "#E34D54"), ("orange", "#F48B41"), ("yellow", "#EBC342"),
        ("green", "#43AF79"), ("teal", "#1B9F97"), ("cyan", "#40C3E0"), ("blue", "#418AEA"), ("navy", "#243665"),
        ("purple", "#9165DB"), ("magenta", "#CF3AAE"), ("pink", "#EF85AD"), ("brown", "#925939"),
        ("white", "#F7F7F4"), ("grey", "#9A9FA9"), ("black", "#161719")
    ];
    private readonly Dictionary<string, Button> _quickSwatches = [], _swatches = [];
    private Button? _quickAny, _any;

    private void BuildQuickColours()
    {
        if (_quickAny is null)
        {
            foreach (var (key, hex) in QuickHues) _quickSwatches[key] = Swatch(key, key, Brush(hex));
            QuickDots.ItemsSource = _quickSwatches.Values.Append(_quickAny = CustomColourSwatch()).ToList();
        }
        foreach (var (key, button) in _quickSwatches)
            Mark(button, key, _q.Color == key, () => new FontIcon { Glyph = "\uE73E", FontSize = 13, Foreground = Brush(key is "white" or "yellow" or "orange" ? "#151515" : "#FFFFFF") });
        Mark(_quickAny, "Pick any colour", _q.Near is not null, null);
    }

    /// <summary>The full palette in Filters: only the colours that some picture has.</summary>
    private void BuildPalette()
    {
        var row = new List<Button>();
        foreach (var colour in _colors.Where(c => c.Count > 0 || _q.Color == c.Key))
        {
            if (!_swatches.TryGetValue(colour.Key, out var button)) _swatches[colour.Key] = button = Swatch(colour.Key, "", Brush(colour.Swatch));
            Mark(button, $"{colour.Label} · {colour.Count:N0}", _q.Color == colour.Key, () => new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Microsoft.UI.Colors.White), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Black), BorderThickness = new Thickness(1),
            });
            row.Add(button);
        }
        Mark(_any ??= CustomColourSwatch(), "Pick any colour", _q.Near is not null, null);
        row.Add(_any);
        ColorDots.ItemsSource = row;
    }

    private Button Swatch(string key, string name, Brush fill)
    {
        var button = SwatchButton(name, fill);
        button.Click += async (_, _) => await GoAsync(() => { _q.Color = _q.Color == key ? null : key; _q.Near = null; });
        return button;
    }

    private static Button SwatchButton(string name, Brush fill)
    {
        ClickBench.Chips++;
        return new Button
        {
            Width = 22, Height = 22, MinWidth = 0, MinHeight = 0, Style = Ui.Style("GlassButton"), Padding = new Thickness(0), CornerRadius = new CornerRadius(11),
            Background = fill, HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(1), BorderBrush = Ui.Brush("GlassStrokeBrush"), Tag = (name, false),
        };
    }

    /// <summary>Shows on a swatch whether it is the one in use. tick: what is drawn in it then.</summary>
    private static void Mark(Button button, string name, bool selected, Func<object>? tick)
    {
        if (button.Tag is (string shown, bool was) && shown == name && was == selected && AutomationProperties.GetName(button).Length > 0) return;
        button.Tag = (name, selected);
        button.BorderThickness = new Thickness(selected ? 2 : 1);
        button.BorderBrush = Ui.Brush(selected ? "AccentBrush" : "GlassStrokeBrush");
        if (tick is not null) button.Content = selected ? tick() : null;
        AutomationProperties.SetName(button, selected ? $"{name}, selected" : name);
        ToolTipService.SetToolTip(button, name);
    }

    // ------------------------------------------------------------------ labels
    private void BuildLabelChips()
    {
        if (!FiltersNeeded) return;                                      // they are made when the panel opens
        var active = ActiveLabels();
        var favourite = new ChipOf("favourite", "\u2605  Favourites", string.Equals(_q.Tag, TagInfo.Favourite, StringComparison.OrdinalIgnoreCase),
            () => GoAsync(() => { _q.Tag = string.Equals(_q.Tag, TagInfo.Favourite, StringComparison.OrdinalIgnoreCase) ? null : TagInfo.Favourite; _title = ""; }),
            null, _tagList.FirstOrDefault(t => t.Name == TagInfo.Favourite)?.Count ?? 0);
        var labels = LabelInfo.All.Select(l => (l.Name, l.Title, l.Hex, Count: _labelList.FirstOrDefault(x => x.Name == l.Name)?.Count ?? 0))
            .Where(l => l.Count > 0 || active.Contains(l.Name))
            .Select(l => new ChipOf(l.Name, l.Title, active.Contains(l.Name), () => GoAsync(() =>
            {
                var set = ActiveLabels(); if (!set.Remove(l.Name)) set.Add(l.Name);
                _q.Label = set.Count == 0 ? null : string.Join(',', set); _title = "";
            }), l.Hex, l.Count));
        LabelChips.ItemsSource = Chips("labels", labels.Prepend(favourite));
    }

    // ------------------------------------------------------------------ the Filters panel
    private bool _filtersOpen;

    /// <summary>What is behind the Filters button is brought up to date when it opens, and on every click while it is open. Until then nobody sees it.</summary>
    private void Filters_Opening()
    {
        _filtersOpen = true;
        _ = FillRefineAsync();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_filtersOpen) RebuildPanels();
        });
    }

    private string _refineSig = "", _sourceSig = "";

    private Dictionary<string, object?> ViewScope() => new()
    {
        ["kind"] = _q.Kind == "all" ? null : _q.Kind, ["root"] = _q.Root, ["directory"] = _q.DirectoryPath, ["project"] = _q.Project,
        ["unassigned"] = _q.Unassigned ? true : null, ["color"] = _q.Color, ["near"] = _q.Near,
        ["extension"] = _q.Extension, ["source"] = _q.Source, ["pattern"] = _q.Pattern, ["discover"] = _q.Discover, ["tag"] = _q.Tag, ["label"] = _q.Label,
        ["media"] = _q.MediaOnlyActive ? true : null,
    };

    /// <summary>The numbers on the Sources chips, and the Refine choices when Filters is open. The same view again (a re-sort, a selection,
    /// a label on one file) needs no new ones.</summary>
    private async Task FillRefineAsync()
    {
        var scope = ViewScope();
        var where = string.Join("|", scope.Where(kv => kv.Value is not null && kv.Key != "source").Select(kv => kv.Key + "=" + kv.Value)) + "#" + _stats.Total;
        if (where != _sourceSig || SourceChips.Children.Count == 0) { _sourceSig = where; _ = RefreshSourcesAsync(scope, ++_sourceGen); }
        if (!FiltersNeeded) return;

        IEnumerable<int>? ids = IsPlainBrowse ? null : _tiles.Select(t => t.Item.Id).ToList();
        var sig = where + "|" + _q.Source + (ids is null ? "" : "#" + _tiles.Count + ":" + (_tiles.Count > 0 ? _tiles[0].Item.Id + "," + _tiles[^1].Item.Id : ""));
        if (sig != _refineSig)
        {
            var gen = ++_refineGen;
            FacetResult found;
            try { found = await Api.GetFacetsAsync(scope.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value), ids); }
            catch (Exception ex) { App.Log("facets", ex, null); return; }
            if (gen != _refineGen) return;
            (_refineSig, _facets) = (sig, found);
        }
        ShowRefine();
    }

    private int _sourceGen;
    private FacetResult? _facets;
    private readonly Dictionary<string, (StackPanel Block, WrapPanel Chips)> _refineBlocks = [];

    private void ShowRefine()
    {
        if (_facets is not { } r) return;
        var blocks = new List<UIElement>();
        var side = new List<UIElement>();
        foreach (var group in r.Facets.GroupBy(f => f.Group).OrderBy(g => g.Key == "Date" ? 0 : 1))
        {
            var shown = group.Where(f => FacetOn(f.Key) || (f.Count > 0 && f.Count < r.Total)).ToList();
            if (shown.Count == 0) continue;
            // Each group: a label line (coloured dot and name) above its chips in two equal columns.
            var hint = group.Key switch { "Quality" => "#3B82F6", "Shape" => "#8B5CF6", "Length" => "#22A559", "Motion" => "#EC4899", "File size" => "#F59E0B", _ => "#14B8A6" };
            if (!_refineBlocks.TryGetValue(group.Key, out var made))
            {
                var wrap = new WrapPanel { Spacing = 6, Columns = 2 };
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(2, 0, 0, 0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                head.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Brush(hint), VerticalAlignment = VerticalAlignment.Center });
                head.Children.Add(new TextBlock { Text = group.Key, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Ui.Brush("GlassTextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center });
                Foldable(head, "refine:" + group.Key, folded => wrap.Visibility = folded ? Visibility.Collapsed : Visibility.Visible);
                _refineBlocks[group.Key] = made = (new StackPanel { Spacing = 8, Children = { head, wrap } }, wrap);
            }
            made.Chips.ItemsSource = Chips("refine:" + group.Key, shown.Select(f => new ChipOf(f.Key, f.Label, FacetOn(f.Key),
                () => GoAsync(() => { ToggleFacet(f.Key); _title = ""; SyncDetailFields(); }), hint, f.Count, $"{f.Hint} · {f.Count:N0} of {r.Total:N0}")));
            (Settings.SidebarFilters.Contains(group.Key) ? side : blocks).Add(made.Block);
        }
        foreach (var block in side) if (RefineGroups.Children.Contains(block)) RefineGroups.Children.Remove(block);
        foreach (var block in blocks) if (_sideFacets.Children.Contains(block)) _sideFacets.Children.Remove(block);
        WrapPanel.Sync(RefineGroups.Children, blocks);
        WrapPanel.Sync(_sideFacets.Children, side);
        RefineEmpty.Visibility = blocks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ what is on now, above the tiles
    private string _activeSig = "-";

    private void RebuildActiveChips()
    {
        var wanted = new List<(string Text, Action Remove, UnderstoodChip? Clue)>();
        void Active(string text, Action remove) => wanted.Add((text, remove, null));
        if (_q.Kind != "all") Active(_q.Kind switch { "image" => "Photos", "video" => "Videos", "audio" => "Sounds", "doc" => "Docs", "text" => "Text", _ => _q.Kind }, () => _q.Kind = "all");
        if (_q.Color is { } c) Active("Colour: " + (_colors.FirstOrDefault(x => x.Key == c)?.Label ?? c), () => _q.Color = null);
        if (_q.Near is { } n) Active("Near " + n, () => _q.Near = null);
        if (_q.Source is { } s) Active(_sources.FirstOrDefault(x => x.Key == s)?.Label ?? (s == "non_generated" ? "Exclude known generators" : s), () => _q.Source = null);
        if (_q.DirectoryPath is { } dir) Active("Folder: " + (Path.GetFileName(dir) is { Length: > 0 } folderName ? folderName : dir), () => { _q.DirectoryPath = null; _title = ""; });
        if (_q.Root is { } r) Active("Folder: " + (Path.GetFileName(_roots.FirstOrDefault(x => x.Id == r)?.Path.TrimEnd('\\', '/') ?? "") is { Length: > 0 } nm ? nm : "folder"), () => _q.Root = null);
        if (_q.Project is { } p) Active("Space: " + (_projects.FirstOrDefault(x => x.Id == p)?.Name ?? "space"), () => _q.Project = null);
        if (_q.Unassigned) Active("Unsorted", () => _q.Unassigned = false);
        if (_q.Extension is { } ext) Active(ext.TrimStart('.').ToUpperInvariant(), () => _q.Extension = null);
        if (_q.Pattern is { } pat) Active("Names like “" + pat + "”", () => _q.Pattern = null);
        if (_q.Discover is not null) Active(_title.Length > 0 ? _title : "Discover group", () => { _q.Discover = null; _title = ""; });
        foreach (var (k, v) in _q.DetailFilters()) Active(DetailLabel(k, v), () => ClearDetail(k));
        if (_tags.Count == 0) _understood = [];
        foreach (var clue in _understood)
        {
            var question = _understoodIn[clue.Question];
            if (_tags.Any(t => t.Query == question)) wanted.Add((ClueText(clue), () => _q.TakeBack(clue, question), clue));
        }
        if (string.Equals(_q.Tag, TagInfo.Favourite, StringComparison.OrdinalIgnoreCase)) Active("\u2605 Favourites", () => _q.Tag = null);
        foreach (var l in ActiveLabels())
            Active("Label: " + (LabelInfo.All.FirstOrDefault(x => x.Name == l).Title ?? l), () => { var set = ActiveLabels(); set.Remove(l); _q.Label = set.Count == 0 ? null : string.Join(',', set); });

        // The same ones as before stay as they are.
        var sig = string.Join('\n', wanted.Select(w => $"{w.Text}|{w.Clue?.Key}|{w.Clue?.Soft}|{w.Clue?.Question}|{(w.Clue is { } about ? _understoodIn[about.Question] : "")}"));
        if (sig != _activeSig)
        {
            _activeSig = sig;
            var chips = new List<FrameworkElement>();
            foreach (var (text, remove, clue) in wanted)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                row.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new LineIcon { Kind = "close", Size = 9, VerticalAlignment = VerticalAlignment.Center });
                var chip = new Button { Content = row, Style = Ui.Style("GlassButton"), Padding = new Thickness(8, 0, 8, 0), Height = 22, CornerRadius = new CornerRadius(5), Background = Ui.Brush("AccentTintBrush") };
                Ui.Name(chip, "Remove ");
                chip.Click += async (_, _) => await GoAsync(remove);
                if (clue is not null)
                {
                    // An outline: it only moves the files that fit to the front. A filled one leaves out everything else.
                    if (clue.Soft || clue.Key is "date" or "color" or "mood" or "place") { chip.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); ToolTipService.SetToolTip(chip, "Files that fit this come first. Click to leave it out."); }
                    else ToolTipService.SetToolTip(chip, "Only files that fit this. Click to leave it out.");
                    AutomationProperties.SetName(chip, text + ". Leave this out");
                }
                chips.Add(chip);
            }
            if (chips.Count >= 2)
            {
                var clear = new HyperlinkButton { Content = "Clear all", FontSize = 12, Padding = new Thickness(6, 0, 6, 0), Height = 22 };
                clear.Click += async (_, _) => await ClearAllAsync();
                chips.Add(clear);
            }
            ActiveChips.ItemsSource = chips;
        }
        ClearFiltersBtn.Visibility = _q.IsNarrowed ? Visibility.Visible : Visibility.Collapsed;
        var count = FilterCount();
        FilterBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterBadgeText.Text = count.ToString();
    }
}
