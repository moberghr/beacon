using System.IO.Compression;
using System.Xml;
using Beacon.Core.Models;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// The parts of a Word document (<c>.docx</c>) Beacon reads: the body, the styles and the list numbering, found by their
/// content type. Relationships are never read, so no link, linked image, template or embedded file is ever followed. Every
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

    private const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.";

    private readonly ZipArchive _archive;
    private readonly Dictionary<string, string> _partsByType = new(StringComparer.OrdinalIgnoreCase);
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

            return package;
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    public XmlReader Body()
    {
        return Part("document.main+xml") ?? throw UploadedDocumentExtractor.Unreadable();
    }

    public XmlReader? Styles() => Part("styles+xml");

    public XmlReader? Numbering() => Part("numbering+xml");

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
                _partsByType.TryAdd(type, part.TrimStart('/'));
            }
        }
    }

    private XmlReader? Part(string type)
    {
        return _partsByType.TryGetValue(WordType + type, out var name) ? Open(name) : null;
    }

    private XmlReader? Open(string name)
    {
        var entry = _archive.Entries
            .Where(x => x.FullName.Equals(name, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        if (entry == null)
        {
            return null;
        }

        // Creating the reader already reads the part's first bytes.
        _unpackedBeforeNode = _unpacked;

        return XmlReader.Create(
            new BudgetedStream(entry.Open(), this),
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
