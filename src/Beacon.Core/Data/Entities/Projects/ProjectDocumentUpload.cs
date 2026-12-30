using Beacon.Core.Data.Entities.Base;

namespace Beacon.Core.Data.Entities.Projects;

/// <summary>
/// An uploaded file waiting to be read by its background task: at most one per upload source, deleted when the task ends.
/// It holds what the user uploaded, so it is encrypted, never returned by a route and never logged; a row whose task never
/// ran is deleted by the next upload to the source or by the nightly job.
/// </summary>
public class ProjectDocumentUpload : BaseEntity
{
    /// <summary>How every stored <see cref="Payload"/> starts; the rest is the output of the encryption service.</summary>
    public const string EncryptedPrefix = "enc:";

    public int KnowledgeSourceId { get; set; }

    /// <summary>
    /// The background task the file waits for, the only one that reads or deletes it; null between storing the file and
    /// recording its task. An id, not a key: whichever goes first, the other stays.
    /// </summary>
    public int? TaskId { get; set; }

    /// <summary>The file's name and bytes, encrypted (<see cref="EncryptedPrefix"/>); empty once the content expiry cleared it.</summary>
    public required string Payload { get; set; }

    public ProjectKnowledgeSource KnowledgeSource { get; set; } = null!;
}
