using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

namespace FileMind;

/// <summary>Reads the words in a picture using the text recognition built into Windows — the same one
/// behind Snipping Tool's Text actions. It runs on this PC, needs no model download and no engine.</summary>
public static class TextInImage
{
    private static OcrEngine? _engine;
    private static bool _tried;

    /// <summary>The recognizer for the languages this PC is set up for, or null if Windows has none installed.</summary>
    public static OcrEngine? Engine
    {
        get
        {
            if (_tried) return _engine;
            _tried = true;
            try { _engine = OcrEngine.TryCreateFromUserProfileLanguages(); }
            catch (Exception ex) { FileMind.Core.Diag.Log("ocr.engine", ex); }
            return _engine;
        }
    }

    public static bool Available => Engine is not null;

    /// <summary>The text in <paramref name="file"/>, one line per line as it is laid out in the picture.
    /// An empty string means the picture has no text in it.</summary>
    public static async Task<string> ReadAsync(StorageFile file)
    {
        var engine = Engine ?? throw new InvalidOperationException(
            "Windows has no text recognition language installed. Add one under Settings › Time & language › Language & region.");
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);

        // Windows refuses anything past MaxImageDimension, and reads small text poorly, so bring the
        // longest side into a range it is happy with. The decoder does the scaling itself.
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        if (w == 0 || h == 0) return "";
        double longest = Math.Max(w, h), scale = 1;
        if (longest > OcrEngine.MaxImageDimension) scale = OcrEngine.MaxImageDimension / longest;
        else if (longest < 640) scale = Math.Min(3, 640 / longest);

        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(w * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(h * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        var result = await engine.RecognizeAsync(bitmap);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
    }
}
