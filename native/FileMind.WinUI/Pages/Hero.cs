using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace FileMind.Pages;

/// <summary>The File Mind mark on the opening and first-run screens: one centred mark that settles in once
/// (a short fade and scale, under 400 ms) and then stays still. No glow and no loop.</summary>
internal static class Hero
{
    public static FrameworkElement Mark(double size)
    {
        var mark = new Image
        {
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/icon.png")),
            Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false,
        };
        mark.Loaded += (_, _) => SettleIn(mark, size);
        return mark;
    }

    /// <summary>Fades in from 0 and scales from 94 % to 100 % in 360 ms, once. Nothing waits for it.</summary>
    public static void SettleIn(UIElement e, double size)
    {
        if (!Anim.On) return;
        try
        {
            var v = ElementCompositionPreview.GetElementVisual(e);
            var c = v.Compositor;
            v.CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0);
            var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f));
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0); fade.InsertKeyFrame(1, 1, ease); fade.Duration = TimeSpan.FromMilliseconds(320);
            var scale = c.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0, new Vector3(0.94f, 0.94f, 1)); scale.InsertKeyFrame(1, Vector3.One, ease); scale.Duration = TimeSpan.FromMilliseconds(360);
            v.StartAnimation("Opacity", fade);
            v.StartAnimation("Scale", scale);
        }
        catch (Exception) { }
    }
}
