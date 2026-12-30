using System.Xml;
using System.Xml.Linq;

namespace FileMind.Core;

public sealed record Sidecar(int Rating, string[] Keywords)
{
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace X = "adobe:ns:meta/";

    public static Sidecar Parse(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4194304 });
        var doc = XDocument.Load(reader);
        if (!doc.Descendants(Rdf + "RDF").Any()) throw new InvalidDataException("No XMP metadata found.");
        var raw = doc.Descendants().Attributes(Xmp + "Rating").FirstOrDefault()?.Value ??
                  doc.Descendants(Xmp + "Rating").FirstOrDefault()?.Value ?? "0";
        if (!int.TryParse(raw, out var rating) || rating is < -1 or > 5) throw new InvalidDataException("Unsupported rating.");
        var tags = doc.Descendants(Dc + "subject").Descendants(Rdf + "li")
            .Select(t => t.Value.Trim()).Where(t => t.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(rating, tags);
    }

    public string Xml()
    {
        if (Rating is < -1 or > 5) throw new InvalidDataException("Unsupported rating.");
        var fields = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""),
            new XAttribute(XNamespace.Xmlns + "xmp", Xmp), new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XAttribute(Xmp + "Rating", Rating),
            new XElement(Dc + "subject", new XElement(Rdf + "Bag",
                Keywords.Distinct(StringComparer.OrdinalIgnoreCase).Select(t => new XElement(Rdf + "li", t)))));
        return new XElement(X + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", X),
            new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf), fields)).ToString();
    }
}
