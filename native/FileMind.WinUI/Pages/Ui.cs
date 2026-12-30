using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileMind.Pages;

/// <summary>Resource lookups that cannot throw. A missing key gives null (and a log line) instead of a crash.</summary>
internal static class Ui
{
    /// <summary>Lets what was just drawn reach the screen before the next part is built, so opening a page never holds a frame up.</summary>
    public static Task Breath(DependencyObject on)
    {
        var done = new TaskCompletionSource();
        if (!on.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, done.SetResult)) done.SetResult();
        return done.Task;
    }

    /// <summary>Puts these in a panel, from the top down and a few at a time. Pieces that are there already stay the same objects.
    /// Returns false when a newer call for the same panel took over.</summary>
    public static async Task<bool> FillAsync<T>(Panel panel, IReadOnlyList<T> items, Func<T, (UIElement Piece, bool New)> piece, int atOnce = 2)
    {
        var turn = new object();
        Turns.AddOrUpdate(panel, turn);
        var made = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var (e, isNew) = piece(items[i]);
            if (i >= panel.Children.Count || !ReferenceEquals(panel.Children[i], e))
            {
                if (panel.Children.IndexOf(e) is >= 0 and var was) panel.Children.RemoveAt(was);
                else if (VisualTreeHelper.GetParent(e) is Panel other) other.Children.Remove(e);
                panel.Children.Insert(Math.Min(i, panel.Children.Count), e);
            }
            if (!isNew || ++made % atOnce != 0) continue;
            await Breath(panel);
            if (!Turns.TryGetValue(panel, out var latest) || !ReferenceEquals(latest, turn)) return false;
        }
        while (panel.Children.Count > items.Count) panel.Children.RemoveAt(panel.Children.Count - 1);
        return true;
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Panel, object> Turns = [];

    public static T? Get<T>(string key) where T : class
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var v) && v is T t) return t;
        }
        catch (Exception ex) { App.Log("resource", ex, key); }
        App.Log("resource", null, $"missing {typeof(T).Name} '{key}'");
        return null;
    }

    /// <summary>For a button that is only an icon: the words shown on hover are also what a screen reader says.</summary>
    public static void Tip(FrameworkElement element, string words)
    {
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(element, words);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, words);
    }

    public static Style? Style(string key) => Get<Style>(key);
    public static Brush? Brush(string key) => Get<Brush>(key);

    public static SolidColorBrush Hex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        if (hex.Length != 8 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out _))
            return new SolidColorBrush(Microsoft.UI.Colors.Gray);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16), Convert.ToByte(hex[6..8], 16)));
    }

    /// <summary>A menu or panel that stays inside the window. Windows otherwise lets it open past the edge, over the desktop.</summary>
    public static T Inside<T>(this T flyout) where T : Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase
    {
        flyout.ShouldConstrainToRootBounds = true;
        if (flyout is Microsoft.UI.Xaml.Controls.MenuFlyout menu)
        {
            menu.MenuFlyoutPresenterStyle = Solid(typeof(Microsoft.UI.Xaml.Controls.MenuFlyoutPresenter), 0);
            // Submenus take their looks from the application, not from the menu they belong to.
            menu.Opening += (_, _) => Application.Current.Resources["MenuFlyoutPresenterBackground"] = Brush("MenuBrush");
        }
        else if (flyout is Microsoft.UI.Xaml.Controls.Flyout panel) panel.FlyoutPresenterStyle = Solid(typeof(Microsoft.UI.Xaml.Controls.FlyoutPresenter), 420);
        return flyout;
    }

    private static Style Solid(Type presenter, double width)
    {
        var s = new Style(presenter);
        s.Setters.Add(new Setter(Microsoft.UI.Xaml.Controls.Control.BackgroundProperty, Brush("MenuBrush")));
        s.Setters.Add(new Setter(Microsoft.UI.Xaml.Controls.Control.CornerRadiusProperty, new CornerRadius(8)));
        if (width > 0) s.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, width));
        return s;
    }

    /// <summary>Gives a button that is made of an icon and texts those texts as its name, for screen readers. (Windows only does it for plain text.)</summary>
    public static void Name(ContentControl c, string before = "")
    {
        static IEnumerable<string> Texts(object? o) => o switch
        {
            TextBlock t => [t.Text],
            Panel p => p.Children.SelectMany(Texts),
            Microsoft.UI.Xaml.Controls.Border b => Texts(b.Child),
            _ => [],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(c, before + string.Join(" ", Texts(c.Content).Where(t => t.Length > 0)));
    }

    /// <summary>Applies the surface style to a floating pill: fully rounded and with an inner top highlight in liquid glass,
    /// the usual radius 8 in frosted glass. The first call wraps the pill's content so the highlight can sit behind it.</summary>
    public static void Surface(Microsoft.UI.Xaml.Controls.Border b, double pillRadius)
    {
        var liquid = FileMind.ThemeEngine.Liquid;
        b.CornerRadius = new CornerRadius(liquid ? pillRadius : 8);
        if (b.Child is not Microsoft.UI.Xaml.Controls.Grid { Tag: "sheen" } g)
        {
            var child = b.Child; b.Child = null;
            g = new Microsoft.UI.Xaml.Controls.Grid { Tag = "sheen" };
            g.Children.Add(new Microsoft.UI.Xaml.Controls.Border { IsHitTestVisible = false, Margin = new Thickness(1), Background = Brush("LiquidSheenBrush") });
            g.Children.Add(new Microsoft.UI.Xaml.Controls.Border { IsHitTestVisible = false, Margin = new Thickness(-1), BorderThickness = new Thickness(1), BorderBrush = Brush("LiquidEdgeBrush") });
            // The room around the content moves inwards with it, or the highlight would draw a second, smaller box inside the first.
            if (child is Microsoft.UI.Xaml.FrameworkElement inner)
            {
                var (m, p) = (inner.Margin, b.Padding);
                inner.Margin = new Thickness(m.Left + p.Left, m.Top + p.Top, m.Right + p.Right, m.Bottom + p.Bottom);
                b.Padding = default;
            }
            if (child is not null) g.Children.Add(child);
            b.Child = g;
        }
        ((Microsoft.UI.Xaml.Controls.Border)g.Children[0]).CornerRadius = new CornerRadius(Math.Max(0, b.CornerRadius.TopLeft - 1));
        ((Microsoft.UI.Xaml.Controls.Border)g.Children[1]).CornerRadius = b.CornerRadius;
        if (b.Shadow is ThemeShadow) b.Translation = new System.Numerics.Vector3(0, 0, liquid ? 32 : 24);
    }
}
