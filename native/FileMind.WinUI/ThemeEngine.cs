using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;
using Windows.UI;

namespace FileMind;

/// <summary>A solid colour theme. Page is where files sit, Rail the sidebar, Card the fill of cards and fields, Line the hairline
/// between areas and LineStrong the outline of every control. Selected is the solid pill of a chosen row or segment.</summary>
public sealed record Palette(string Key, string Name, bool Dark, Color Page, Color Rail, Color Card, Color Strong, Color Line, Color LineStrong,
                             Color Hover, Color Pressed, Color Text, Color Text2, Color Text3, Color Selected, Color OnSelected);

/// <summary>Applies the chosen theme and accent by recolouring the shared brushes in place, so every control follows at once
/// and nothing is rebuilt (rebuilding is what made the window flash).</summary>
public static class ThemeEngine
{
    private static Color C(string hex) => Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));

    // Three solid looks. Contrast: body text is at least 12:1 on its page, quiet text at least 4.5:1.
    public static readonly Palette[] All =
    [
        new("light", "Light", false, Page: C("#FFFFFF"), Rail: C("#F7F7F5"), Card: C("#FFFFFF"), Strong: C("#EFEFEC"), Line: C("#E6E6E3"), LineStrong: C("#CDCDC8"),
            Hover: C("#EDEDEA"), Pressed: C("#E2E2DE"), Text: C("#141413"), Text2: C("#45453F"), Text3: C("#6B6B65"), Selected: C("#1A1A19"), OnSelected: C("#FFFFFF")),
        new("dark", "Dark", true, Page: C("#1F1F1F"), Rail: C("#181818"), Card: C("#262626"), Strong: C("#2E2E2E"), Line: C("#333333"), LineStrong: C("#4A4A4A"),
            Hover: C("#2C2C2C"), Pressed: C("#383838"), Text: C("#F4F4F2"), Text2: C("#CFCFCB"), Text3: C("#A3A39E"), Selected: C("#F4F4F2"), OnSelected: C("#141414")),
        new("black", "Black", true, Page: C("#000000"), Rail: C("#000000"), Card: C("#0F0F0F"), Strong: C("#1A1A1A"), Line: C("#262626"), LineStrong: C("#3D3D3D"),
            Hover: C("#171717"), Pressed: C("#242424"), Text: C("#FFFFFF"), Text2: C("#D0D0D0"), Text3: C("#9E9E9E"), Selected: C("#FFFFFF"), OnSelected: C("#000000")),
    ];

    public static readonly string[] Accents = ["#D97757", "#FF5A1F", "#F43F5E", "#F59E0B", "#22A559", "#3B82F6", "#8B5CF6"];

    public static ElementTheme Element() => Find(AppRuntime.Current.Settings.Theme).Dark ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>"system" follows Windows (Light or Dark). Keys from older versions map onto the new themes.</summary>
    public static Palette Find(string key) => key switch
    {
        "system" => SystemDark() ? All[1] : All[0],
        "paper" => All[0],
        "ink" => All[1],
        "amoled" => All[2],
        _ => All.FirstOrDefault(p => p.Key == key) ?? All[1],
    };

    private static readonly Windows.UI.ViewManagement.UISettings Ui = new();

    private static bool SystemDark()
    {
        try { var bg = Ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background); return bg.R + bg.G + bg.B < 384; }
        catch (Exception) { return true; }
    }

    /// <summary>The accent colour Windows is using (Settings > Personalisation > Colours).</summary>
    public static Color SystemAccent()
    {
        try { var c = Ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent); return Color.FromArgb(255, c.R, c.G, c.B); }
        catch (Exception) { return C("#D97757"); }
    }

    /// <summary>The accent in use: one of ours, or Windows' own when the setting is "system".</summary>
    public static Color AccentColor(AppSettings st) => st.Accent == "system" ? SystemAccent() : C(st.Accent.Length == 7 ? st.Accent : "#D97757");

    /// <summary>The palette applied last (set by <see cref="Apply"/>).</summary>
    public static Palette Current { get; private set; } = All[1];

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb(255, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static void Set(string key, Color c)
    {
        if (Application.Current.Resources.TryGetValue(key, out var v) && v is SolidColorBrush b && b.Color != c) b.Color = c;
    }

    public static void Apply(AppSettings st, FrameworkElement root)
    {
        var p = Find(st.Theme);
        Current = p;
        var element = p.Dark ? ElementTheme.Dark : ElementTheme.Light;
        if (root.RequestedTheme != element) root.RequestedTheme = element;

        Set("PageBrush", p.Page); Set("RailBrush", p.Rail);
        Set("SurfaceBrush", p.Card); Set("OverlayBrush", p.Card); Set("ToolbarGlassBrush", p.Page);
        Set("GlassFillBrush", p.Card); Set("GlassFillStrongBrush", p.Strong); Set("GlassFillHoverBrush", p.Hover);
        Set("FieldFillBrush", p.Card);
        Set("DividerBrush", p.Line); Set("GlassStrokeBrush", p.Line); Set("FieldBorderBrush", p.LineStrong);
        Set("GlassHoverSoftBrush", p.Hover); Set("GlassHighlightBrush", p.Pressed);
        Set("SelectedFillBrush", p.Selected); Set("SelectedTextBrush", p.OnSelected);
        Set("GlassTextPrimaryBrush", p.Text); Set("GlassTextSecondaryBrush", p.Text2); Set("GlassTextTertiaryBrush", p.Text3);
        Set("ScrimBrush", Color.FromArgb(p.Dark ? (byte)0x99 : (byte)0x4D, 0, 0, 0));

        var ac = AccentColor(st);
        // Stock controls (switches, sliders, focus rings) take their colour from the system accent names; point those at ours too.
        // Controls opened later (a Settings panel, a dialog) pick it up; the shared brushes below recolour everything already on screen.
        void Res(string key, Color c) { try { Application.Current.Resources[key] = c; } catch (Exception) { } }
        Res("SystemAccentColor", ac);
        Res("SystemAccentColorLight1", Mix(ac, Colors.White, 0.15)); Res("SystemAccentColorLight2", Mix(ac, Colors.White, 0.3)); Res("SystemAccentColorLight3", Mix(ac, Colors.White, 0.45));
        Res("SystemAccentColorDark1", Mix(ac, Colors.Black, 0.15)); Res("SystemAccentColorDark2", Mix(ac, Colors.Black, 0.3)); Res("SystemAccentColorDark3", Mix(ac, Colors.Black, 0.45));
        Set("AccentBrush", ac); Set("AccentFillBrush", ac); Set("AccentOnStrokeBrush", ac);
        // Tints are solid mixes of the accent into the page, so they read the same on every surface.
        Set("AccentTintBrush", Mix(p.Page, ac, p.Dark ? 0.24 : 0.14));
        Set("AccentOnFillBrush", Mix(p.Page, ac, p.Dark ? 0.24 : 0.14));
        Set("AccentTintStrongBrush", Mix(p.Page, ac, p.Dark ? 0.40 : 0.28));
        Set("AccentHoverBrush", p.Dark ? Color.FromArgb(0x26, 255, 255, 255) : Color.FromArgb(0x1F, 0, 0, 0));
        Set("AccentPressedBrush", p.Dark ? Color.FromArgb(0x40, 255, 255, 255) : Color.FromArgb(0x38, 0, 0, 0));
    }
}
