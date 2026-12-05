using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FileMind;

/// <summary>A colour theme: the dark or light base and the tint of the rail and page glass.</summary>
public sealed record Palette(string Key, string Name, bool Dark, Color Rail, Color Panel);

/// <summary>Applies the chosen theme and accent by changing the shared brushes in place, so every control follows at once.</summary>
public static class ThemeEngine
{
    private static Color C(string hex) => Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));

    // Warm dark and light looks in the spirit of Claude, and pure black for OLED screens (always solid, never glass). Older theme keys fall back to dark.
    public static readonly Palette[] All =
    [
        new("ink", "Dark", true, C("#1F1E1D"), C("#262624")),
        new("paper", "Light", false, C("#F5F4EE"), C("#FAF9F5")),
        new("black", "Black", true, C("#000000"), C("#000000")),
    ];

    public static readonly string[] Accents = ["#D97757", "#FF5A1F", "#F43F5E", "#F59E0B", "#22A559", "#3B82F6", "#8B5CF6"];

    public static ElementTheme Element() => Find(AppRuntime.Current.Settings.Theme).Dark ? ElementTheme.Dark : ElementTheme.Light;

    // "system" follows Windows: Midnight when apps are set to dark, Light when they are set to light.
    public static Palette Find(string key) => key == "system" ? (SystemDark() ? All[0] : All[1]) : key == "amoled" ? All[2] : All.FirstOrDefault(p => p.Key == key) ?? All[0];

    /// <summary>True for the pure-black theme: solid, whatever the glass setting says.</summary>
    public static bool IsBlack(AppSettings st) => Find(st.Theme).Key == "black";

    private static readonly Windows.UI.ViewManagement.UISettings Ui = new();

    private static bool SystemDark()
    {
        try { var bg = Ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background); return bg.R + bg.G + bg.B < 384; }
        catch (Exception) { return true; }
    }

    /// <summary>The accent colour Windows is using (Settings > Personalisation > Colours).</summary>
    public static Color SystemAccent()
    {
        try { var c = Ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent); return Windows.UI.Color.FromArgb(255, c.R, c.G, c.B); }
        catch (Exception) { return C("#D97757"); }
    }

    /// <summary>The accent in use: one of the six, or Windows' own when the setting is "system".</summary>
    public static Color AccentColor(AppSettings st) => st.Accent == "system" ? SystemAccent() : C(st.Accent.Length == 7 ? st.Accent : "#D97757");

    private static void Set(string key, Color c)
    {
        if (Application.Current.Resources.TryGetValue(key, out var v) && v is SolidColorBrush b) b.Color = c;
    }

    private static Color Lift(Color c, int d) => Windows.UI.Color.FromArgb(255, (byte)Math.Clamp(c.R + d, 0, 255), (byte)Math.Clamp(c.G + d, 0, 255), (byte)Math.Clamp(c.B + d, 0, 255));

    // One transparency setting (0 = solid, 1 = most glass). The floors keep text readable over any wallpaper:
    // the page never drops below ~30 % opacity, the sidebar below ~16 % (the blurred acrylic behind keeps text legible).
    // Glass is for the control layer: the sidebar lets the wallpaper through, while the page the files sit on stays nearly solid so
    // pictures keep their colour (stacked see-through layers are what made it look muddy).
    public static double RailOpacity(AppSettings st) => !st.Glass ? 1 : 1 - 0.85 * Math.Clamp(st.Transparency, 0, 1);
    public static double PanelOpacity(AppSettings st) => !st.Glass ? 1 : 1 - 0.20 * Math.Clamp(st.Transparency, 0, 1);

    /// <summary>One look now: clear glass with a bright top edge. (The older frosted style is gone.)</summary>
    public static bool IsLiquid(AppSettings st) => st.Glass && !IsBlack(st);
    /// <summary>True while the liquid-glass surface style is applied (set by <see cref="Apply"/>).</summary>
    public static bool Liquid { get; private set; }

    public static void Apply(AppSettings st, FrameworkElement root)
    {
        var p = Find(st.Theme);
        Liquid = IsLiquid(st);
        root.RequestedTheme = p.Dark ? ElementTheme.Dark : ElementTheme.Light;
        byte W = p.Dark ? (byte)255 : (byte)0;           // glass veils are white on dark, black on light
        Color A(byte a) => Windows.UI.Color.FromArgb(a, W, W, W);
        if (p.Dark)
        {
            Set("GlassFillBrush", C("#30302E")); Set("GlassFillStrongBrush", C("#44433F")); Set("GlassFillHoverBrush", C("#3A3936"));
            Set("GlassHighlightBrush", C("#4A4945")); Set("GlassHoverSoftBrush", C("#3A3936"));
            Set("GlassTextSecondaryBrush", C("#C2C0B6"));
            Set("GlassTextTertiaryBrush", C("#9C9A92"));
            Set("GlassTextPrimaryBrush", C("#FAF9F5"));
            Set("FieldFillBrush", C("#30302E")); Set("FieldBorderBrush", C("#4A4945"));
        }
        else
        {
            // Light: white cards on a very light grey page, solid greys for text (never faded below 0.6), hairline borders.
            Set("GlassFillBrush", C("#FFFFFF")); Set("GlassFillStrongBrush", C("#E8E6DC")); Set("GlassFillHoverBrush", C("#EFEDE5"));
            Set("GlassHighlightBrush", C("#D9D6CC")); Set("GlassHoverSoftBrush", C("#EFEDE5"));
            Set("GlassTextSecondaryBrush", C("#3D3D3A"));
            Set("GlassTextTertiaryBrush", C("#73726C"));
            Set("GlassTextPrimaryBrush", C("#141413"));
            Set("FieldFillBrush", C("#FFFFFF")); Set("FieldBorderBrush", C("#D9D6CC"));
        }

        if (p.Key == "black")
        {
            Set("GlassFillBrush", C("#101010")); Set("GlassFillStrongBrush", C("#222222")); Set("GlassFillHoverBrush", C("#1A1A1A"));
            Set("GlassHighlightBrush", C("#2C2C2C")); Set("GlassHoverSoftBrush", C("#1A1A1A"));
            Set("GlassTextSecondaryBrush", C("#D0D0D0")); Set("GlassTextTertiaryBrush", C("#A0A0A0")); Set("GlassTextPrimaryBrush", C("#FFFFFF"));
            Set("FieldFillBrush", C("#101010")); Set("FieldBorderBrush", C("#4A4A4A"));
        }

        if (Liquid)
        {
            // Clearer glass: the fills let more through, and the fields get a brighter, lighter body.
            if (p.Dark)
            {
                Set("GlassFillBrush", A(0x14)); Set("GlassFillStrongBrush", A(0x2A)); Set("GlassFillHoverBrush", A(0x22));
                Set("FieldFillBrush", A(0x1E)); Set("FieldBorderBrush", A(0x4A));
            }
            else
            {
                Set("GlassFillBrush", Windows.UI.Color.FromArgb(0xCC, 255, 255, 255)); Set("GlassFillStrongBrush", Windows.UI.Color.FromArgb(0xE0, 0xE9, 0xE7, 0xE3));
                Set("GlassFillHoverBrush", Windows.UI.Color.FromArgb(0xE6, 255, 255, 255));
                Set("FieldFillBrush", Windows.UI.Color.FromArgb(0xD8, 255, 255, 255)); Set("FieldBorderBrush", Windows.UI.Color.FromArgb(0x50, 0, 0, 0));
            }
        }
        if (Application.Current.Resources.TryGetValue("GlassStrokeBrush", out var sv) && sv is LinearGradientBrush sg && sg.GradientStops.Count == 3)
        {
            if (Liquid)
            {
                // A vertical edge: bright where light would catch the top, fading to a faint line at the bottom.
                sg.StartPoint = new Windows.Foundation.Point(0, 0); sg.EndPoint = new Windows.Foundation.Point(0, 1);
                if (p.Dark)
                {
                    sg.GradientStops[0].Color = Windows.UI.Color.FromArgb(0xB4, 255, 255, 255);
                    sg.GradientStops[1].Color = Windows.UI.Color.FromArgb(0x30, 255, 255, 255);
                    sg.GradientStops[2].Color = Windows.UI.Color.FromArgb(0x16, 255, 255, 255);
                }
                else
                {
                    sg.GradientStops[0].Color = Windows.UI.Color.FromArgb(0xFF, 255, 255, 255);
                    sg.GradientStops[1].Color = Windows.UI.Color.FromArgb(0x1C, 0, 0, 0);
                    sg.GradientStops[2].Color = Windows.UI.Color.FromArgb(0x2C, 0, 0, 0);
                }
            }
            else
            {
                var line = p.Key == "black" ? C("#2E2E2E") : p.Dark ? C("#3A3936") : C("#E8E6DC");
                foreach (var gs in sg.GradientStops) gs.Color = line;
            }
        }
        if (Application.Current.Resources.TryGetValue("LiquidEdgeBrush", out var ev) && ev is LinearGradientBrush eg && eg.GradientStops.Count == 3)
        {
            if (!Liquid) foreach (var gs in eg.GradientStops) gs.Color = Windows.UI.Color.FromArgb(0, 255, 255, 255);
            else if (p.Dark)
            {
                eg.GradientStops[0].Color = Windows.UI.Color.FromArgb(0x47, 255, 255, 255);   // 28 % white where light catches the top
                eg.GradientStops[1].Color = Windows.UI.Color.FromArgb(0x0F, 255, 255, 255);
                eg.GradientStops[2].Color = Windows.UI.Color.FromArgb(0x1A, 255, 255, 255);
            }
            else
            {
                eg.GradientStops[0].Color = Windows.UI.Color.FromArgb(0xB3, 255, 255, 255);
                eg.GradientStops[1].Color = Windows.UI.Color.FromArgb(0x0F, 0, 0, 0);
                eg.GradientStops[2].Color = Windows.UI.Color.FromArgb(0x1A, 0, 0, 0);
            }
        }
        // The faint inner highlight along the top of floating pills (liquid only; transparent otherwise).
        if (Application.Current.Resources.TryGetValue("LiquidSheenBrush", out var shv) && shv is LinearGradientBrush sh && sh.GradientStops.Count == 2)
        {
            sh.GradientStops[0].Color = Windows.UI.Color.FromArgb(Liquid ? (p.Dark ? (byte)0x1A : (byte)0x59) : (byte)0, 255, 255, 255);
            sh.GradientStops[1].Color = Windows.UI.Color.FromArgb(0, 255, 255, 255);
        }
        Set("DividerBrush", p.Key == "black" ? C("#2E2E2E") : p.Dark ? C("#3A3936") : C("#E8E6DC"));
        Set("ScrimBrush", Windows.UI.Color.FromArgb(p.Dark ? (byte)0x8C : (byte)0x4D, 0, 0, 0));
        var surf = Windows.UI.Color.FromArgb(255, p.Panel.R, p.Panel.G, p.Panel.B);
        Set("SurfaceBrush", p.Key == "black" ? C("#101010") : p.Dark ? C("#30302E") : C("#FFFFFF"));
        Set("OverlayBrush", p.Key == "black" ? C("#101010") : p.Dark ? C("#30302E") : C("#FFFFFF"));

        if (Liquid)
        {
            // Floating panels (viewer details, settings, toasts) stay readable but let the backdrop glow through a little.
            Set("SurfaceBrush", p.Dark ? Windows.UI.Color.FromArgb(0xB8, Lift(surf, 14).R, Lift(surf, 14).G, Lift(surf, 14).B) : Windows.UI.Color.FromArgb(0xD8, 255, 255, 255));
            Set("OverlayBrush", p.Dark ? Windows.UI.Color.FromArgb(0xD8, Lift(surf, 8).R, Lift(surf, 8).G, Lift(surf, 8).B) : Windows.UI.Color.FromArgb(0xE6, 255, 255, 255));
        }

        var ac = AccentColor(st);
        Set("AccentFillBrush", Windows.UI.Color.FromArgb(Liquid ? (byte)0xCC : (byte)0xFF, ac.R, ac.G, ac.B));
        Set("AccentTintBrush", Windows.UI.Color.FromArgb(Liquid ? (byte)0x4D : (byte)0x33, ac.R, ac.G, ac.B));
        Set("AccentOnFillBrush", Windows.UI.Color.FromArgb(Liquid ? (byte)0x66 : (byte)0x3D, ac.R, ac.G, ac.B));
        Set("AccentOnStrokeBrush", Windows.UI.Color.FromArgb(Liquid ? (byte)0x99 : (byte)0xCC, ac.R, ac.G, ac.B));
        Set("AccentBrush", ac);
        if (Application.Current.Resources.TryGetValue("AuraBrush", out var av) && av is RadialGradientBrush aura && aura.GradientStops.Count == 2)
        {
            aura.GradientStops[0].Color = Windows.UI.Color.FromArgb(Liquid ? (p.Dark ? (byte)0x14 : (byte)0x08) : (byte)0, ac.R, ac.G, ac.B);
            aura.GradientStops[1].Color = Windows.UI.Color.FromArgb(0, ac.R, ac.G, ac.B);
        }

        // Toolbars are frosted: whatever scrolls beneath them shows through blurred, tinted with the page colour.
        // True black stays solid, since blur over black only adds grey.
        if (Application.Current.Resources.TryGetValue("ToolbarGlassBrush", out var tv) && tv is AcrylicBrush glass)
        {
            glass.TintColor = p.Panel; glass.FallbackColor = Windows.UI.Color.FromArgb(0xF8, p.Panel.R, p.Panel.G, p.Panel.B);
            glass.TintOpacity = p.Dark ? 0.90 : 0.92;
            glass.TintLuminosityOpacity = p.Dark ? 0.9 : 0.95;
            if (p.Key == "black") { glass.TintColor = C("#000000"); glass.TintOpacity = 1; glass.TintLuminosityOpacity = 1; glass.FallbackColor = C("#000000"); }
            if (Liquid)
            {
                // Much more of the blurred scene shows through (low tint) while the luminosity layer keeps text legible.
                glass.TintColor = p.Dark ? C("#262624") : C("#FAF9F5");
                glass.TintOpacity = p.Dark ? 0.55 : 0.60;
                glass.TintLuminosityOpacity = p.Dark ? 0.85 : 0.90;
            }
        }
    }
}
