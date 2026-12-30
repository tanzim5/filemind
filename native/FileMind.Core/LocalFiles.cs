namespace FileMind.Core;

/// <summary>Files that are already on this PC are opened straight from the disk, not fetched through the engine.</summary>
public static class LocalFiles
{
    /// <summary>The file's address, safe for any name ("50% #1.jpg" included), or null when the path isn't a full one.</summary>
    public static Uri? UriOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return null;
        try
        {
            // Windows' picture loader reads the text the address was made from. A bare # or % would cut the name short, but
            // letters outside English have to stay as they are: it doesn't put escaped ones back together.
            var text = path.Replace("%", "%25").Replace("#", "%23").Replace('\\', '/');
            return new Uri(text.StartsWith("//", StringComparison.Ordinal) ? "file:" + text : "file:///" + text);
        }
        catch (UriFormatException) { return null; }
    }

    /// <summary>How many pixels wide to decode a picture so it is sharp in a space of this many real screen pixels; 0 means all of it.
    /// A 24-megapixel photo fitted to a window needs a tenth of its pixels, and decoding only those is what makes stepping quick.</summary>
    public static int DecodeWidth(int? width, int? height, double viewWidth, double viewHeight)
    {
        if (width is not > 0 || height is not > 0 || viewWidth < 1 || viewHeight < 1) return 0;
        var fit = Math.Min(viewWidth / width.Value, viewHeight / height.Value);
        if (fit >= 0.8) return 0;
        // A photo turned by its camera is stored lying on its side, so "width" can be either side: the longer one is always enough.
        return (int)Math.Ceiling(fit * Math.Max(width.Value, height.Value));
    }
}
