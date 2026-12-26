using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class SetKnowledgeSourceAudienceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<SetKnowledgeSourceAudienceHandler> logger)
    : IRequestHandler<SetKnowledgeSourceAudienceCommand, SetKnowledgeSourceAudienceResult>
{
    internal const string UnknownAudienceMessage = "Choose one of the audiences: 0 (Project), 1 (SignedIn) or 2 (Public).";
    internal const string ExpectedAudienceMessage = "Send the audience the source has now as expectedAudience.";
    internal const string AudienceChangedMessage = "Someone else changed the audience of this source in the meantime. Check it, and change it again if you still want to.";

    public async Task<SetKnowledgeSourceAudienceResult> HandleAsync(SetKnowledgeSourceAudienceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireAnyEnabled(options.Value);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        if (request.Audience is not { } audience || !Enum.IsDefined(audience))
        {
            throw new BeaconValidationException(UnknownAudienceMessage);
        }

        if (request.ExpectedAudience is not { } expected || !Enum.IsDefined(expected))
        {
            throw new BeaconValidationException(ExpectedAudienceMessage);
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == request.KnowledgeSourceId)
            .Select(x =>
                new
                {
                    x.Id,
                    x.ProjectId,
                    x.Type,
                    x.Audience
                })
            .FirstOrDefaultAsync(cancellationToken);
        if (source == null)
        {
            throw new BeaconNotFoundException("Knowledge source not found.");
        }

        KnowledgeSourceInput.RequireEnabled(options.Value, source.Type);

        // Already the asked audience: nothing to save or record.
        if (source.Audience == audience)
        {
            return new SetKnowledgeSourceAudienceResult(source.Id, source.Audience);
        }

        // Written only over the audience the caller saw: a page left open must not open again what someone else restricted.
        var written = await securityAudit.SaveWithEventsAsync(
            context,
            () => context.ProjectKnowledgeSources
                .Where(x => x.Id == source.Id)
                .Where(x => x.Audience == expected)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.Audience, audience), cancellationToken),
            x => x == 0
                ? []
                :
                [
                    new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceAudienceChanged)
                        .On(SecurityAuditResources.KnowledgeSource, source.Id)
                        .InProject(source.ProjectId)
                        .With(new SecurityAuditDetails()
                            .Add("previousAudience", expected)
                            .Add("audience", audience))
                ],
            cancellationToken);
        if (written == 0)
        {
            throw new BeaconConflictException(AudienceChangedMessage);
        }

        return new SetKnowledgeSourceAudienceResult(source.Id, audience);
    }
}

/// <summary>
/// Changes whom a knowledge source's documents are for: all of them, those stored now and those added later. Every retrieval
/// reads the audience in its own SQL and nothing caches it, so the change holds from the next call on, on every instance.
/// Same access as changing a source: Curate in its project and the DataSourceAdmin permission, and refused while the
/// deployment lock of the source's type is off. A source whose audience is no longer the expected one is left as it is (409).
/// A request for the audience the source already has changes and records nothing.
/// </summary>
/// <param name="KnowledgeSourceId">The source.</param>
/// <param name="Audience">Required: a request that leaves it out is refused, never read as the default.</param>
/// <param name="ExpectedAudience">Required: the audience the source had when the caller decided to change it.</param>
public record SetKnowledgeSourceAudienceCommand(int KnowledgeSourceId, DocumentAudience? Audience, DocumentAudience? ExpectedAudience)
    : IRequest<SetKnowledgeSourceAudienceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];
}

public record SetKnowledgeSourceAudienceResult(int KnowledgeSourceId, DocumentAudience Audience);
