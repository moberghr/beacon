using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class UpdateKnowledgeSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IEncryptionService encryptionService,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<UpdateKnowledgeSourceHandler> logger)
    : IRequestHandler<UpdateKnowledgeSourceCommand, UpdateKnowledgeSourceResult>
{
    public async Task<UpdateKnowledgeSourceResult> HandleAsync(UpdateKnowledgeSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        var name = KnowledgeSourceInput.Name(request.Name);
        var site = KnowledgeSourceInput.Site(hostPolicy, request.BaseUrl);
        var scope = KnowledgeSourceInput.Scope(request.SpaceKeys, request.LabelFilter, request.RootPageId);
        var credentials = KnowledgeSourceInput.ReplacementCredentials(request.Email, request.ApiToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var source = await context.ProjectKnowledgeSources
            .Where(x => x.Id == request.KnowledgeSourceId)
            .FirstOrDefaultAsync(cancellationToken);
        if (source == null)
        {
            throw new BeaconNotFoundException("Knowledge source not found.");
        }

        KnowledgeSourceInput.RequireConfluence(source.Type);

        var nameChanged = source.Name != name;
        var siteChanged = source.BaseUrl != site;
        var hostChanged = KnowledgeSourceHostPolicy.HostOf(source.BaseUrl!) != KnowledgeSourceHostPolicy.HostOf(site);
        var scopeChanged = !scope.Matches(source);
        if (hostChanged && credentials == null)
        {
            throw new KnowledgeSourceRefusedException(KnowledgeSourceInput.SiteChangeNeedsCredentialsMessage);
        }

        if (nameChanged)
        {
            await KnowledgeSourceInput.RequireUniqueNameAsync(context, source.ProjectId, name, source.Id, cancellationToken);
        }

        var credentialsChanged = credentials != null;
        var cursorReset = siteChanged || scopeChanged;
        if (!nameChanged && !cursorReset && !credentialsChanged)
        {
            return new UpdateKnowledgeSourceResult(source.Id, false);
        }

        source.Name = name;
        source.BaseUrl = site;
        if (scopeChanged)
        {
            source.SpaceKeys = scope.SpaceKeys;
            source.LabelFilter = scope.LabelFilter;
            source.RootPageId = scope.RootPageId;
        }

        if (credentials != null)
        {
            source.EncryptedCredentials = encryptionService.Encrypt(KnowledgeSourceCredentialsJson.Write(credentials));
        }

        // Another site or scope: the next sync reads every page of the new scope and runs the full pass.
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
                    .Add("scopeChanged", scopeChanged)
                    .Add("credentialsChanged", credentialsChanged)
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

        return new UpdateKnowledgeSourceResult(source.Id, true);
    }
}

/// <summary>
/// Changes a knowledge source: its name, site, scope and, when both <paramref name="Email"/> and <paramref name="ApiToken"/>
/// are given, its credentials (both empty keep the stored ones, which are never returned; only one of them is refused). A
/// change of the site's host needs the credentials again, so stored credentials never reach another site. A change of the
/// site or the scope clears <c>LastSyncedTime</c> and <c>LastFullPassTime</c>, so the next sync reads every page and runs
/// the full pass. Same access as creating one: Curate in its project and the DataSourceAdmin permission, and refused while
/// <c>Beacon:KnowledgeSources:Enabled</c> is off. <c>Changed</c> is false when the request changed nothing (nothing saved
/// or recorded).
/// </summary>
public record UpdateKnowledgeSourceCommand(
    int KnowledgeSourceId,
    string Name,
    string BaseUrl,
    List<string> SpaceKeys,
    List<string>? LabelFilter,
    [property: ProjectScopeExempt("a page id on the external Confluence site, not a Beacon resource")] string? RootPageId,
    string? Email,
    string? ApiToken) : IRequest<UpdateKnowledgeSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; the site URL (§1.11, §1.18), the account e-mail and the token are printed redacted.
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"KnowledgeSourceId = {KnowledgeSourceId}, Name = {Name}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, SpaceKeys = {SpaceKeys}, LabelFilter = {LabelFilter}, RootPageId = {RootPageId}, Email = {RedactedPrint.Of(Email)}, ApiToken = {RedactedPrint.Of(ApiToken)}");

        return true;
    }
}

public record UpdateKnowledgeSourceResult(int KnowledgeSourceId, bool Changed);
