using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class TestWebsiteSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IWebsiteReader reader,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<TestWebsiteSourceHandler> logger)
    : IRequestHandler<TestWebsiteSourceCommand, TestKnowledgeSourceResult>
{
    public async Task<TestKnowledgeSourceResult> HandleAsync(TestWebsiteSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value, KnowledgeSourceType.Website);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        var source = await LoadAsync(request.KnowledgeSourceId, cancellationToken)
            ?? throw new BeaconNotFoundException("Knowledge source not found.");
        KnowledgeSourceInput.RequireWebsite(source.Type);
        if (source.DisabledTime != null)
        {
            throw new InvalidOperationException(KnowledgeSourceInput.DisabledSourceMessage);
        }

        // The stored address included: the allowed hosts may have changed since it was saved.
        var address = hostPolicy.EnsureWebsiteAllowed(string.IsNullOrWhiteSpace(request.BaseUrl) ? source.BaseUrl : request.BaseUrl);
        var mode = KnowledgeSourceInput.Mode(request.Mode ?? source.WebsiteMode ?? WebsiteReadMode.StartUrl);
        var status = KnowledgeSourceConnectionCodes.Ok;
        try
        {
            await reader.TestAsync(new WebsiteScope(address, mode), cancellationToken);
        }
        catch (WebsiteRequestException ex)
        {
            status = KnowledgeSourceConnectionCodes.Of(ex);
        }

        var success = status == KnowledgeSourceConnectionCodes.Ok;

        // On record whether or not the caller is still waiting: the site was asked.
        await securityAudit.RecordAsync(
            new SecurityAuditEntry(SecurityAuditActions.KnowledgeSourceConnectionTested)
                .On(SecurityAuditResources.KnowledgeSource, request.KnowledgeSourceId)
                .InProject(source.ProjectId)
                .Ending(success ? SecurityAuditOutcomes.Success : SecurityAuditOutcomes.Failure)
                .With(new SecurityAuditDetails()
                    .AddCode("status", status)),
            CancellationToken.None);

        return new TestKnowledgeSourceResult(success, status);
    }

    private async Task<StoredSource?> LoadAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ProjectKnowledgeSources
            .Where(x => x.Id == knowledgeSourceId)
            .Select(x =>
                new StoredSource(
                    x.ProjectId,
                    x.Type,
                    x.BaseUrl,
                    x.WebsiteMode,
                    x.DisabledTime))
            .FirstOrDefaultAsync(cancellationToken);
    }

    private sealed record StoredSource(int ProjectId, KnowledgeSourceType Type, string? BaseUrl, WebsiteReadMode? WebsiteMode, DateTime? DisabledTime)
    {
        // Never prints the address.
        public override string ToString() => $"StoredSource {{ ProjectId = {ProjectId} }}";
    }
}

/// <summary>
/// Tests a website source: asks the site for its robots.txt and for the start page or sitemap, and saves nothing. Each of
/// <paramref name="BaseUrl"/> and <paramref name="Mode"/> left out tests the stored value. The answer is a status code only
/// (<see cref="KnowledgeSourceConnectionCodes"/>), never what the site answered, and the test is on record with that code. A
/// disabled source is not tested (400). Same access as changing the source, and refused while
/// <c>Beacon:KnowledgeSources:Website:Enabled</c> is off.
/// </summary>
public record TestWebsiteSourceCommand(int KnowledgeSourceId, string? BaseUrl, WebsiteReadMode? Mode)
    : IRequest<TestKnowledgeSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; the address is printed redacted (§1.11, §1.18).
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"KnowledgeSourceId = {KnowledgeSourceId}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, Mode = {Mode}");

        return true;
    }
}
