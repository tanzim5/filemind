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

    // Three solid looks. Contrast: body text is at least 15:1 on its page, secondary text at least 7:1, quiet text at least 4.5:1;
    // a control's outline is at least 2.5:1 against the page and the hover and pressed fills step visibly from it.
    public static readonly Palette[] All =
    [
        new("light", "Light", false, Page: C("#FFFFFF"), Rail: C("#F3F3F0"), Card: C("#FFFFFF"), Strong: C("#ECECE8"), Line: C("#DADAD5"), LineStrong: C("#9A9A93"),
            Hover: C("#E8E8E4"), Pressed: C("#D8D8D2"), Text: C("#0B0B0A"), Text2: C("#2E2E2A"), Text3: C("#55554F"), Selected: C("#1A1A19"), OnSelected: C("#FFFFFF")),
        new("dark", "Dark", true, Page: C("#1C1C1C"), Rail: C("#161616"), Card: C("#2A2A2A"), Strong: C("#333333"), Line: C("#3C3C3C"), LineStrong: C("#757575"),
            Hover: C("#363636"), Pressed: C("#454545"), Text: C("#FBFBF9"), Text2: C("#E0E0DC"), Text3: C("#B8B8B3"), Selected: C("#F4F4F2"), OnSelected: C("#141414")),
        new("black", "Black", true, Page: C("#000000"), Rail: C("#000000"), Card: C("#141414"), Strong: C("#1F1F1F"), Line: C("#2E2E2E"), LineStrong: C("#6A6A6A"),
            Hover: C("#202020"), Pressed: C("#303030"), Text: C("#FFFFFF"), Text2: C("#E6E6E6"), Text3: C("#B5B5B5"), Selected: C("#FFFFFF"), OnSelected: C("#000000")),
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

    private static double Lum(Color c)
    {
        static double L(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    public static double Contrast(Color a, Color b)
    {
        double x = Lum(a), y = Lum(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>The colour moved toward black (or white) in small steps until it reads at <paramref name="min"/>:1 on the background.</summary>
    private static Color Readable(Color c, Color bg, double min, bool towardWhite)
    {
        var end = towardWhite ? Colors.White : Colors.Black;
        for (var t = 0.0; t <= 1.0; t += 0.04)
        {
            var m = Mix(c, end, t);
            if (Contrast(m, bg) >= min) return m;
        }
        return end;
    }

    /// <summary>True while the window shows Mica: the setting is on, the theme is not Black, and Windows can draw it.</summary>
    public static bool Mica { get; private set; }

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

        Mica = st.Mica && p.Key != "black" && Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported();
        Set("PageBrush", p.Page);
        Set("RailBrush", Mica ? Color.FromArgb(0, p.Rail.R, p.Rail.G, p.Rail.B) : p.Rail);       // over Mica the sidebar is left clear so it shows through
        Set("SurfaceBrush", p.Card); Set("OverlayBrush", p.Card); Set("ToolbarGlassBrush", p.Page);
        Set("GlassFillBrush", p.Card); Set("GlassFillStrongBrush", p.Strong); Set("GlassFillHoverBrush", p.Hover);
        Set("FieldFillBrush", p.Card);
        Set("DividerBrush", p.Line); Set("GlassStrokeBrush", p.Line); Set("FieldBorderBrush", p.LineStrong);
        Set("GlassHoverSoftBrush", p.Hover); Set("GlassHighlightBrush", p.Pressed);
        Set("GlassTextPrimaryBrush", p.Text); Set("GlassTextSecondaryBrush", p.Text2); Set("GlassTextTertiaryBrush", p.Text3);
        Set("ScrimBrush", Color.FromArgb(p.Dark ? (byte)0x99 : (byte)0x4D, 0, 0, 0));

        var ac = AccentColor(st);
        // Stock controls (switches, sliders, focus rings) take their colour from the system accent names; point those at ours too.
        // Controls opened later (a Settings panel, a dialog) pick it up; the shared brushes below recolour everything already on screen.
        void Res(string key, Color c) { try { Application.Current.Resources[key] = c; } catch (Exception) { } }
        Res("SystemAccentColor", ac);
        Res("SystemAccentColorLight1", Mix(ac, Colors.White, 0.15)); Res("SystemAccentColorLight2", Mix(ac, Colors.White, 0.3)); Res("SystemAccentColorLight3", Mix(ac, Colors.White, 0.45));
        Res("SystemAccentColorDark1", Mix(ac, Colors.Black, 0.15)); Res("SystemAccentColorDark2", Mix(ac, Colors.Black, 0.3)); Res("SystemAccentColorDark3", Mix(ac, Colors.Black, 0.45));
        Set("AccentBrush", ac); Set("AccentOnStrokeBrush", ac);
        // A chosen row, tile or segment is a solid tint of the accent with accent-coloured text that reads at 4.5:1 or more on it.
        var tint = Mix(p.Page, ac, p.Dark ? 0.30 : 0.20);
        var accText = Readable(ac, tint, 5.0, p.Dark);
        Set("SelectedFillBrush", tint); Set("SelectedTextBrush", accText);
        Set("AccentTextBrush", accText);
        Set("AccentTintBrush", Mix(p.Page, ac, p.Dark ? 0.24 : 0.14));
        Set("AccentOnFillBrush", Mix(p.Page, ac, p.Dark ? 0.24 : 0.14));
        Set("AccentTintStrongBrush", Mix(p.Page, ac, p.Dark ? 0.40 : 0.28));
        // A primary button is the accent itself; its text is whichever of near-black and white reads better, and the fill is
        // nudged darker or lighter only if neither reaches 4.5:1.
        var dark = Color.FromArgb(255, 0x14, 0x14, 0x13);
        var fill = ac;
        var textOn = Contrast(Colors.White, fill) >= Contrast(dark, fill) ? Colors.White : dark;
        for (var t = 0.0; Contrast(textOn, fill) < 4.5 && t < 1.0; t += 0.04)
        {
            fill = Mix(ac, textOn == Colors.White ? Colors.Black : Colors.White, t);
        }
        Set("AccentFillBrush", fill); Set("AccentFillTextBrush", textOn);
        // Hover and pressed overlays darken a light-text button and lighten a dark-text one.
        Set("AccentHoverBrush", textOn == Colors.White ? Color.FromArgb(0x26, 0, 0, 0) : Color.FromArgb(0x26, 255, 255, 255));
        Set("AccentPressedBrush", textOn == Colors.White ? Color.FromArgb(0x42, 0, 0, 0) : Color.FromArgb(0x42, 255, 255, 255));
    }
}
