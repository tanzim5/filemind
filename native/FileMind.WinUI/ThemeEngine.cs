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

    private static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Round(255 * alpha), c.R, c.G, c.B);

    /// <summary>Recolours a glass brush in place. Off (or when the window is inactive) it is a plain solid colour.</summary>
    private static void Glass(string key, Color tint, double tintOpacity, double luminosity, Color solid, bool on, double inactive = 0.55)
    {
        if (!Application.Current.Resources.TryGetValue(key, out var v) || v is not AcrylicBrush a) return;
        a.TintColor = tint; a.TintOpacity = tintOpacity; a.TintLuminosityOpacity = luminosity;
        a.FallbackColor = on ? A(tint, inactive) : solid;   // inactive window: the blur steps aside but the glow still shows through
        a.AlwaysUseFallback = !on;
    }

    private static void Grad(string key, Color top, Color bottom)
    {
        if (Application.Current.Resources.TryGetValue(key, out var v) && v is LinearGradientBrush g && g.GradientStops.Count >= 2)
        { g.GradientStops[0].Color = top; g.GradientStops[1].Color = bottom; }
    }

    private static void Halo(string key, Color c, double peak)
    {
        if (!Application.Current.Resources.TryGetValue(key, out var v) || v is not RadialGradientBrush g || g.GradientStops.Count < 3) return;
        g.GradientStops[0].Color = A(c, peak); g.GradientStops[1].Color = A(c, peak * 0.5); g.GradientStops[2].Color = A(c, 0);
    }

    /// <summary>The colour each kind of thing carries: file types and the sidebar destinations ("accent" follows the chosen accent).</summary>
    public static readonly Dictionary<string, string> Hues = new()
    {
        ["image"] = "#3B82F6", ["video"] = "#A855F7", ["audio"] = "#EC4899", ["doc"] = "#F97316", ["text"] = "#22C55E", ["code"] = "#14B8A6",
        ["library"] = "#0EA5E9", ["discover"] = "#EAB308", ["spaces"] = "#6366F1", ["duplicates"] = "#F43F5E",
    };

    /// <summary>Creates (once) and recolours the brushes of one hue: .Icon (a vivid icon colour), .Fill and .FillStrong (a selected tint),
    /// .Edge, .Text (reads at 4.5:1 or more on the tint) and .Glow (a soft halo).</summary>
    private static void Hue(string name, Color c, Palette p)
    {
        var res = Application.Current.Resources;
        void Solid(string k, Color v) { if (res.TryGetValue(k, out var o) && o is SolidColorBrush b) { if (b.Color != v) b.Color = v; } else res[k] = new SolidColorBrush(v); }
        var fill = Mix(p.Page, c, p.Dark ? 0.30 : 0.18);
        var strong = Mix(p.Page, c, p.Dark ? 0.44 : 0.30);
        Solid($"Hue.{name}.Icon", Readable(c, p.Card, 3.0, p.Dark));
        Solid($"Hue.{name}.Fill", fill); Solid($"Hue.{name}.FillStrong", strong);
        Solid($"Hue.{name}.Edge", Readable(c, fill, 2.6, p.Dark));
        Solid($"Hue.{name}.Text", Readable(c, strong, 4.8, p.Dark));
        if (!(res.TryGetValue($"Hue.{name}.Glow", out var g) && g is RadialGradientBrush))
        {
            var rb = new RadialGradientBrush();
            rb.GradientStops.Add(new GradientStop { Offset = 0 }); rb.GradientStops.Add(new GradientStop { Offset = 0.55 }); rb.GradientStops.Add(new GradientStop { Offset = 1 });
            res[$"Hue.{name}.Glow"] = rb;
        }
        Halo($"Hue.{name}.Glow", c, p.Dark ? 0.45 : 0.40);
    }

    /// <summary>True while soft glows and frosted glass are on.</summary>
    public static bool Glow { get; private set; }

    public static void Apply(AppSettings st, FrameworkElement root)
    {
        var p = Find(st.Theme);
        Current = p;
        var element = p.Dark ? ElementTheme.Dark : ElementTheme.Light;
        if (root.RequestedTheme != element) root.RequestedTheme = element;

        Mica = st.Mica && p.Key != "black" && Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported();
        Glow = st.Glow;
        Set("PageBrush", p.Page);
        // Frosted glass over the glow (sidebar, bars, viewer panels, dialogs); with the glow off the same brushes are plain solid colours
        // (the sidebar stays clear over Mica, as before).
        var white = Colors.White; var black = Colors.Black;
        var railSolid = Mica ? Color.FromArgb(0, p.Rail.R, p.Rail.G, p.Rail.B) : p.Rail;
        if (p.Key == "light") { Glass("RailBrush", white, 0.46, 0.78, railSolid, Glow); Glass("ToolbarGlassBrush", white, 0.52, 0.8, p.Page, Glow); Glass("PopGlassBrush", white, 0.8, 0.9, p.Page, Glow, 0.86); }
        else if (p.Key == "dark") { Glass("RailBrush", p.Rail, 0.5, 0.62, railSolid, Glow); Glass("ToolbarGlassBrush", p.Page, 0.5, 0.62, p.Page, Glow); Glass("PopGlassBrush", p.Card, 0.78, 0.85, p.Page, Glow, 0.86); }
        else { Glass("RailBrush", black, 0.55, 0.6, railSolid, Glow); Glass("ToolbarGlassBrush", black, 0.55, 0.6, p.Page, Glow); Glass("PopGlassBrush", p.Card, 0.8, 0.8, p.Page, Glow, 0.86); }
        Set("CanvasBrush", Glow ? A(p.Page, p.Key == "light" ? 0.42 : p.Key == "dark" ? 0.40 : 0.32) : p.Page);
        Grad("GlassEdgeBrush", p.Key == "light" ? Color.FromArgb(0xF2, 255, 255, 255) : Color.FromArgb(p.Key == "dark" ? (byte)0x5A : (byte)0x48, 255, 255, 255),
                               p.Key == "light" ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x0E, 255, 255, 255));
        // Controls: a key-like fill that differs from the bar behind it, a graded outline, clear hover (lighter) and pressed (darker) steps.
        switch (p.Key)
        {
            case "light":
                Grad("ButtonFillBrush", C("#FCFDFF"), C("#DAE0EE")); Grad("ButtonEdgeBrush", C("#AEB5C8"), C("#7A8198"));
                Set("ButtonHoverOverlayBrush", Color.FromArgb(0xB8, 255, 255, 255)); Set("ButtonPressOverlayBrush", Color.FromArgb(0x24, 0x20, 0x28, 0x50));
                Set("ChipFillBrush", Color.FromArgb(0x99, 255, 255, 255)); break;
            case "dark":
                Grad("ButtonFillBrush", C("#50525E"), C("#383A45")); Grad("ButtonEdgeBrush", C("#8D90A0"), C("#5E6070"));
                Set("ButtonHoverOverlayBrush", Color.FromArgb(0x1F, 255, 255, 255)); Set("ButtonPressOverlayBrush", Color.FromArgb(0x46, 0, 0, 0));
                Set("ChipFillBrush", Color.FromArgb(0x14, 255, 255, 255)); break;
            default:
                Grad("ButtonFillBrush", C("#33343A"), C("#1E1F24")); Grad("ButtonEdgeBrush", C("#7C7E8A"), C("#4C4E58"));
                Set("ButtonHoverOverlayBrush", Color.FromArgb(0x24, 255, 255, 255)); Set("ButtonPressOverlayBrush", Color.FromArgb(0x55, 0, 0, 0));
                Set("ChipFillBrush", Color.FromArgb(0x12, 255, 255, 255)); break;
        }
        Set("SurfaceBrush", p.Card); Set("OverlayBrush", p.Card);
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
        Halo("AccentGlowBrush", ac, p.Dark ? 0.55 : 0.5);
        var ring = Readable(ac, p.Page, 3.0, p.Dark);
        Set("FocusVisualPrimaryBrush", ring); Set("SystemControlFocusVisualPrimaryBrush", ring);
        Set("FocusVisualSecondaryBrush", p.Page); Set("SystemControlFocusVisualSecondaryBrush", p.Page);
        Hue("accent", ac, p);
        Set("ToneFill", Mix(p.Page, ac, p.Dark ? 0.30 : 0.18)); Set("ToneFillStrong", Mix(p.Page, ac, p.Dark ? 0.44 : 0.30));
        Set("ToneEdge", Readable(ac, Mix(p.Page, ac, p.Dark ? 0.30 : 0.18), 2.6, p.Dark)); Set("ToneText", Readable(ac, Mix(p.Page, ac, p.Dark ? 0.44 : 0.30), 4.8, p.Dark));
        foreach (var (k, hex) in Hues) Hue(k, C(hex), p);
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
