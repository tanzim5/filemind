using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

namespace FileMind;

/// <summary>One line of text found in a picture, with where it sits as a fraction of the picture
/// (0–1 from the top left), so it can be drawn over the picture at any size or zoom.</summary>
public sealed record TextLine(string Text, double X, double Y, double W, double H);

/// <summary>Everything read from one picture.</summary>
public sealed record TextScan(string Text, IReadOnlyList<TextLine> Lines)
{
    public static readonly TextScan Empty = new("", []);
    public bool Any => Lines.Count > 0;
}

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

    public const string NoLanguage =
        "Windows has no text recognition language installed. Add one under Settings › Time & language › Language & region.";

    /// <summary>The text in <paramref name="file"/>, line by line, in the order it is laid out.</summary>
    public static async Task<TextScan> ReadAsync(StorageFile file)
    {
        var engine = Engine ?? throw new InvalidOperationException(NoLanguage);
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);

        // Windows refuses anything past MaxImageDimension, and reads small text poorly, so bring the
        // longest side into a range it is happy with. The decoder does the scaling itself.
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        if (w == 0 || h == 0) return TextScan.Empty;
        double longest = Math.Max(w, h), scale = 1;
        if (longest > OcrEngine.MaxImageDimension) scale = OcrEngine.MaxImageDimension / longest;
        else if (longest < 640) scale = Math.Min(3, 640 / longest);

        double sw = Math.Max(1, Math.Round(w * scale)), sh = Math.Max(1, Math.Round(h * scale));
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)sw,
            ScaledHeight = (uint)sh,
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        // An EXIF quarter-turn swaps the decoded picture's sides, and the boxes are in the decoded picture.
        double pw = bitmap.PixelWidth, ph = bitmap.PixelHeight;
        var result = await engine.RecognizeAsync(bitmap);
        var lines = new List<TextLine>();
        foreach (var line in result.Lines)
        {
            var words = line.Words;
            if (words.Count == 0) continue;
            double x1 = words.Min(v => v.BoundingRect.Left), y1 = words.Min(v => v.BoundingRect.Top);
            double x2 = words.Max(v => v.BoundingRect.Right), y2 = words.Max(v => v.BoundingRect.Bottom);
            lines.Add(new TextLine(line.Text, x1 / pw, y1 / ph, (x2 - x1) / pw, (y2 - y1) / ph));
        }
        return new TextScan(string.Join(Environment.NewLine, lines.Select(l => l.Text)).Trim(), lines);
    }
}
