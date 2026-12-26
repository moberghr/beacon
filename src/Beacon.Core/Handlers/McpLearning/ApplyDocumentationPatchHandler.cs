using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Authorization;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services.Metadata;

namespace Beacon.Core.Handlers.McpLearning;

/// <summary>
/// Applies a proposed documentation patch. A section patch appends its content to the project's latest documentation
/// section of that title and marks the section curated (edited by the applying user, at the time of applying) unless its type can list discovered values (those are regenerated, never carried). A column or table patch replaces the data source's description, which every project linking
/// the source sees, so it applies only while the description still holds the content captured when the patch was
/// proposed (<see cref="McpDocumentationPatch.CurrentContent"/>, compared exactly; null and empty are different values, as
/// the proposal captured them): a description changed since, by hand or by another project's patch, refuses the patch
/// (409) and leaves it proposed. The description is written in one statement conditional on that content, and the
/// patch's status in one conditional on it still being proposed, in one transaction with the audit event, so an apply
/// racing another write changes nothing. The conditional statement compares under the database's collation; the exact
/// comparison is made on the content read just before it.
/// <para>
/// A patch the learning job proposed from a learned pattern (<see cref="McpDocumentationPatch.SourcePatternId"/>) is checked
/// against that pattern, read in the patch's own project just before the write: unless the pattern is approved (by a
/// person or by its replay) and its last replay did not fail (<see cref="McpLearnedPattern.LastReplayPassed"/> true or
/// never replayed), the patch is refused (409) and stays proposed. A pattern approved despite a failed replay is refused
/// too, until a later replay passes or its content changes. The check is a read before the write, not a lock: a decision
/// on the pattern made between the read and the write is not seen. A patch without a source pattern, or whose pattern is
/// gone, applies as before.
/// </para>
/// <para>
/// A column or table description applied is recorded as a <see cref="McpDescriptionItem"/> under the catalog's own names
/// (an empty column name for the table): generated when the description generator proposed the patch
/// (<see cref="McpDocumentationPatch.GeneratedByModel"/>), curated otherwise, with the applying user, the time, the patch and
/// the table's structure (<see cref="DescriptionStructureHash"/>), and current (not stale). It is written after the patch's
/// status, in the same transaction: a description written again replaces its record, and a refused apply writes none.
/// </para>
/// </summary>
internal sealed class ApplyDocumentationPatchHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    ISecurityAuditRecorder securityAudit,
    ICatalogSnapshotCache? catalogSnapshots = null)
    : IRequestHandler<ApplyDocumentationPatchCommand, Unit>
{
    internal const string TargetChangedMessage =
        "The target changed since the patch was proposed: reject the patch and let it be proposed again.";

    internal const string SourcePatternFailedMessage =
        "The learned pattern this patch was proposed from failed its replay, was rejected or is no longer approved: reject the patch.";

    public async Task<Unit> HandleAsync(ApplyDocumentationPatchCommand request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var patch = await context.McpDocumentationPatches.FindAsync([request.PatchId], cancellationToken)
            ?? throw new InvalidOperationException($"Patch {request.PatchId} not found");

        if (patch.Status != McpDocPatchStatus.Proposed)
            throw new InvalidOperationException($"Patch {request.PatchId} is already {patch.Status}");

        if (patch.SourcePatternId is { } sourcePatternId)
        {
            // The pattern is read in the patch's own project only (§1.12): an id from elsewhere counts as gone.
            var sourcePattern = await context.McpLearnedPatterns
                .Where(x => x.Id == sourcePatternId)
                .Where(x => x.ProjectId == patch.ProjectId)
                .Select(x =>
                    new
                    {
                        x.Status,
                        x.LastReplayPassed
                    })
                .FirstOrDefaultAsync(cancellationToken);
            var usable = sourcePattern is { Status: McpPatternStatus.Approved or McpPatternStatus.AutoApproved }
                && sourcePattern.LastReplayPassed != false;
            if (sourcePattern != null && !usable)
            {
                throw new BeaconConflictException(SourcePatternFailedMessage);
            }
        }

        if (patch.TargetType == McpDocPatchTarget.DocumentationSection)
        {
            await ApplyToSectionAsync(context, patch, request, cancellationToken);

            return Unit.Value;
        }

        // A target that can't be located leaves the patch in Proposed, so it stays retryable rather than silently
        // marking it Applied.
        var target = patch.TargetType switch
        {
            McpDocPatchTarget.ColumnDescription => await FindColumnAsync(context, patch, cancellationToken),
            McpDocPatchTarget.TableDescription => await FindTableAsync(context, patch, cancellationToken),
            _ => null
        } ?? throw TargetNotFound(patch);

        if (!string.Equals(target.Content, patch.CurrentContent, StringComparison.Ordinal))
        {
            throw new BeaconConflictException(TargetChangedMessage);
        }

        var appliedAt = DateTime.UtcNow;
        var written = await SaveAppliedAsync(
            context,
            async () =>
            {
                var changed = await WriteDescriptionAsync(context, patch, target.Id, cancellationToken);
                if (changed == 0)
                {
                    return 0;
                }

                var decided = await context.McpDocumentationPatches
                    .Where(x => x.Id == patch.Id)
                    .Where(x => x.Status == McpDocPatchStatus.Proposed)
                    .ExecuteUpdateAsync(
                        x => x
                            .SetProperty(y => y.Status, McpDocPatchStatus.Applied)
                            .SetProperty(y => y.AppliedByUserId, request.AppliedByUserId)
                            .SetProperty(y => y.AppliedAt, appliedAt),
                        cancellationToken);
                if (decided == 0)
                {
                    // Decided by someone else meanwhile: the description written above rolls back with the transaction.
                    throw new BeaconConflictException($"Patch {request.PatchId} was decided meanwhile.");
                }

                await WriteDescriptionItemAsync(context, patch, target, request.AppliedByUserId, appliedAt, cancellationToken);

                return changed;
            },
            patch,
            cancellationToken);
        if (written == 0)
        {
            throw new BeaconConflictException(TargetChangedMessage);
        }

        // The description is part of the stored catalog the ask path reads.
        catalogSnapshots?.Invalidate(patch.DataSourceId);

        return Unit.Value;
    }

    // Runs the apply and saves it with its event. An item the apply added is inserted by that save (a retried attempt clears
    // the tracker and runs the apply again, so it is added once); another apply that recorded the same description between
    // the item's update and this insert breaks the item's unique index, and the whole apply rolls back as when the
    // description changed under it. The only other unique key that save writes is the event's random EventGuid.
    private async Task<int> SaveAppliedAsync(BeaconContext context, Func<Task<int>> apply, McpDocumentationPatch patch, CancellationToken ct)
    {
        try
        {
            return await securityAudit.SaveWithEventsAsync(
                context,
                apply,
                changed => changed == 0
                    ? []
                    : [DocumentationPatchAudit.Decided(SecurityAuditActions.DocumentationPatchApplied, patch)],
                ct);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex) && ex.Entries.Any(x => x.Entity is McpDescriptionItem))
        {
            throw new BeaconConflictException(TargetChangedMessage, ex);
        }
    }

    private async Task ApplyToSectionAsync(BeaconContext context, McpDocumentationPatch patch, ApplyDocumentationPatchCommand request, CancellationToken ct)
    {
        var section = await FindDocumentationSectionAsync(context, patch, ct) ?? throw TargetNotFound(patch);

        patch.Status = McpDocPatchStatus.Applied;
        patch.AppliedByUserId = request.AppliedByUserId;
        patch.AppliedAt = DateTime.UtcNow;

        // A curator's decision changes the section like an edit by hand: it is curated from now on (regeneration keeps it).
        // A section whose text can list discovered column values is not marked: the appended text lasts until the next
        // regeneration, which then rebuilds the section under the row-data lock instead of copying it forward.
        section.Content += "\n\n" + patch.ProposedContent;
        if (!section.SectionType.ListsValues())
        {
            section.EditedByUserId = request.AppliedByUserId;
            section.EditedTime = patch.AppliedAt;
        }

        await securityAudit.StageAsync(context, DocumentationPatchAudit.Decided(SecurityAuditActions.DocumentationPatchApplied, patch), ct);
        await context.SaveChangesAsync(ct);
    }

    private static InvalidOperationException TargetNotFound(McpDocumentationPatch patch)
    {
        return new InvalidOperationException(
            $"Patch {patch.Id} target '{patch.TargetIdentifier}' was not found; patch remains retryable");
    }

    private static async Task<DescriptionTarget?> FindColumnAsync(BeaconContext context, McpDocumentationPatch patch, CancellationToken ct)
    {
        // TargetIdentifier format: "schema.table.column"
        var parts = patch.TargetIdentifier.Split('.');
        if (parts.Length < 3)
        {
            return null;
        }

        var schema = parts[0];
        var table = parts[1];
        var column = string.Join('.', parts.Skip(2));

        return await context.ColumnMetadata
            .Where(x => x.DatabaseMetadata.DataSourceId == patch.DataSourceId)
            .Where(x => x.DatabaseMetadata.SchemaName == schema)
            .Where(x => x.DatabaseMetadata.TableName == table)
            .Where(x => x.ColumnName == column)
            .Select(x =>
                new DescriptionTarget(
                    x.Id,
                    x.Description,
                    x.DatabaseMetadataId,
                    x.DatabaseMetadata.SchemaName,
                    x.DatabaseMetadata.TableName,
                    x.ColumnName))
            .FirstOrDefaultAsync(ct);
    }

    private static async Task<DescriptionTarget?> FindTableAsync(BeaconContext context, McpDocumentationPatch patch, CancellationToken ct)
    {
        // TargetIdentifier format: "schema.table"
        var parts = patch.TargetIdentifier.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        var schema = parts[0];
        var table = parts[1];

        return await context.DatabaseMetadata
            .Where(x => x.DataSourceId == patch.DataSourceId)
            .Where(x => x.SchemaName == schema)
            .Where(x => x.TableName == table)
            .Select(x =>
                new DescriptionTarget(
                    x.Id,
                    x.TableDescription,
                    x.Id,
                    x.SchemaName,
                    x.TableName,
                    string.Empty))
            .FirstOrDefaultAsync(ct);
    }

    // Writes the proposed description only while the target still holds the content captured at proposal.
    private static Task<int> WriteDescriptionAsync(BeaconContext context, McpDocumentationPatch patch, int targetId, CancellationToken ct)
    {
        var captured = patch.CurrentContent;
        var proposed = patch.ProposedContent;

        return patch.TargetType == McpDocPatchTarget.ColumnDescription
            ? context.ColumnMetadata
                .Where(x => x.Id == targetId)
                .Where(x => x.Description == captured)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Description, proposed), ct)
            : context.DatabaseMetadata
                .Where(x => x.Id == targetId)
                .Where(x => x.TableDescription == captured)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.TableDescription, proposed), ct);
    }

    // Records the description just written under the catalog's names: an existing record is replaced (and current again),
    // else one is added. The structure is read inside the apply's transaction, after its writes.
    private static async Task WriteDescriptionItemAsync(
        BeaconContext context,
        McpDocumentationPatch patch,
        DescriptionTarget target,
        int? writtenByUserId,
        DateTime writtenAt,
        CancellationToken ct)
    {
        var columns = await context.ColumnMetadata
            .Where(x => x.DatabaseMetadataId == target.TableId)
            .Select(x =>
                new
                {
                    x.ColumnName,
                    x.DataType,
                    x.OrdinalPosition
                })
            .ToListAsync(ct);
        var structureHash = DescriptionStructureHash.Of(columns.Select(x => (x.ColumnName, x.DataType, x.OrdinalPosition)));
        var source = patch.GeneratedByModel == null ? McpDescriptionSource.Curated : McpDescriptionSource.Generated;
        var model = patch.GeneratedByModel;
        int? patchId = patch.Id;
        var dataSourceId = patch.DataSourceId;
        var schemaName = target.SchemaName;
        var tableName = target.TableName;
        var columnName = target.ColumnName;

        var replaced = await context.McpDescriptionItems
            .Where(x => x.DataSourceId == dataSourceId)
            .Where(x => x.SchemaName == schemaName)
            .Where(x => x.TableName == tableName)
            .Where(x => x.ColumnName == columnName)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.Source, source)
                    .SetProperty(y => y.WrittenAt, writtenAt)
                    .SetProperty(y => y.WrittenByUserId, writtenByUserId)
                    .SetProperty(y => y.GeneratedByModel, model)
                    .SetProperty(y => y.SourcePatchId, patchId)
                    .SetProperty(y => y.StructureHash, structureHash)
                    .SetProperty(y => y.StaleSince, (DateTime?)null),
                ct);
        if (replaced > 0)
        {
            return;
        }

        // Inserted by the apply's one save, with its event (SaveAppliedAsync).
        context.McpDescriptionItems.Add(new McpDescriptionItem
        {
            DataSourceId = dataSourceId,
            SchemaName = schemaName,
            TableName = tableName,
            ColumnName = columnName,
            Source = source,
            WrittenAt = writtenAt,
            WrittenByUserId = writtenByUserId,
            GeneratedByModel = model,
            SourcePatchId = patchId,
            StructureHash = structureHash
        });
    }

    private static async Task<ProjectDocumentationSection?> FindDocumentationSectionAsync(BeaconContext context, McpDocumentationPatch patch, CancellationToken ct)
    {
        // TargetIdentifier format: "ProjectDocumentation:{docId}:SectionType:{sectionType}"
        // Or simpler: find the latest doc section of the given type for this project
        var latestDoc = await context.ProjectDocumentations
            .Where(d => d.ProjectId == patch.ProjectId)
            .OrderByDescending(d => d.GeneratedAt)
            .FirstOrDefaultAsync(ct);

        if (latestDoc == null)
        {
            return null;
        }

        return await context.ProjectDocumentationSections
            .FirstOrDefaultAsync(s =>
                s.ProjectDocumentationId == latestDoc.Id &&
                s.Title == patch.TargetIdentifier, ct);
    }

    // The description's row and content, the table it belongs to, and the catalog's names (an empty column name: the table).
    private sealed record DescriptionTarget(int Id, string? Content, int TableId, string SchemaName, string TableName, string ColumnName);
}

public record ApplyDocumentationPatchCommand : IRequest<Unit>, IProjectAuthorizedRequest
{
    public required int PatchId { get; init; }
    [ProjectScopeExempt("the caller, set by the endpoint; not a project resource")]
    public int? AppliedByUserId { get; init; }

    // A patch to a documentation section: Curate in the patch's project. A patch to a column or table description: Write in
    // the patch's project and Curate in every live project linking its data source, or a DataSourceAdmin.
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        ProjectCheck.CurateShared(ProjectResource.DocumentationPatch(PatchId))
    ];
}
