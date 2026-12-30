namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Why an uploaded file was refused: the <c>code</c> of the 400 answer, or the failure code of the upload's background
/// task. Codes only, never a file name or text (§1.11).
/// </summary>
public static class DocumentUploadCodes
{
    /// <summary>A PDF: not read yet.</summary>
    public const string PdfNotSupported = "pdf_not_supported";

    /// <summary>Neither Markdown nor a Word document (<c>.docx</c>).</summary>
    public const string FileTypeNotSupported = "file_type_not_supported";

    public const string FileTooLarge = "file_too_large";

    /// <summary>The file is not what its name says, or is damaged.</summary>
    public const string FileUnreadable = "file_unreadable";

    /// <summary>A password-protected Word document, or one in the old <c>.doc</c> format (both are the same container).</summary>
    public const string FileEncrypted = "file_encrypted";

    public const string FileHasMacros = "file_has_macros";

    /// <summary>Nothing readable was left once the text was extracted.</summary>
    public const string NoText = "no_text";

    /// <summary>The Word document unpacks to more than Beacon reads, holds too many parts or nests too deep.</summary>
    public const string UnpackedTooLarge = "unpacked_too_large";

    public const string TextTooLarge = "text_too_large";

    public const string TooManyChunks = "too_many_chunks";

    /// <summary>The text's search chunks are too large together: they overlap heavily.</summary>
    public const string ChunksTooLarge = "chunks_too_large";

    /// <summary>The source holds its most documents or bytes already.</summary>
    public const string SourceFull = "source_full";

    /// <summary>The source holds a document with this file name, and the upload did not ask to replace it.</summary>
    public const string DocumentExists = "document_exists";

    /// <summary>
    /// The database takes the file name for that of another document of the source, deleted ones included, though they
    /// differ (SQL Server ignores more than case): replacing would not help, only another name does.
    /// </summary>
    public const string FileNameConflict = "file_name_conflict";

    /// <summary>The source was disabled or removed, or uploads were switched off, before the file was read.</summary>
    public const string SourceUnavailable = "source_unavailable";

    /// <summary>The source's audience is no longer the one the uploader confirmed.</summary>
    public const string AudienceChanged = "audience_changed";

    /// <summary>Reading the file took too long.</summary>
    public const string ExtractionTimeout = "extraction_timeout";
}
