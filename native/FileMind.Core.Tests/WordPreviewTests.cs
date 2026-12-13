using System.IO.Compression;
using FileMind.Core;
using Xunit;

public class WordPreviewTests
{
    [Fact]
    public async Task KeepsBengaliAcrossRunsAndBoundsPreview()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
                writer.Write("<p><r><t>Hello </t></r><r><t>বাংলা</t></r></p>");
            Assert.Equal("Hello বাংলা", await WordPreview.ReadAsync(path, 100));
            Assert.Equal("Hel…", await WordPreview.ReadAsync(path, 3));
        }
        finally { File.Delete(path); }
    }
}
