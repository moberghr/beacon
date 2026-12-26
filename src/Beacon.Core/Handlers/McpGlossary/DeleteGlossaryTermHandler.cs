using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Authorization;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.McpGlossary;

/// <summary>
/// Removes a glossary term via SOFT deactivation — sets <c>IsActive = false</c> rather than hard-deleting
/// the row. This matches glossary semantics: a deactivated definition drops out of retrieval/injection
/// (the smart-context block loads active terms only) and its embedding is pruned on the next re-index,
/// while the governed history of the definition is preserved. Throws (§9.8) when the term does not exist. Recorded in the
/// security audit, with a keyed digest of each text field it retired (<see cref="CurationContentAudit"/>), in the same save.
/// </summary>
internal sealed class DeleteGlossaryTermHandler(IDbContextFactory<BeaconContext> contextFactory, ISecurityAuditRecorder securityAudit)
    : IRequestHandler<DeleteGlossaryTermCommand, Unit>
{
    public async Task<Unit> HandleAsync(DeleteGlossaryTermCommand request, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var term = await context.McpGlossaryTerms
            .Where(x => x.Id == request.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Glossary term {request.Id} not found.");

        term.IsActive = false;

        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.GlossaryTermDeleted)
                .On(SecurityAuditResources.GlossaryTerm, term.Id)
                .InProject(term.ProjectId)
                .With(new SecurityAuditDetails().AddCodes(CurationContentAudit.FieldsKey, CurationContentAudit.GlossaryFields))
                .Digesting(CurationContentAudit.BeforeKey, CurationContentAudit.Of(term)),
            cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }
}

[ProjectScopeExempt("admin-gated curation (the glossary)", Policy = ProjectScopeExemptAttribute.AdminPolicy)]
public record DeleteGlossaryTermCommand(int Id) : IRequest<Unit>;
