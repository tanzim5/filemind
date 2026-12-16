using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace FileMind.Pages;

/// <summary>A short move an icon makes when the pointer reaches it — a nudge in its own direction, a turn,
/// or a small lift. It runs on the composition thread, so it costs nothing on a scrolling page, and the
/// whole thing is off when Settings › Appearance › Icon motion is off.</summary>
public static class IconMotion
{
    private enum Move { Pop, Up, Down, Left, Right, Turn, Tilt }

    // Each icon moves the way its shape suggests: an arrow goes where it points, Refresh turns, a bin tips.
    private static readonly Dictionary<string, Move> Moves = new()
    {
        ["back"] = Move.Left, ["fwd"] = Move.Right, ["chevup"] = Move.Up, ["chevdown"] = Move.Down,
        ["download"] = Move.Down, ["export"] = Move.Up, ["upload"] = Move.Up,
        ["refresh"] = Move.Turn, ["settings"] = Move.Turn, ["f-settings"] = Move.Turn,
        ["trash"] = Move.Tilt, ["mic"] = Move.Tilt, ["star"] = Move.Tilt, ["tag"] = Move.Tilt,
        ["folder"] = Move.Tilt, ["folderplus"] = Move.Tilt, ["palette"] = Move.Tilt,
    };

    public static bool Enabled
    {
        get { try { return AppRuntime.Current.Settings.IconMotion; } catch (Exception) { return true; } }
    }

    /// <summary>Plays the move for <paramref name="kind"/> on <paramref name="icon"/>. Safe to call again
    /// while one is still running: the new one takes over from where it is.</summary>
    public static void Play(UIElement icon, string kind)
    {
        if (!Enabled) return;
        try
        {
            if (icon.RenderTransform is not CompositeTransform t)
            {
                t = new CompositeTransform();
                icon.RenderTransform = t;
                icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            }
            var move = Moves.TryGetValue(kind ?? "", out var m) ? m : Move.Pop;
            var board = new Storyboard();
            switch (move)
            {
                case Move.Turn: Add(board, t, nameof(CompositeTransform.Rotation), 0, 180, 0, 420); break;
                case Move.Tilt: Add(board, t, nameof(CompositeTransform.Rotation), 0, -9, 0); break;
                case Move.Up: Add(board, t, nameof(CompositeTransform.TranslateY), 0, -3, 0); break;
                case Move.Down: Add(board, t, nameof(CompositeTransform.TranslateY), 0, 3, 0); break;
                case Move.Left: Add(board, t, nameof(CompositeTransform.TranslateX), 0, -3, 0); break;
                case Move.Right: Add(board, t, nameof(CompositeTransform.TranslateX), 0, 3, 0); break;
                default:
                    Add(board, t, nameof(CompositeTransform.ScaleX), 1, 1.14, 1);
                    Add(board, t, nameof(CompositeTransform.ScaleY), 1, 1.14, 1);
                    break;
            }
            board.Begin();
        }
        catch (Exception ex) { App.Log("icon-motion", ex, kind); }
    }

    private static void Add(Storyboard board, DependencyObject target, string property, double from, double peak, double to, int ms = 280)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        a.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(ms * 0.45),
            Value = peak,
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

    /// <summary>Menu rows own their icon, so the row is what the pointer reaches. Every menu icon makes the
    /// same small lift — a menu reads as one list, not a row of separate buttons.</summary>
    public static void Follow(MenuFlyoutItemBase row)
    {
        row.PointerEntered += (s, _) =>
        {
            if (!Enabled) return;
            var icon = s switch
            {
                MenuFlyoutItem i => i.Icon,
                MenuFlyoutSubItem i => i.Icon,
                _ => null,
            };
            if (icon is not null) Play(icon, "");
        };
    }
}
