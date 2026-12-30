using System.Runtime.InteropServices;

namespace FileMind;

/// <summary>The microphone as a stream of 16 kHz, mono, 16-bit sound in 30 ms pieces, plus its loudness. Nothing is stored.
/// It talks to Windows' audio engine (WASAPI) directly and has Windows deliver exactly this format, so opening it is quick
/// and listening costs next to nothing.</summary>
public sealed class MicStream : IDisposable
{
    private const int Rate = 16000, ChunkBytes = Rate * 2 * 30 / 1000;
    private volatile bool _stop;
    private Thread? _thread;

    /// <summary>A 30 ms piece of little-endian int16 mono 16 kHz sound (raised off the UI thread).</summary>
    public event Action<byte[]>? Chunk;
    /// <summary>Loudness of the latest piece, 0 to 1.</summary>
    public event Action<double>? Level;

    /// <summary>Starts listening; finishes once sound is coming in. Throws <see cref="SpeechException"/> ("mic_denied" or
    /// "no_mic") when that is not possible.</summary>
    public Task StartAsync()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Run(started)) { IsBackground = true, Name = "Microphone", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        return started.Task;
    }

    private void Run(TaskCompletionSource started)
    {
        IAudioClient2? client = null;
        IAudioCaptureClient? capture = null;
        using var ready = new AutoResetEvent(false);
        try
        {
            var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Check(devices.GetDefaultAudioEndpoint(1, 0, out var device));                      // eCapture, eConsole
            var clientId = typeof(IAudioClient2).GUID;
            Check(device.Activate(ref clientId, 23, IntPtr.Zero, out var activated));          // CLSCTX_ALL
            client = (IAudioClient2)activated;
            // "Speech" lets the microphone's own noise reduction and volume control work for a voice. Optional: some drivers refuse.
            var properties = new AudioClientProperties { Size = Marshal.SizeOf<AudioClientProperties>(), Category = 9 };
            _ = client.SetClientProperties(ref properties);
            var format = new WaveFormat { Tag = 1, Channels = 1, Rate = Rate, BytesPerSecond = Rate * 2, BlockAlign = 2, Bits = 16 };
            // Event driven, with Windows converting from whatever the microphone really delivers.
            Check(client.Initialize(0, 0x00040000 | 0x80000000 | 0x08000000, 1_000_000, 0, ref format, IntPtr.Zero));
            Check(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            var captureId = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref captureId, out var service));
            capture = (IAudioCaptureClient)service;
            Check(client.Start());
            started.TrySetResult();

            var pending = new byte[ChunkBytes];
            var filled = 0;
            while (!_stop)
            {
                if (!ready.WaitOne(500)) continue;
                while (!_stop && capture.GetNextPacketSize(out var frames) == 0 && frames > 0)
                {
                    if (capture.GetBuffer(out var data, out frames, out var flags, out _, out _) != 0) break;
                    for (int at = 0, left = (int)frames * 2; left > 0;)
                    {
                        var n = Math.Min(left, ChunkBytes - filled);
                        if ((flags & 2) != 0) Array.Clear(pending, filled, n);                 // Windows says: this is silence
                        else Marshal.Copy(data + at, pending, filled, n);
                        at += n; left -= n; filled += n;
                        if (filled < ChunkBytes) continue;
                        filled = 0;
                        Level?.Invoke(Loudness(pending));
                        Chunk?.Invoke((byte[])pending.Clone());
                    }
                    capture.ReleaseBuffer(frames);
                }
            }
        }
        catch (Exception ex)
        {
            var denied = ex.HResult == unchecked((int)0x80070005);
            var problem = new SpeechException(denied ? "mic_denied" : "no_mic",
                denied ? "Microphone access is off for desktop apps." : $"No microphone could be opened (0x{ex.HResult:X8}).");
            if (!started.TrySetException(problem)) App.Log("mic", ex, "the microphone stopped");  // unplugged half way
        }
        finally
        {
            try { client?.Stop(); } catch (Exception) { }
            if (capture is not null) Marshal.FinalReleaseComObject(capture);
            if (client is not null) Marshal.FinalReleaseComObject(client);
        }
    }

    private static double Loudness(byte[] pcm)
    {
        double sum = 0;
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        foreach (var s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / samples.Length) / 32768;
    }

    private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    /// <summary>Stops at once; the microphone is released a moment later on its own thread.</summary>
    public void Dispose() => _stop = true;

    // ---- the few parts of the Windows audio interfaces used here
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long duration, long period, ref WaveFormat format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, ref WaveFormat format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long usual, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref AudioClientProperties properties);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [StructLayout(LayoutKind.Sequential)] private struct AudioClientProperties { public int Size, Offload, Category, Options; }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat { public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort BlockAlign, Bits, Extra; }
}
