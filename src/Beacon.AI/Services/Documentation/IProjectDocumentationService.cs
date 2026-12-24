using Beacon.Core.Data.Entities.Projects;

namespace Beacon.AI.Services.Documentation;

public interface IProjectDocumentationService
{
    Task<ProjectDocumentation> GenerateDocumentationAsync(
        int projectId, int userId, CancellationToken ct = default);

    Task<string> ExportToMarkdownAsync(int documentationId, CancellationToken ct = default);

    Task<string> ExportToHtmlAsync(int documentationId, CancellationToken ct = default);

    Task<string?> ExportLatestToMarkdownAsync(int projectId, CancellationToken ct = default);

    /// <summary>
    /// The latest documentation of <paramref name="projectId"/> as markdown without the sections whose type is in
    /// <paramref name="leaveOut"/>. A caller that leaves sections out also gets none of a type this version does not know,
    /// which it could not name. The learned patterns stay in, and their text and example SQL can hold values read from the
    /// data, so this is not an export for the row-data lock (<c>Beacon:Mcp:ForbidRowDataToLlm</c>): code that builds an LLM
    /// prompt calls <see cref="ExportLatestWithoutListedValuesAsync"/> under it.
    /// </summary>
    Task<string?> ExportLatestToMarkdownAsync(int projectId, IReadOnlyCollection<ProjectDocSectionType> leaveOut, CancellationToken ct = default);

    /// <summary>
    /// The latest documentation of <paramref name="projectId"/> as markdown, with only the sections whose type is known to
    /// hold no values read from the data (<see cref="ProjectDocSectionTypes.NotListingValues"/>), and without the learned
    /// patterns the other exports append, whose text and example SQL can hold such values; null when there is none.
    /// Under the row-data lock (<c>Beacon:Mcp:ForbidRowDataToLlm</c>) a knowledge answer sends this export, and no other, to the
    /// LLM provider. The default returns null: an implementation that does not say which sections are safe gives none. A
    /// decorator forwards this member, or it gives none either.
    /// </summary>
    Task<string?> ExportLatestWithoutListedValuesAsync(int projectId, CancellationToken ct = default)
    {
        return Task.FromResult<string?>(null);
    }
}
