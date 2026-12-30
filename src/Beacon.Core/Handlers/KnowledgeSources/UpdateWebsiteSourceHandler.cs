using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class UpdateWebsiteSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<UpdateWebsiteSourceHandler> logger)
    : IRequestHandler<UpdateWebsiteSourceCommand, UpdateWebsiteSourceResult>
{
    public async Task<UpdateWebsiteSourceResult> HandleAsync(UpdateWebsiteSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Website);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);
        var name = KnowledgeSourceInput.Name(request.Name);
        var address = hostPolicy.EnsureWebsiteAllowed(request.BaseUrl).AbsoluteUri;
        var mode = KnowledgeSourceInput.Mode(request.Mode);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == request.KnowledgeSourceId)
            .FirstOrDefaultAsync(cancellationToken);
        if (source == null)
        {
            throw new BeaconNotFoundException("Knowledge source not found.");
        }

        KnowledgeSourceInput.RequireWebsite(source.Type);

        var nameChanged = source.Name != name;
        var siteChanged = source.BaseUrl != address;
        var hostChanged = KnowledgeSourceHostPolicy.HostOf(source.BaseUrl!) != KnowledgeSourceHostPolicy.HostOf(address);
        var modeChanged = source.WebsiteMode != mode;
        var cursorReset = siteChanged || modeChanged;
        if (nameChanged)
        {
            await KnowledgeSourceInput.RequireUniqueNameAsync(context, source.ProjectId, name, source.Id, cancellationToken);
        }

        if (!nameChanged && !cursorReset)
        {
            return new UpdateWebsiteSourceResult(source.Id, false);
        }

        source.Name = name;
        source.BaseUrl = address;
        source.WebsiteMode = mode;
        if (cursorReset)
        {
            source.LastSyncedTime = null;
            source.LastFullPassTime = null;
        }

        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceUpdated)
                .On(SecurityAuditResources.KnowledgeSource, source.Id)
                .InProject(source.ProjectId)
                .With(new SecurityAuditDetails()
                    .Add("nameChanged", nameChanged)
                    .Add("siteChanged", siteChanged)
                    .Add("hostChanged", hostChanged)
                    .Add("scopeChanged", modeChanged)
                    .Add("cursorReset", cursorReset)),
            cancellationToken);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A concurrent save took the name between the check above and this write (the index is the arbiter).
            throw new InvalidOperationException(KnowledgeSourceInput.NameTakenMessage, ex);
        }

        return new UpdateWebsiteSourceResult(source.Id, true);
    }
}

/// <summary>
/// Changes a website source: its name, address and how its pages are found. The next sync reads the new address and archives
/// the documents of pages it does not cover. Same access as creating one, and refused while
/// <c>Beacon:KnowledgeSources:Website:Enabled</c> is off. <c>Changed</c> is false when the request changed nothing (nothing
/// saved or recorded).
/// </summary>
public record UpdateWebsiteSourceCommand(int KnowledgeSourceId, string Name, string BaseUrl, WebsiteReadMode Mode)
    : IRequest<UpdateWebsiteSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; the address is printed redacted (§1.11, §1.18).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"KnowledgeSourceId = {KnowledgeSourceId}, Name = {Name}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, Mode = {Mode}");

        return true;
    }
}

public record UpdateWebsiteSourceResult(int KnowledgeSourceId, bool Changed);
