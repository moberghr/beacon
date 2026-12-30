using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// What a removed knowledge source leaves behind, and the row lock that keeps a removal and a write of its documents apart.
/// A removed source is archived and its credentials are replaced with <see cref="RemovedCredentials"/>; its documents are
/// archived with their text replaced (<see cref="RemovedTitle"/>, empty content) and their chunks and vectors deleted.
/// </summary>
internal static class KnowledgeSourceRemoval
{
    /// <summary>
    /// The credentials column of a removed source that had credentials. Not base64, so it never decrypts to
    /// credentials; the re-encryption run skips it.
    /// </summary>
    public const string RemovedCredentials = "(removed)";

    /// <summary>The title of a removed source's document, or of a deleted one (the column is required): its own title is wiped.</summary>
    public const string RemovedTitle = "(removed)";

    /// <summary>
    /// The start of a removed source's document paths; the document's id follows. It starts with a slash, which no pushed
    /// path may (<c>PushSourceInput.Path</c>): the removal rewrites every path in one statement, and PostgreSQL would refuse
    /// it when a path not rewritten yet already is another document's new one.
    /// </summary>
    public const string RemovedPathPrefix = "/removed/";

    /// <summary><see cref="RemovedPathPrefix"/> in the canonical path's form, so the wiped path is not kept there.</summary>
    public const string CanonicalRemovedPathPrefix = "/REMOVED/";

    /// <summary>
    /// Wipes the text of one deleted document of a source that stays: the same columns a removal of the source wipes, its
    /// path excepted, by which a later write of the document finds its row again.
    /// </summary>
    public static void WipeText(ProjectImportedDocument document)
    {
        document.Title = RemovedTitle;
        document.Content = string.Empty;
        document.ContentHash = string.Empty;
        document.ContentBytes = null;
        document.FrontmatterJson = null;
        document.SourceUrl = null;
    }

    /// <summary>
    /// Takes the rows of the live (not archived) knowledge sources in <paramref name="knowledgeSourceIds"/> — of
    /// <paramref name="projectId"/> when given — in the context's open transaction, by a no-op update that holds their locks
    /// until it ends, and answers how many it took. A removal takes its source's row first, and so does a write of the
    /// source's documents: whichever comes second waits, and then finds the source removed or its documents written.
    /// </summary>
    public static Task<int> TakeLiveAsync(
        BeaconContext context,
        IReadOnlyCollection<int> knowledgeSourceIds,
        int? projectId,
        CancellationToken cancellationToken)
    {
        var sources = context.ProjectKnowledgeSources
            .Where(x => knowledgeSourceIds.Contains(x.Id))
            .Where(x => x.ArchivedTime == null);
        if (projectId != null)
        {
            sources = sources.Where(x => x.ProjectId == projectId.Value);
        }

        return sources.ExecuteUpdateAsync(x => x.SetProperty(y => y.DisabledTime, y => y.DisabledTime), cancellationToken);
    }
}
