using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace FileMind.Pages;

/// <summary>A short move an icon makes when the pointer reaches it. Only icons that stand for something
/// with a working part move: an arrow goes where it points, Refresh and Settings turn, a bin tips its lid.
/// Everything else stays still — a picture of a photo has nothing to do, and making it swell on hover
/// reads as a glitch rather than as motion. Settings › Appearance › Icon motion turns the lot off.</summary>
public static class IconMotion
{
    private enum Move { Up, Down, Left, Right, Turn, Tip }

    private static readonly Dictionary<string, Move> Moves = new()
    {
        ["back"] = Move.Left, ["fwd"] = Move.Right, ["chevup"] = Move.Up, ["chevdown"] = Move.Down,
        ["download"] = Move.Down, ["export"] = Move.Up, ["upload"] = Move.Up,
        ["refresh"] = Move.Turn, ["settings"] = Move.Turn, ["f-settings"] = Move.Turn,
        ["trash"] = Move.Tip,
    };

    public static bool Enabled
    {
        get { try { return AppRuntime.Current.Settings.IconMotion; } catch (Exception) { return true; } }
    }

    public static bool Moves_(string kind) => Moves.ContainsKey(kind ?? "");

    /// <summary>Plays the move for <paramref name="kind"/>, or nothing if that icon has no move.</summary>
    public static void Play(UIElement icon, string kind)
    {
        if (!Enabled || !Moves.TryGetValue(kind ?? "", out var move)) return;
        try
        {
            if (icon.RenderTransform is not CompositeTransform t)
            {
                t = new CompositeTransform();
                icon.RenderTransform = t;
                icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            }
            var board = new Storyboard();
            switch (move)
            {
                case Move.Turn: Add(board, t, nameof(CompositeTransform.Rotation), 0, 180, 360, 520); break;
                case Move.Tip: Add(board, t, nameof(CompositeTransform.Rotation), 0, -10, 0, 360); break;
                case Move.Up: Add(board, t, nameof(CompositeTransform.TranslateY), 0, -3, 0); break;
                case Move.Down: Add(board, t, nameof(CompositeTransform.TranslateY), 0, 3, 0); break;
                case Move.Left: Add(board, t, nameof(CompositeTransform.TranslateX), 0, -3, 0); break;
                case Move.Right: Add(board, t, nameof(CompositeTransform.TranslateX), 0, 3, 0); break;
            }
            board.Begin();
        }
        catch (Exception ex) { App.Log("icon-motion", ex, kind); }
    }

    private static void Add(Storyboard board, DependencyObject target, string property, double from, double mid, double to, int ms = 300)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        a.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(ms * 0.5),
            Value = mid,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        a.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(ms),
            Value = to,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        });
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, property);
        board.Children.Add(a);
    }
}
