using System.Diagnostics;
using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileMind;

/// <summary>Development aid (FILEMIND_DEV_PAGE=clicks): does what a person does, one thing after another, and writes down for each
/// how long the window stood still, when the answer was on screen, when its pictures were, and how much was built for it.</summary>
internal static class ClickBench
{
    public static readonly bool Wanted = Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") == "clicks";
    public static bool On { get; private set; }
    /// <summary>Counted by the parts that do the work, only while this runs.</summary>
    public static int Tiles, Decodes, Chips;
    private static long _lap;
    internal static void Lap(string? what)
    {
        var now = Stopwatch.GetTimestamp();
        if (On && what is not null) App.Log("lap", null, $"{what} {Stopwatch.GetElapsedTime(_lap, now).TotalMilliseconds:0.0}");
        _lap = Stopwatch.GetTimestamp();
    }
    /// <summary>The list on screen changed.</summary>
    public static void Changed() { if (On && _changed == 0) _changed = Stopwatch.GetTimestamp(); }

    private static long _changed;
    private static readonly List<double> Frames = [];
    private static long _last;

    public static async Task RunAsync(IEnumerable<(string Name, Func<Task> Do)> steps, Func<bool> pictures)
    {
        On = true;
        CompositionTarget.Rendering += Frame;
        var all = new List<double>(); var worst = 0.0;
        foreach (var (name, act) in steps)
        {
            await Task.Delay(150);
            Tiles = Decodes = Chips = 0; _changed = 0; Frames.Clear();
            SmoothClock.Stir();                                   // a person's pointer would have done this
            var from = _last = Stopwatch.GetTimestamp();
            var clock = Stopwatch.StartNew();
            Task going;
            try { going = act(); } catch (Exception ex) { App.Log("click", ex, name); continue; }
            var still = clock.Elapsed.TotalMilliseconds;
            double seen = -1;
            while (clock.ElapsedMilliseconds < 1600)
            {
                await Task.Delay(8);
                if (going.IsCompleted && (_changed != 0 || clock.ElapsedMilliseconds > 250) && pictures()) { if (seen < 0) seen = clock.Elapsed.TotalMilliseconds; if (clock.ElapsedMilliseconds > seen + 350) break; }
                else seen = -1;
            }
            try { await going; } catch (Exception ex) { App.Log("click", ex, name); }
            var frames = Frames.ToArray(); var bad = frames.Length == 0 ? 0 : frames.Max();
            all.Add(bad); worst = Math.Max(worst, bad);
            App.Log("click", null, $"{name,-16} click {still,4:0} ms | answer {(_changed == 0 ? "   -" : $"{Stopwatch.GetElapsedTime(from, _changed).TotalMilliseconds,4:0}")} | pictures {seen,4:0} | longest frame {bad,4:0} usual {(frames.Length == 0 ? 0 : frames.Order().ElementAt(frames.Length / 2)),3:0} | late {frames.Count(f => f > 25),2} | tiles {Tiles,3} decoded {Decodes,3} chips {Chips,3}");
        }
        CompositionTarget.Rendering -= Frame;
        On = false;
        all.Sort();
        App.Log("click", null, $"done: longest frame, median {all[all.Count / 2]:0} ms, worst {worst:0} ms; memory {Process.GetCurrentProcess().PrivateMemorySize64 >> 20} MB");
    }

    private static void Frame(object? sender, object e)
    {
        var now = Stopwatch.GetTimestamp();
        Frames.Add(Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds);
        _last = now;
    }
}
