using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMind.Pages;

/// <summary>The tiny blurred version of every picture that the engine keeps in one file (see tiny.py). It is mapped into memory, so a
/// tile has its picture in the same moment it appears, however fast the gallery moves. Only used on the window's own thread.</summary>
internal static class TinyPictures
{
    private const int Pixels = 1024, Slot = 8 + 2 * Pixels;
    private static MemoryMappedViewAccessor? _view;
    private static long _length, _lookedAt = -60_000;
    private static bool _reading;
    private static readonly byte[] Raw = new byte[Slot], Bgra = new byte[4 * Pixels];

    /// <summary>To put under a picture that is still loading. The other brush is for files that have no tiny picture yet.</summary>
    public static Brush? Under(int id, string? thumb, Brush? other) =>
        Get(id, thumb) is { } tiny ? new ImageBrush { ImageSource = tiny, Stretch = Stretch.UniformToFill } : other;

    private static ImageSource? Get(int id, string? thumb)
    {
        if (thumb is not { Length: > 8 } || !uint.TryParse(thumb.AsSpan(0, 8), System.Globalization.NumberStyles.HexNumber, null, out var stamp)) return null;
        var at = (long)id * Slot;
        if (at + Slot > _length) { LookAgain(); return null; }
        _view!.ReadArray(at, Raw, 0, Slot);
        int w = Raw[4], h = Raw[5];
        if (BitConverter.ToUInt32(Raw, 0) != stamp || w == 0 || h == 0 || w * h > Pixels) return null;
        for (int i = 0, s = 8, d = 0; i < w * h; i++, s += 2, d += 4)
        {
            var p = Raw[s] | Raw[s + 1] << 8;
            int r = p >> 11, g = p >> 5 & 63, b = p & 31;
            Bgra[d] = (byte)(b << 3 | b >> 2); Bgra[d + 1] = (byte)(g << 2 | g >> 4); Bgra[d + 2] = (byte)(r << 3 | r >> 2); Bgra[d + 3] = 255;
        }
        var image = new WriteableBitmap(w, h);
        Bgra.AsBuffer(0, 4 * w * h).CopyTo(image.PixelBuffer);
        return image;
    }

    /// <summary>The engine makes the file longer as files are added. It is opened and read through once in the background, so that a
    /// tile never waits for the disk, however busy that is; until then tiles show their main colour. At most every two seconds.</summary>
    public static void Warm()
    {
        _view?.Dispose();
        _view = null;
        _length = 0;
        _lookedAt = -60_000;
        LookAgain();
    }

    private static async void LookAgain()
    {
        if (_reading || TileVm.DiskThumbs is not { } folder || Environment.TickCount64 - _lookedAt < 2000) return;
        _lookedAt = Environment.TickCount64;
        _reading = true;
        try
        {
            var (had, path) = (_length, Path.Combine(Path.GetDirectoryName(folder.TrimEnd('\\', '/')) ?? "", "tiny.bin"));
            var (view, length) = await Task.Run(() => Read(path, had));
            if (folder != TileVm.DiskThumbs) { view?.Dispose(); return; }
            if (view is null) return;
            _view?.Dispose();
            (_view, _length) = (view, length);
        }
        catch (Exception ex) { App.Log("tiny", ex, ex.Message); }
        finally { _reading = false; if (folder != TileVm.DiskThumbs) LookAgain(); }
    }

    private static (MemoryMappedViewAccessor?, long) Read(string path, long had)
    {
        var length = new FileInfo(path) is { Exists: true } f ? f.Length / Slot * Slot : 0;
        if (length <= had) return (null, 0);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
        var view = file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
        for (long at = 0; at < length; at += 4096) view.ReadByte(at);        // brings every page in
        return (view, length);
    }
}
