using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace FileMind;

/// <summary>Measures how long each frame actually took, so "smooth" is a number rather than an opinion.
///
/// A 60 Hz display gives each frame 16.7 ms. A frame that takes longer is one the user sees as a stutter,
/// and a run of them is a visible hitch. Turn it on with FILEMIND_DEV_FPS=1 and it writes a summary to the
/// log every few seconds: the median, the worst 5 %, and how many frames missed their slot.</summary>
public static class FrameWatch
{
    private static readonly List<double> _frames = [];
    private static readonly Stopwatch _clock = Stopwatch.StartNew();
    private static double _last;
    private static long _reportAt;
    private static string _label = "";

    public static bool On { get; private set; }

    /// <summary>One frame's budget at 60 Hz. Anything longer is a frame the user did not get.</summary>
    public const double Budget = 1000.0 / 60;

    public static void Start()
    {
        if (On || Environment.GetEnvironmentVariable("FILEMIND_DEV_FPS") is not { Length: > 0 }) return;
        On = true;
        _last = _clock.Elapsed.TotalMilliseconds;
        _reportAt = Environment.TickCount64 + 5000;
        CompositionTarget.Rendering += OnFrame;
        App.Trace("frame watch on");
    }

    /// <summary>Names what is happening, so a report can be read against it ("scrolling the library").</summary>
    public static void Mark(string what)
    {
        if (!On) return;
        Report();
        _label = what;
    }

    /// <summary>A line in the same log, while frames are being watched.</summary>
    public static void Note(string what) { if (On) App.Log("fps", null, what); }

    private static void OnFrame(object? sender, object e)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var delta = now - _last;
        _last = now;
        if (delta is > 0 and < 2000) _frames.Add(delta);
        if (delta > 100) App.Log("fps", null, $"one frame of {delta:F0} ms ended {BootClock.Now} ms after the start");
        if (Environment.TickCount64 >= _reportAt) Report();
    }

    private static void Report()
    {
        _reportAt = Environment.TickCount64 + 5000;
        if (_frames.Count < 10) { _frames.Clear(); return; }
        var sorted = _frames.ToArray();
        Array.Sort(sorted);
        double At(double q) => sorted[Math.Clamp((int)(sorted.Length * q), 0, sorted.Length - 1)];
        var late = sorted.Count(d => d > Budget * 1.5);
        var bad = sorted.Count(d => d > Budget * 3);
        var fps = 1000.0 / At(0.5);
        App.Log("fps", null,
            $"{_label,-22} frames {sorted.Length,5}  median {At(0.5),5:F1} ms ({fps:F0} fps)  " +
            $"p95 {At(0.95),6:F1}  worst {sorted[sorted.Length - 1],6:F1}  late {late,4} ({100.0 * late / sorted.Length:F1} %)  hitches {bad}");
        _frames.Clear();
    }
}
