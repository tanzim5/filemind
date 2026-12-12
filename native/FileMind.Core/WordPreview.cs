using System.IO.Compression;
using System.Text;
using System.Xml;

namespace FileMind.Core;

public static class WordPreview
{
    private static readonly SemaphoreSlim Slots = new(2);
    public static async Task<string> ReadAsync(string path, int limit, CancellationToken ct = default)
    {
        await Slots.WaitAsync(ct).ConfigureAwait(false);
        try { return await Task.Run(() => Read(path, limit, ct), ct).ConfigureAwait(false); }
        finally { Slots.Release(); }
    }

    private static string Read(string path, int limit, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(path);
        var part = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException();
        using var stream = part.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 16_000_000, XmlResolver = null
        });
        var result = new StringBuilder();
        var inText = false;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element)
            {
                inText = reader.LocalName == "t" && !reader.IsEmptyElement;
                if (reader.LocalName == "tab") result.Append('\t');
                if (reader.LocalName == "br") result.AppendLine();
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "p") result.AppendLine();
                inText = false;
            }
            else if (inText && reader.HasValue)
                result.Append(reader.Value, 0, Math.Min(reader.Value.Length, limit - result.Length));
            if (result.Length >= limit) return result.ToString().TrimEnd() + "…";
        }
        return result.ToString().Trim();
    }
}
