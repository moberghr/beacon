using Warp.Core.Handlers;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;

namespace Beacon.Core.Handlers.ApiKeys;

internal sealed class CreateApiKeyHandler(
    IApiKeyService apiKeyService,
    IUserManagementService userManagementService,
    IBeaconAuthorizationProvider authorizationProvider,
    IBeaconActorAccessor actorAccessor,
    IProjectAccessEvaluator projectAccess,
    IBeaconRequestPrincipal requestPrincipal)
    : IRequestHandler<CreateApiKeyCommand, CreateApiKeyResult>
{
    public async Task<CreateApiKeyResult> HandleAsync(
        CreateApiKeyCommand request,
        CancellationToken cancellationToken)
    {
        // A missing name or one longer than its column is a 400 naming the limit, never the value.
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new BeaconValidationException("An API key name is required.");
        }

        if (request.Name.Length > InputLimits.ApiKeyNameMaxLength)
        {
            throw new BeaconValidationException($"The API key name is longer than {InputLimits.ApiKeyNameMaxLength} characters.");
        }

        if (!Enum.IsDefined(request.MaxDocumentAudience))
        {
            throw new BeaconValidationException("The highest document audience must be Project, SignedIn or Public.");
        }

        // Keys are issued from a signed-in session only (a key issuing keys could outlive the key that created it), to
        // the user that session belongs to, so the audit trail and scope enforcement (§1.4) correlate keys to a user.
        var user = await ApiKeyManagementCaller.ResolveAsync(requestPrincipal, userManagementService, cancellationToken);
        if (!user.IsEnabled)
        {
            throw new BeaconForbiddenException("A disabled user cannot create API keys.");
        }

        // A key never does more than its owner may: Execute (writes, SQL, outbound calls, the LLM) needs write
        // permission — by the owner's own record, the rule every request with the key is checked against, and by the
        // authorization provider — so a Viewer issues Read keys only.
        var scopes = ApiKeyGrants.ParseRequestedScopes(request.Scopes);
        if (scopes.Contains(BeaconScopes.Execute) && !await CanWriteAsync(user, cancellationToken))
        {
            throw new BeaconForbiddenException("Only users with write permission can create API keys with the Execute scope.");
        }

        var allowedProjectIds = await AllowedProjectIdsAsync(request.AllowedProjectIds, cancellationToken);

        // Stamped with the generation read together with the checks above: when the owner is disabled, archived or
        // re-enabled before the key is stored, the key is refused even though that change could not revoke it.
        var (_, plainTextKey) = await apiKeyService.GenerateApiKeyAsync(
            userId: user.Id,
            name: request.Name,
            scopes: scopes,
            allowedProjectIds: allowedProjectIds,
            expiresAt: request.ExpiresAt,
            ownerGeneration: user.ApiKeyGeneration,
            maxDocumentAudience: request.MaxDocumentAudience,
            ct: cancellationToken);

        return new CreateApiKeyResult(plainTextKey);
    }

    // A new key names the projects it works in: at least one, each one its owner may read as a key would (without the
    // Admin bypass, which keys never carry). Keys issued before this rule keep working without a list.
    private async Task<int[]> AllowedProjectIdsAsync(int[]? requested, CancellationToken cancellationToken)
    {
        var projectIds = (requested ?? [])
            .Distinct()
            .ToArray();
        if (projectIds.Length == 0)
        {
            throw new InvalidOperationException("A new API key must name at least one project.");
        }

        var caller = await actorAccessor.GetCurrentAsync(cancellationToken);
        var scope = await ApiKeyProjects.ScopeOfOwnKeyAsync(projectAccess, caller, cancellationToken);
        foreach (var projectId in projectIds)
        {
            if (!scope.Allows(projectId, ProjectAction.Read))
            {
                throw new BeaconNotFoundException($"Project {projectId} not found.");
            }
        }

        return projectIds;
    }

    private async Task<bool> CanWriteAsync(BeaconUserData user, CancellationToken cancellationToken)
    {
        return ApiKeyGrants.OwnerCanWrite(user.IsSuperAdmin, user.Roles.Select(x => x.Level))
            && await authorizationProvider.HasWritePermissionAsync(cancellationToken);
    }
}

/// <summary>
/// Issues an API key for the signed-in user. Scopes: <c>Read</c> and/or <c>Execute</c> (Execute needs write
/// permission). <c>AllowedProjectIds</c> names at least one project the user may read; the key works in those projects
/// only. The expiry defaults to 90 days from now and may not exceed <c>Beacon:ApiKeys:MaxLifetimeDays</c> (365 by
/// default). <c>MaxDocumentAudience</c> is the highest document audience the key may ever be served, fixed once it is
/// issued: <c>Project</c> (default) for everything its projects allow, <c>SignedIn</c> or <c>Public</c> for imported
/// documents of that audience and nothing else.
/// </summary>
[ProjectScopeExempt("owner-scoped: the caller's own key; the handler checks each listed project against the caller's access")]
public record CreateApiKeyCommand(
    string Name,
    string[] Scopes,
    int[]? AllowedProjectIds,
    DateTime? ExpiresAt,
    DocumentAudience MaxDocumentAudience = DocumentAudience.Project) : IRequest<CreateApiKeyResult>;

public record CreateApiKeyResult(string PlainTextKey)
{
    // The compiler-generated ToString prints every member; the secrets are printed redacted.
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"PlainTextKey = {RedactedPrint.Of(PlainTextKey)}");

        return true;
    }
}
