using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.McpGlossary;

/// <summary>
/// Creates an admin-managed business glossary term for a project (optionally scoped to a data source).
/// The project's glossary is indexed right after the save (<see cref="DocChunkReindex"/>, best effort: a failure leaves it
/// to the next Warp doc-chunk/glossary re-index and never fails the create) and the term's definition is injected into the
/// smart context when it is near a masked question (Tier-3 ⑪). Throws (§9.8) when the
/// term or definition is blank — a blank term produces a useless embedding. The creation is recorded in the security audit
/// (ids and a keyed digest of each text field, never the term's text; <see cref="CurationContentAudit"/>) in the same unit
/// of work.
/// </summary>
internal sealed class CreateGlossaryTermHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    ISecurityAuditRecorder securityAudit,
    ILogger<CreateGlossaryTermHandler> logger,
    IDocChunkIndexingService? docChunkIndexing = null)
    : IRequestHandler<CreateGlossaryTermCommand, CreateGlossaryTermResult>
{
    public async Task<CreateGlossaryTermResult> HandleAsync(CreateGlossaryTermCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Term))
        {
            throw new InvalidOperationException("Glossary term text is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Definition))
        {
            throw new InvalidOperationException("Glossary term definition is required.");
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        await ProjectDataSourceLinks.EnsureLinkedAsync(context, request.ProjectId, request.DataSourceId, cancellationToken);

        var term = new McpGlossaryTerm
        {
            ProjectId = request.ProjectId,
            DataSourceId = request.DataSourceId,
            Term = request.Term,
            Synonyms = request.Synonyms,
            Definition = request.Definition,
            TargetSchema = request.TargetSchema,
            TargetTable = request.TargetTable,
            TargetColumn = request.TargetColumn,
            MetricExpression = request.MetricExpression,
            IsActive = true
        };

        context.McpGlossaryTerms.Add(term);
        await securityAudit.SaveWithEventsAsync(
            context,
            () =>
            [
                new SecurityAuditEntry(SecurityAuditActions.GlossaryTermCreated)
                    .On(SecurityAuditResources.GlossaryTerm, term.Id)
                    .InProject(term.ProjectId)
                    .With(new SecurityAuditDetails()
                        .Add("dataSourceId", term.DataSourceId)
                        .AddCodes(CurationContentAudit.FieldsKey, CurationContentAudit.GlossaryFields))
                    .Digesting(CurationContentAudit.AfterKey, CurationContentAudit.Of(term))
            ],
            cancellationToken);

        await DocChunkReindex.AfterWriteAsync(docChunkIndexing, term.ProjectId, logger, cancellationToken);

        return new CreateGlossaryTermResult(term.Id);
    }
}

[ProjectScopeExempt("admin-gated curation (the glossary); the term's data source must be linked to its project", Policy = ProjectScopeExemptAttribute.AdminPolicy)]
public record CreateGlossaryTermCommand : IRequest<CreateGlossaryTermResult>
{
    public required int ProjectId { get; init; }
    public int? DataSourceId { get; init; }
    public required string Term { get; init; }
    public string? Synonyms { get; init; }
    public required string Definition { get; init; }
    public string? TargetSchema { get; init; }
    public string? TargetTable { get; init; }
    public string? TargetColumn { get; init; }
    public string? MetricExpression { get; init; }
}

public record CreateGlossaryTermResult(int Id);
