using System.Security.Cryptography;
using System.Text.Json;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;

namespace Beacon.Core.Handlers.KnowledgeSources;

internal sealed class TestKnowledgeSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IKnowledgeSourceHostPolicy hostPolicy,
    IEncryptionService encryptionService,
    IConfluenceClient confluenceClient,
    IBeaconActorAccessor actorAccessor,
    IBeaconPermissionAccessor permissionAccessor,
    IOptions<KnowledgeSourceOptions> options,
    ISecurityAuditRecorder securityAudit,
    ILogger<TestKnowledgeSourceHandler> logger)
    : IRequestHandler<TestKnowledgeSourceCommand, TestKnowledgeSourceResult>
{
    public async Task<TestKnowledgeSourceResult> HandleAsync(TestKnowledgeSourceCommand request, CancellationToken cancellationToken)
    {
        KnowledgeSourceInput.RequireEnabled(options.Value);
        await KnowledgeSourceInput.RequireDataSourceAdminAsync(actorAccessor, permissionAccessor, request.KnowledgeSourceId, logger, cancellationToken);

        var replacement = KnowledgeSourceInput.ReplacementCredentials(request.Email, request.ApiToken);
        var source = await LoadAsync(request.KnowledgeSourceId, cancellationToken)
            ?? throw new BeaconNotFoundException("Knowledge source not found.");
        KnowledgeSourceInput.RequireConfluence(source.Type);
        if (source.DisabledTime != null)
        {
            throw new InvalidOperationException(KnowledgeSourceInput.DisabledSourceMessage);
        }

        // The host policy judges the site before anything reaches it, the stored one included (the allowed hosts may have
        // changed since it was saved).
        var site = KnowledgeSourceInput.Site(hostPolicy, string.IsNullOrWhiteSpace(request.BaseUrl) ? source.BaseUrl : request.BaseUrl);
        if (replacement == null && KnowledgeSourceHostPolicy.HostOf(site) != KnowledgeSourceHostPolicy.HostOf(source.BaseUrl))
        {
            throw new KnowledgeSourceRefusedException(KnowledgeSourceInput.SiteChangeNeedsCredentialsMessage);
        }

        var spaceKeys = request.SpaceKeys == null
            ? ConfluenceScope.FromStored(source.SpaceKeys, null, null).SpaceKeys
            : StoredScopeKeys(KnowledgeSourceInput.Scope(request.SpaceKeys, null, null));

        var credentials = replacement ?? ReadStoredCredentials(request.KnowledgeSourceId, source.EncryptedCredentials);
        var status = credentials == null
            ? KnowledgeSourceConnectionCodes.CredentialsUnreadable
            : KnowledgeSourceConnectionCodes.Of((await confluenceClient.TestConnectionAsync(site, credentials, spaceKeys, cancellationToken)).Status);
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
                    x.BaseUrl!,
                    x.SpaceKeys!,
                    x.EncryptedCredentials!,
                    x.DisabledTime))
            .FirstOrDefaultAsync(cancellationToken);
    }

    // The stored credentials, or null when they cannot be read (logged by id and failure code only).
    private ConfluenceCredentials? ReadStoredCredentials(int knowledgeSourceId, string encryptedCredentials)
    {
        try
        {
            var credentials = KnowledgeSourceCredentialsJson.Read(encryptionService.Decrypt(encryptedCredentials));
            if (credentials == null)
            {
                logger.LogWarning("Knowledge source {KnowledgeSourceId} was not tested: its stored credentials are incomplete.", knowledgeSourceId);
            }

            return credentials;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            logger.LogWarning(
                "Knowledge source {KnowledgeSourceId} was not tested: its stored credentials could not be read ({Failure}).",
                knowledgeSourceId,
                FailureCodes.Describe(ex));

            return null;
        }
    }

    private static IReadOnlyList<string> StoredScopeKeys(KnowledgeSourceStoredScope scope)
    {
        return ConfluenceScope.FromStored(scope.SpaceKeys, null, null).SpaceKeys;
    }

    private sealed record StoredSource(int ProjectId, KnowledgeSourceType Type, string BaseUrl, string SpaceKeys, string EncryptedCredentials, DateTime? DisabledTime)
    {
        // Never prints the encrypted credentials, nor the site or scope.
        public override string ToString() => $"StoredSource {{ ProjectId = {ProjectId} }}";
    }
}

/// <summary>
/// Tests a stored knowledge source's connection with one authenticated call to its site, and saves nothing. Each of
/// <paramref name="BaseUrl"/> and <paramref name="SpaceKeys"/> left out (null or empty URL, null list) tests the stored
/// value, so the edit dialog can test what it is about to save and the list can test what is saved; the credentials are
/// the stored ones unless both <paramref name="Email"/> and <paramref name="ApiToken"/> are given (only one is refused). A
/// site on another host needs the credentials again: stored credentials are never sent to another site. The site must pass
/// the knowledge-source host policy before anything reaches it, and a disabled source is not tested (400). The answer is
/// a status code only (<see cref="KnowledgeSourceConnectionCodes"/>), never what the site answered; the test is on record
/// with that code. Same access as changing the source: Curate in its project and the DataSourceAdmin permission, and
/// refused while <c>Beacon:KnowledgeSources:Enabled</c> is off.
/// </summary>
public record TestKnowledgeSourceCommand(
    int KnowledgeSourceId,
    string? BaseUrl,
    List<string>? SpaceKeys,
    string? Email,
    string? ApiToken) : IRequest<TestKnowledgeSourceResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.KnowledgeSource(KnowledgeSourceId), ProjectAction.Curate)
    ];

    // The compiler-generated ToString prints every member; the site URL (§1.11, §1.18), the account e-mail and the token are printed redacted.
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"KnowledgeSourceId = {KnowledgeSourceId}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, SpaceKeys = {SpaceKeys}, Email = {RedactedPrint.Of(Email)}, ApiToken = {RedactedPrint.Of(ApiToken)}");

        return true;
    }
}

/// <summary>Whether the site accepted the credentials (and found every space), and the status code that says so.</summary>
public record TestKnowledgeSourceResult(bool Success, string Status);
