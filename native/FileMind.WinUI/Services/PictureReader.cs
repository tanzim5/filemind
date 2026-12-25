using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

namespace FileMind;

/// <summary>Reads the words in pictures in a process of its own, so that hours of reading never cost the window a frame: Windows
/// runs it only when nobody else wants the processor, on the efficient cores, and gets its memory back when the work is done. A
/// picture that makes Windows' reader hang costs one picture and not the app.
/// The two sides talk in lines: a path goes in, its text comes back as JSON.</summary>
internal sealed class PictureReader : IDisposable
{
    public const string Role = "--read-pictures";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private Process? _helper;

    // ---- the app's side
    /// <summary>The words in a picture; empty when there are none or it can't be read.</summary>
    public async Task<string> ReadAsync(string path, CancellationToken ct)
    {
        try
        {
            var helper = _helper ??= Start();
            await helper.StandardInput.WriteLineAsync(path.AsMemory(), ct);
            await helper.StandardInput.FlushAsync(ct);
            var line = await helper.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(Patience, ct);
            if (line is not null) return JsonSerializer.Deserialize<string>(line) ?? "";
            App.Log("ocr", null, "the reader ended at a " + Path.GetExtension(path));
        }
        catch (TimeoutException) { App.Log("ocr", null, $"gave up on a {Path.GetExtension(path)} after {Patience.TotalSeconds} s"); }
        catch (IOException ex) { Core.Diag.Log("ocr", ex); }
        catch (OperationCanceledException) { Dispose(); throw; }
        Dispose();
        return "";
    }

    private static Process Start()
    {
        var utf8 = new UTF8Encoding(false);
        var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Role)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8,
        })!;
        return p;
    }

    /// <summary>Ends the helper; the next picture starts a new one.</summary>
    public void Dispose()
    {
        if (_helper is not { } p) return;
        _helper = null;
        try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
        p.Dispose();
    }

    // ---- the helper's side
    public static void Serve()
    {
        BeQuiet();
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        using var from = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var to = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        while (from.ReadLine() is { } path)                     // ends by itself when the app does
        {
            var text = "";
            try { if (engine is not null) text = Task.Run(() => ReadAsync(engine, path)).GetAwaiter().GetResult(); }
            catch (Exception) { }
            to.WriteLine(JsonSerializer.Serialize(text));
        }
    }

    private static async Task<string> ReadAsync(OcrEngine engine, string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        // A large square is a texture or a render, never a page or a screenshot: half the size shows its words too, for a quarter of the work.
        var most = decoder.PixelWidth == decoder.PixelHeight ? 2048.0 : 4000.0;
        double k = Math.Min(1.0, Math.Min(most, OcrEngine.MaxImageDimension) / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform { ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * k)), ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * k)) };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                                                               ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return (await engine.RecognizeAsync(bitmap)).Text ?? "";
    }

    /// <summary>Lowest priority for the processor and the disk, and Windows' efficiency mode.</summary>
    private static void BeQuiet()
    {
        try
        {
            var me = GetCurrentProcess();
            SetPriorityClass(me, 0x40);                         // idle
            var low = 1;
            NtSetInformationProcess(me, 33, ref low, 4);        // the disk (Windows' own background mode would also cap the memory at 32 MB)
            var eco = new Throttling { Version = 1, Control = 1, State = 1 };
            SetProcessInformation(me, 4, ref eco, Marshal.SizeOf<Throttling>());
        }
        catch (Exception) { }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Throttling { public uint Version, Control, State; }
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(nint process, uint what);
    [DllImport("ntdll.dll")] private static extern int NtSetInformationProcess(nint process, int kind, ref int value, int size);
    [DllImport("kernel32.dll")] private static extern bool SetProcessInformation(nint process, int kind, ref Throttling value, int size);
}
