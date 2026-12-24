using Microsoft.Extensions.Logging;
using Beacon.Core.Authorization;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.HostDocs;

/// <summary>
/// Marks a request that serves imported documents through <see cref="IDocumentAudienceResolver"/> and nothing else. A caller
/// whose highest audience is narrower than the project may send no other request.
/// </summary>
internal interface IServesImportedDocuments;

/// <summary>
/// Refuses a caller that is served imported documents only anything else: logged and recorded in the security audit trail,
/// by ids and codes only.
/// </summary>
internal sealed class DocumentAudienceRefusals(
    IDocumentAudienceResolver audience,
    IBeaconActorAccessor actorAccessor,
    ISecurityAuditRecorder securityAudit,
    ILogger<DocumentAudienceRefusals> logger)
{
    internal const string DocumentsOnlyMessage = "This credential is served imported documents only.";

    /// <summary>Records the refusal; the caller throws or answers it.</summary>
    /// <param name="surface">Where it was refused: a short code, never a value of the request.</param>
    /// <param name="cancellationToken">The request's; the event is written whatever the client does now.</param>
    public async Task<BeaconForbiddenException> RefuseAsync(string surface, CancellationToken cancellationToken)
    {
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        await securityAudit.RecordAsync(
            new SecurityAuditEntry(SecurityAuditActions.DocumentAudienceRefused) { Outcome = SecurityAuditOutcomes.Refused }
                .With(new SecurityAuditDetails()
                    .AddCode("surface", surface)
                    .Add("maxDocumentAudience", audience.Highest.Audience)),
            CancellationToken.None);

        return AccessRefusal.Of(logger, actor, surface, null, DocumentsOnlyMessage);
    }
}
