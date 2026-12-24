using System.IO.Compression;
using System.Text;

namespace Beacon.Tests.Common;

/// <summary>Builds small Word files for the extraction tests, well-formed or hostile, from the parts given.</summary>
internal static class WordFile
{
    public const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private const string Type = "application/vnd.openxmlformats-officedocument.wordprocessingml.";

    public static byte[] Of(string body, string? styles = null, string? numbering = null, string ns = W)
    {
        return Zip(
        [
            ("[Content_Types].xml", ContentTypes("document.main+xml")),
            .. Relationships(),
            ("word/document.xml", $"<w:document xmlns:w=\"{ns}\" xmlns:m=\"urn:m\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"><w:body>{body}</w:body></w:document>"),
            ("word/styles.xml", $"<w:styles xmlns:w=\"{ns}\">{styles}</w:styles>"),
            ("word/numbering.xml", $"<w:numbering xmlns:w=\"{ns}\">{numbering}</w:numbering>")
        ]);
    }

    public static string P(string text, string properties = "") => $"<w:p><w:pPr>{properties}</w:pPr><w:r><w:t>{text}</w:t></w:r></w:p>";

    public static string ContentTypes(string mainType, string extra = "")
    {
        return "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + $"<Override PartName=\"/word/document.xml\" ContentType=\"{(mainType.Contains('/') ? mainType : Type + mainType)}\"/>"
            + $"<Override PartName=\"/word/styles.xml\" ContentType=\"{Type}styles+xml\"/>"
            + $"<Override PartName=\"/word/numbering.xml\" ContentType=\"{Type}numbering+xml\"/>"
            + extra
            + "</Types>";
    }

    /// <summary>How a package names its parts: the document, then the document's styles and numbering.</summary>
    public static (string Name, string Content)[] Relationships(string styles = "styles.xml", string numbering = "numbering.xml", string document = "word/document.xml", string extra = "") =>
    [
        ("_rels/.rels", Relationships(Relationship("officeDocument", document))),
        ("word/_rels/document.xml.rels", Relationships(Relationship("styles", styles) + Relationship("numbering", numbering) + extra))
    ];

    public static string Relationship(string type, string target, string mode = "")
        => $"<Relationship Id=\"r{Guid.NewGuid():N}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}\" Target=\"{target}\"{mode}/>";

    public static string Relationships(string relationships)
        => $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{relationships}</Relationships>";

    public static byte[] Zip(IEnumerable<(string Name, string Content)> parts)
    {
        return Zip(parts.Select(x => (x.Name, (Action<Stream>)(y => y.Write(Encoding.UTF8.GetBytes(x.Content))))));
    }

    public static byte[] Zip(IEnumerable<(string Name, Action<Stream> Write)> parts)
    {
        using var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, write) in parts)
            {
                using var entry = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                write(entry);
            }
        }

        return file.ToArray();
    }
}
