using System.IO.Compression;
using System.Xml;
using Beacon.Core.Models;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// The parts of a Word document (<c>.docx</c>) Beacon reads: the body, the styles and the list numbering. They are found as
/// Word finds them, by the relationships of the package and of the document: a content type alone also fits the parts of a
/// glossary, whose styles are not the document's. Only relationships of these three types are followed, and only to a part of
/// the file, so no link, linked image, template or embedded file ever is. A file that leaves in doubt which part is meant is
/// refused, since the styles say which text is hidden, and so is one with a part that is not what it is named for. Every
/// byte unpacked counts against one budget as it is read (a size the archive declares is not trusted), and the XML is read
/// forward only, without a DTD or a resolver, with a bound on its nesting and on one node's size.
/// </summary>
internal sealed class WordDocumentPackage : IDisposable
{
    internal const int MaxEntries = 2_000;

    internal const long MaxUnpackedBytes = 50L * 1024 * 1024;

    internal const long MaxNodeBytes = 4L * 1024 * 1024;

    internal const int MaxDepth = 200;

    internal const string MacroMessage = "The file holds macros: save it as a plain .docx.";

    internal const string UnpackedMessage = "The Word document is too large or too deeply nested once unpacked.";

    // The first bytes of an entry's header in the archive's directory.
    private static ReadOnlySpan<byte> EntryMagic => "PK\u0001\u0002"u8;

    private const string ContentTypesPart = "[Content_Types].xml";

    private const string BodyType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";

    private const string TransitionalRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    private const string StrictRelationships = "http://purl.oclc.org/ooxml/officeDocument/relationships/";

    // Any host will do: it only shows whether a target leaves the file.
    private static readonly Uri PackageRoot = new("http://package/");

    private readonly ZipArchive _archive;
    private readonly Dictionary<string, string> _typesByPart = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _typesByExtension = new(StringComparer.OrdinalIgnoreCase);
    private string? _body;
    private string? _styles;
    private string? _numbering;
    private long _unpacked;
    private long _unpackedBeforeNode;

    private WordDocumentPackage(ZipArchive archive)
    {
        _archive = archive;
    }

