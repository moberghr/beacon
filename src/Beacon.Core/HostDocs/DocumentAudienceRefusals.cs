using System.Security.Claims;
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
    /// <param name="caller">
    /// The credential that was refused, so the event names the limit that decided; null where only the resolver was asked.
    /// </param>
    /// <param name="cancellationToken">The request's; the event is written whatever the client does now.</param>
    public async Task<BeaconForbiddenException> RefuseAsync(string surface, ClaimsPrincipal? caller, CancellationToken cancellationToken)
    {
        // The event first: the recorder resolves the actor by itself, so a client that has gone cannot lose it.
        await securityAudit.RecordAsync(
            new SecurityAuditEntry(SecurityAuditActions.DocumentAudienceRefused) { Outcome = SecurityAuditOutcomes.Refused }
                .With(new SecurityAuditDetails()
                    .AddCode("surface", surface)
                    .Add("maxDocumentAudience", DocumentAudienceResolver.NarrowerOf(audience, caller).Audience)),
            CancellationToken.None);
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);

        return AccessRefusal.Of(logger, actor, surface, null, DocumentsOnlyMessage);
    }
}
