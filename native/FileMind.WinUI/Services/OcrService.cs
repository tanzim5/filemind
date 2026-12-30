using System.Diagnostics;
using System.Runtime.InteropServices;
using FileMind.Core;
using Windows.Media.Ocr;

namespace FileMind;

/// <summary>Has the text in pictures read with Windows' own OCR (on this PC, nothing is uploaded) and hands it to the engine,
/// so a search for words that appear inside a screenshot, a slide or a render finds it. The reading itself happens in a quiet
/// helper (<see cref="PictureReader"/>), one picture at a time. It waits while folders are being read and while someone is
/// using File Mind, and the helper is gone as soon as every picture has been read.</summary>
internal static class OcrService
{
    private const int Batch = 24;
    private static CancellationTokenSource? _cts;

    public static void Start()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => LoopAsync(ct));                   // nothing here belongs on the window's thread
    }

    private static async Task LoopAsync(CancellationToken ct)
    {
        try { if (OcrEngine.AvailableRecognizerLanguages.Count == 0) return; } catch (Exception) { return; }     // no language pack for OCR on this PC
        using var reader = new PictureReader();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_OCR_AFTER"), out var soon) ? soon : 45), ct);
            while (true)
            {
                try
                {
                    var rt = AppRuntime.Current;
                    if (rt.Api is not { } api || rt.Settings.OcrMode == "off") { reader.Dispose(); await Task.Delay(15000, ct); continue; }
                    if ((await api.GetStatusAsync(ct)).Running) { reader.Dispose(); await Task.Delay(20000, ct); continue; }
                    var batch = await api.GetOcrPendingAsync(rt.Settings.OcrMode, Batch, ct);
                    if (batch.Count == 0) { reader.Dispose(); await Task.Delay(120000, ct); continue; }
                    var read = new List<(int Id, string Text)>();
                    foreach (var (id, path) in batch)
                    {
                        while (InUse()) await Task.Delay(1000, ct);
                        read.Add((id, await reader.ReadAsync(path, ct)));
                    }
                    await api.StoreOcrAsync(read, ct);      // even an empty result is kept, so it is not asked for again
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { Diag.Log("ocr.loop", ex); await Task.Delay(30000, ct); }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>File Mind is in front and the mouse or the keyboard was used just now: the disk and the memory are theirs.</summary>
    private static bool InUse()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        if (pid != Environment.ProcessId) return false;
        var last = new LastInput { Size = 8 };
        return GetLastInputInfo(ref last) && unchecked((uint)Environment.TickCount - last.Time) < 5000;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
}