    public static WordDocumentPackage Open(byte[] file, CancellationToken cancellationToken)
    {
        // Counted in the bytes, not in the archive: opening it builds an object for every header, whatever count it declares.
        if (file.AsSpan().Count(EntryMagic) > MaxEntries)
        {
            throw TooLarge();
        }

        var package = new WordDocumentPackage(new ZipArchive(new MemoryStream(file, writable: false), ZipArchiveMode.Read));
        try
        {
            package.ReadContentTypes(cancellationToken);
            package.FindParts(cancellationToken);

            return package;
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    public XmlReader Body(CancellationToken cancellationToken)
    {
        return Part(_body, "document", cancellationToken) ?? throw UploadedDocumentExtractor.Unreadable();
    }

    /// <summary>The document's own styles; null when it names none.</summary>
    public XmlReader? Styles(CancellationToken cancellationToken) => Part(_styles, "styles", cancellationToken);

    public XmlReader? Numbering(CancellationToken cancellationToken) => Part(_numbering, "numbering", cancellationToken);

    /// <summary>Moves to the next node, within the bounds; false at the end of the part. Every read goes through it.</summary>
    public bool Read(XmlReader reader, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _unpackedBeforeNode = _unpacked;
        if (!reader.Read())
        {
            return false;
        }

        if (reader.Depth > MaxDepth)
        {
            throw TooLarge();
        }

        return true;
    }

    /// <summary>Moves past the element the reader is on, with everything in it, within the same bounds.</summary>
    public void Skip(XmlReader reader, CancellationToken cancellationToken)
    {
        var depth = reader.Depth;
        if (!reader.IsEmptyElement)
        {
            while (Read(reader, cancellationToken) && reader.Depth > depth)
            {
            }
        }

        Read(reader, cancellationToken);
    }

    public void Dispose() => _archive.Dispose();

    private void ReadContentTypes(CancellationToken cancellationToken)
    {
        if (_archive.Entries.Any(x => x.Name.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase)))
        {
            throw Macros();
        }

        using var reader = Open(ContentTypesPart) ?? throw UploadedDocumentExtractor.Unreadable();
        while (Read(reader, cancellationToken))
        {
            if (reader.NodeType != XmlNodeType.Element || reader.GetAttribute("ContentType") is not { } type)
            {
                continue;
            }

            if (type.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) || type.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
            {
                throw Macros();
            }

            if (reader.GetAttribute("PartName") is { } part)
            {
                var name = NameOf(part.TrimStart('/'));
                if (!_typesByPart.TryAdd(name, type) && !type.Equals(_typesByPart[name], StringComparison.OrdinalIgnoreCase))
                {
                    throw UploadedDocumentExtractor.Unreadable();
                }
            }

            // For the parts not named themselves: some programs give the document's own type only so.
            if (reader.GetAttribute("Extension") is { } extension)
            {
                _typesByExtension.TryAdd($".{extension}", type);
            }
        }
    }

    private void FindParts(CancellationToken cancellationToken)
    {
        _body = Related(string.Empty, ["officeDocument"], cancellationToken).GetValueOrDefault("officeDocument");
        if (_body == null || !BodyType.Equals(ContentTypeOf(_body), StringComparison.OrdinalIgnoreCase))
        {
            throw UploadedDocumentExtractor.Unreadable();
        }

        var related = Related(_body, ["styles", "numbering"], cancellationToken);
        _styles = related.GetValueOrDefault("styles");
        _numbering = related.GetValueOrDefault("numbering");
    }

    private string? ContentTypeOf(string part)
        => _typesByPart.GetValueOrDefault(NameOf(part)) ?? _typesByExtension.GetValueOrDefault(Path.GetExtension(part));

    // The one name of a part, which can be written with any of its characters percent-encoded: in a relationship, a content
    // type or the archive. An encoded separator is none, so a name with one stays as it is written.
    private static string NameOf(string written) => HidesSeparator(written) ? written : Uri.UnescapeDataString(written);

    private static bool HidesSeparator(string written)
    {
        ReadOnlySpan<char> separators = ['/', '\\', '\0'];

        return Uri.UnescapeDataString(written).AsSpan().CountAny(separators) != written.AsSpan().CountAny(separators);
    }

    // The parts that a part (the package itself for an empty name) names by a relationship of one of the types.
    private Dictionary<string, string> Related(string part, string[] types, CancellationToken cancellationToken)
    {
        var related = new Dictionary<string, string>(StringComparer.Ordinal);
        var name = part.LastIndexOf('/') + 1;
        using var reader = Open($"{part[..name]}_rels/{part[name..]}.rels");
        while (reader != null && Read(reader, cancellationToken))
        {
            if (reader.NodeType != XmlNodeType.Element
                || reader.LocalName != "Relationship"
                || TypeOf(reader.GetAttribute("Type")) is not { } type
                || !types.Contains(type, StringComparer.Ordinal))
            {
                continue;
            }

            if (reader.GetAttribute("TargetMode") is not (null or "Internal")
                || !Uri.TryCreate(new Uri(PackageRoot, part), reader.GetAttribute("Target"), out var target)
                || target.GetLeftPart(UriPartial.Authority) != PackageRoot.GetLeftPart(UriPartial.Authority)
                || HidesSeparator(target.AbsolutePath)
                || !related.TryAdd(type, target.AbsolutePath.TrimStart('/')))
            {
                throw UploadedDocumentExtractor.Unreadable();
            }
        }

        return related;
    }

    private static string? TypeOf(string? relationship)
    {
        return new[] { TransitionalRelationships, StrictRelationships }
            .Where(x => relationship?.StartsWith(x, StringComparison.Ordinal) == true)
            .Select(x => relationship![x.Length..])
            .FirstOrDefault();
    }

    // On its first element, which says what the part is: its content type and the relationship only say what it is meant to be.
    private XmlReader? Part(string? name, string root, CancellationToken cancellationToken)
    {
        if (name == null)
        {
            return null;
        }

        var reader = Open(name) ?? throw UploadedDocumentExtractor.Unreadable();
        try
        {
            while (Read(reader, cancellationToken) && reader.NodeType != XmlNodeType.Element)
            {
            }

            return reader.LocalName == root && WordDocumentConverter.IsWord(reader) ? reader : throw UploadedDocumentExtractor.Unreadable();
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private XmlReader? Open(string name)
    {
        var part = NameOf(name);
        var entries = _archive.Entries
            .Where(x => NameOf(x.FullName).Equals(part, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        if (entries.Count == 0)
        {
            return null;
        }

        // Another reader may take the other one.
        if (entries.Count > 1)
        {
            throw UploadedDocumentExtractor.Unreadable();
        }

        // Creating the reader already reads the part's first bytes.
        _unpackedBeforeNode = _unpacked;

        return XmlReader.Create(
            new BudgetedStream(entries[0].Open(), this),
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CloseInput = true,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            });
    }

    private void Count(int bytes)
    {
        _unpacked += bytes;
        if (_unpacked > MaxUnpackedBytes || _unpacked - _unpackedBeforeNode > MaxNodeBytes)
        {
            throw TooLarge();
        }
    }

    private static BeaconValidationException TooLarge()
    {
        return new BeaconValidationException(UnpackedMessage, DocumentUploadCodes.UnpackedTooLarge);
    }

    private static BeaconValidationException Macros()
    {
        return new BeaconValidationException(MacroMessage, DocumentUploadCodes.FileHasMacros);
    }

    // Counts what is really unpacked, whichever part it comes from.
    private sealed class BudgetedStream(Stream inner, WordDocumentPackage package) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            package.Count(read);

            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
