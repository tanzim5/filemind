using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FileMind.Pages;

/// <summary>The few small motions the app uses, all on the composition thread (cheap) and all off when Windows has
/// "Animation effects" turned off, in which case things simply appear.</summary>
internal static class Anim
{
    private static readonly Windows.UI.ViewManagement.UISettings Ui = new();

    public static bool On
    {
        get { try { return Ui.AnimationsEnabled; } catch { return true; } }
    }

    private static CubicBezierEasingFunction Ease(Compositor c) => c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f));

    /// <summary>Fades an element in (and slides it up from <paramref name="fromY"/> pixels below) once.</summary>
    public static void In(UIElement? e, int ms = 150, double fromY = 0, int delayMs = 0)
    {
        if (e is null || !On) return;
        try
        {
            var v = ElementCompositionPreview.GetElementVisual(e);
            var c = v.Compositor;
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0); fade.InsertKeyFrame(1, 1, Ease(c));
            fade.Duration = TimeSpan.FromMilliseconds(ms);
            if (delayMs > 0) { fade.DelayTime = TimeSpan.FromMilliseconds(delayMs); fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
            v.StartAnimation("Opacity", fade);
            if (fromY != 0)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(e, true);
                var slide = c.CreateScalarKeyFrameAnimation();
                slide.InsertKeyFrame(0, (float)fromY); slide.InsertKeyFrame(1, 0, Ease(c));
                slide.Duration = TimeSpan.FromMilliseconds(ms + 40);
                if (delayMs > 0) { slide.DelayTime = TimeSpan.FromMilliseconds(delayMs); slide.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
                v.StartAnimation("Translation.Y", slide);
            }
        }
        catch (Exception) { }
    }

    /// <summary>Fades an element out, then runs <paramref name="done"/> (at once when animations are off).</summary>
    public static void Out(UIElement e, int ms, Action done)
    {
        if (!On) { done(); return; }
        try
        {
            var v = ElementCompositionPreview.GetElementVisual(e);
            var c = v.Compositor;
            var a = c.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(1, 0, Ease(c)); a.Duration = TimeSpan.FromMilliseconds(ms);
            var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
            v.StartAnimation("Opacity", a);
            batch.End();
            batch.Completed += (_, _) => e.DispatcherQueue.TryEnqueue(() => { done(); v.Opacity = 1; });
        }
        catch (Exception) { done(); }
    }

    /// <summary>Scales with a small spring: settles quickly, and a low damping gives a slight overshoot.</summary>
    internal static void Spring(UIElement e, float to, float damping, int periodMs)
    {
        if (!On) return;
        try
        {
            var v = ElementCompositionPreview.GetElementVisual(e);
            if (e is FrameworkElement fe) v.CenterPoint = new Vector3((float)fe.ActualWidth / 2, (float)fe.ActualHeight / 2, 0);
            var a = v.Compositor.CreateSpringVector3Animation();
            a.FinalValue = new Vector3(to, to, 1);
            a.DampingRatio = damping;
            a.Period = TimeSpan.FromMilliseconds(periodMs);
            v.StartAnimation("Scale", a);
        }
        catch (Exception) { }
    }

    internal static void Scale(UIElement e, float to, int ms)
    {
        try
        {
            var v = ElementCompositionPreview.GetElementVisual(e);
            if (e is FrameworkElement fe) v.CenterPoint = new Vector3((float)fe.ActualWidth / 2, (float)fe.ActualHeight / 2, 0);
            var a = v.Compositor.CreateVector3KeyFrameAnimation();
            a.InsertKeyFrame(1, new Vector3(to, to, 1), Ease(v.Compositor));
            a.Duration = TimeSpan.FromMilliseconds(ms);
            v.StartAnimation("Scale", a);
        }
        catch (Exception) { }
    }

    /// <summary>The glow behind a microphone follows the voice: larger and brighter the louder it is. Null puts it away.
    /// It eases between readings on the composition thread, so it looks continuous.</summary>
    internal static void Voice(UIElement glow, double? level)
    {
        try
        {
            var v = ElementCompositionPreview.GetElementVisual(glow);
            var loud = (float)Math.Clamp(Math.Sqrt(level ?? 0) * 2.2, 0, 1);       // the ear hears loudness roughly like this
            if (glow is FrameworkElement fe) v.CenterPoint = new Vector3((float)fe.ActualWidth / 2, (float)fe.ActualHeight / 2, 0);
            var ease = v.Compositor.CreateLinearEasingFunction();
            var fade = v.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, level is null ? 0 : 0.18f + 0.4f * loud, ease); fade.Duration = TimeSpan.FromMilliseconds(level is null ? 160 : 70);
            v.StartAnimation("Opacity", fade);
            var size = level is null || !On ? 1 : 1 + 0.45f * loud;
            var grow = v.Compositor.CreateVector3KeyFrameAnimation();
            grow.InsertKeyFrame(1, new Vector3(size, size, 1), ease); grow.Duration = TimeSpan.FromMilliseconds(70);
            v.StartAnimation("Scale", grow);
        }
        catch (Exception) { }
    }

    private static ButtonBase? _down;


    /// <summary>Every button and chip under <paramref name="root"/> dips to 97% while pressed.</summary>
    /// <summary>Raises a card a little under the pointer and lets it back down. A lift, not a zoom: the
    /// card keeps its size, so nothing around it appears to move and text stays exactly as sharp. Runs on
    /// the composition thread, so a gallery full of them costs the UI thread nothing.</summary>
    public static void Lift(UIElement? e, bool up, float pixels = 3f)
    {
        if (e is null || !On) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(e, true);
            var v = ElementCompositionPreview.GetElementVisual(e);
            var c = v.Compositor;
            var move = c.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1, new Vector3(0, up ? -pixels : 0, 0), Ease(c));
            move.Duration = TimeSpan.FromMilliseconds(up ? 110 : 160);
            v.StartAnimation("Translation", move);
        }
        catch (Exception) { }
    }

    public static void HookPress(UIElement root)
    {
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!On) return;
            for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
                if (d is ButtonBase b && b.IsEnabled) { _down = b; Spring(b, 0.965f, 0.9f, 40); return; }
        }), true);
        void Up(object s, PointerRoutedEventArgs e) { if (_down is { } b) { _down = null; Spring(b, 1f, 0.55f, 60); } }
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Up), true);
        root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(Up), true);
        root.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(Up), true);
    }
}
