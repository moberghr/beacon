using System.Text;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>What an uploaded file holds once read: its title, its text as Markdown, and how many parts were left out.</summary>
internal sealed record ExtractedDocument(string Title, string Content, int LeftOut)
{
    public override string ToString() => $"{nameof(ExtractedDocument)} {{ {RedactedPrint.Mask} }}";
}

/// <summary>
/// Reads the text of an uploaded file, which is untrusted: a refusal is a <see cref="BeaconValidationException"/> with a
/// <see cref="DocumentUploadCodes"/> code and never quotes the file. A file is read whole or refused, never in part.
/// </summary>
internal static class UploadedDocumentExtractor
{
    internal const string UnreadableMessage = "The file cannot be read: it is damaged, or not what its name says.";

    internal const string PdfMessage = "PDF files are not supported yet: upload a Markdown or Word (.docx) file.";

    internal const string FileTypeMessage = "Only Markdown (.md, .markdown) and Word (.docx) files can be uploaded.";

    internal const string EncryptedMessage = "The file is password-protected or in the old .doc format: save it as a .docx without a password.";

    internal const string NoTextMessage = "The file holds no text to read.";

    private const string Untitled = "Untitled";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static ReadOnlySpan<byte> PdfMagic => "%PDF-"u8;

    // An OLE compound file: a password-protected .docx, or a .doc.
    private static ReadOnlySpan<byte> OleMagic => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private static ReadOnlySpan<byte> ZipMagic => "PK\u0003\u0004"u8;

    /// <summary>
    /// Refuses, before anything is stored, a file whose name or first bytes say it is of no supported type. It reads nothing
    /// else of the file.
    /// </summary>
    public static void RequireSupported(string fileName, ReadOnlySpan<byte> file)
    {
        if (HasExtension(fileName, ".pdf") || file.StartsWith(PdfMagic))
        {
            throw new BeaconValidationException(PdfMessage, DocumentUploadCodes.PdfNotSupported);
        }

        if (HasExtension(fileName, ".md") || HasExtension(fileName, ".markdown"))
        {
            return;
        }

        if (!IsWord(fileName))
        {
            throw new BeaconValidationException(FileTypeMessage, DocumentUploadCodes.FileTypeNotSupported);
        }

        if (file.StartsWith(OleMagic))
        {
            throw new BeaconValidationException(EncryptedMessage, DocumentUploadCodes.FileEncrypted);
        }

        if (!file.StartsWith(ZipMagic))
        {
            throw Unreadable();
        }
    }

    public static ExtractedDocument Extract(string fileName, byte[] file, int maxTextBytes, CancellationToken cancellationToken)
    {
        RequireSupported(fileName, file);

        var (title, content, leftOut) = IsWord(fileName)
            ? WordDocumentConverter.Convert(file, maxTextBytes, cancellationToken)
            : Markdown(fileName, file, maxTextBytes);
        if (Encoding.UTF8.GetByteCount(content) > maxTextBytes)
        {
            throw TextTooLarge(maxTextBytes);
        }

        return new ExtractedDocument(TitleOf(title, fileName), content, leftOut);
    }

    /// <summary>Whether text holds a letter or digit, also one outside the basic plane, which is two characters.</summary>
    internal static bool HasText(string text) => text.EnumerateRunes().Any(Rune.IsLetterOrDigit);

    internal static BeaconValidationException Unreadable()
    {
        return new BeaconValidationException(UnreadableMessage, DocumentUploadCodes.FileUnreadable);
    }

    internal static BeaconValidationException NoText()
    {
        return new BeaconValidationException(NoTextMessage, DocumentUploadCodes.NoText);
    }

    internal static BeaconValidationException TextTooLarge(int maxTextBytes)
    {
        return new BeaconValidationException(
            $"The file's text may be at most {maxTextBytes} bytes: split it into several files.",
            DocumentUploadCodes.TextTooLarge);
    }

    private static (string? Title, string Content, int LeftOut) Markdown(string fileName, byte[] file, int maxTextBytes)
    {
        if (file.Length > maxTextBytes)
        {
            throw TextTooLarge(maxTextBytes);
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(file);
        }
        catch (DecoderFallbackException)
        {
            throw Unreadable();
        }

        if (text.Contains('\0'))
        {
            throw Unreadable();
        }

        var parsed = HostDocumentParser.Parse(fileName, text);
        var content = parsed.Body.Trim();
        if (!HasText(content))
        {
            throw NoText();
        }

        return (parsed.Title, content, 0);
    }

    // The title is text of the file: one line, without control characters, cut at a whole character.
    private static string TitleOf(string? title, string fileName)
    {
        var cleaned = Clean(title);
        if (cleaned.Length == 0)
        {
            cleaned = Clean(Path.GetFileNameWithoutExtension(fileName));
        }

        return cleaned.Length == 0 ? Untitled : cleaned;
    }

    private static string Clean(string? text)
    {
        var line = new StringBuilder();
        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            if (line.Length + rune.Utf16SequenceLength > HostDocumentParser.MaxTitleLength)
            {
                break;
            }

            // A lone surrogate reads as the replacement character.
            line.Append(Rune.IsControl(rune) ? " " : rune.ToString());
        }

        return line.ToString().Trim();
    }

    private static bool IsWord(string fileName) => HasExtension(fileName, ".docx");

    private static bool HasExtension(string fileName, string extension) => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
