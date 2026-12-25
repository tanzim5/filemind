using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace FileMind;

/// <summary>Sixty frames a second instead of thirty-two. WinUI waits for its next frame with an ordinary Windows timer, and those only
/// go off every 15.6 ms unless a program asks for better: a frame that is due after 16.9 ms then comes after 31. So better is asked for,
/// but only while someone is doing something in the window. An idle File Mind leaves the clock alone, which saves power.</summary>
internal static class SmoothClock
{
    private const long Rest = 8000;
    private static readonly DispatcherTimer Look = new() { Interval = TimeSpan.FromSeconds(4) };
    private static long _last;
    private static bool _on;

    static SmoothClock() => Look.Tick += (_, _) =>
    {
        if (Environment.TickCount64 - _last < Rest) return;
        Look.Stop();
        _on = false;
        timeEndPeriod(1);
    };

    /// <summary>Something is moving, or is about to. Costs one clock reading.</summary>
    public static void Stir()
    {
        _last = Environment.TickCount64;
        if (_on) return;
        _on = true;
        timeBeginPeriod(1);
        Look.Start();
    }

    /// <summary>Everything a person does with the mouse, a pen, a finger or the keys counts, whoever handles it.</summary>
    public static void Follow(UIElement root)
    {
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => Stir()), true);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Stir()), true);
        root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => Stir()), true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => Stir()), true);
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
}
