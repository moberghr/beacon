using System.Security.Claims;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Mcp;

public enum McpCallerKind
{
    User,
    System
}

/// <summary>
/// The scope a JWT caller gets on MCP. Emitted as the same <c>scope</c> claim values API keys use, so the
/// Execute-scope policy treats both identically: <see cref="Read"/> cannot reach <c>/beacon/mcp</c>.
/// </summary>
public enum McpCallerScope
{
    Read,
    Execute
}

/// <summary>
/// The Beacon-side identity of a validated JWT caller on MCP, as decided by an <see cref="IMcpCallerMapper"/>.
/// </summary>
/// <param name="Kind">User (delegated token) or System (app-only token or service user).</param>
/// <param name="Name">The system name, or the user's display name. Never logged.</param>
/// <param name="SubjectHash">Lowercase hex HMAC-SHA256 of the tenant and subject (see <see cref="McpCallerSubjectHasher"/>). Safe for audit rows and logs (§1.11).</param>
/// <param name="BeaconUserId">The provisioned <c>BeaconUser.Id</c>, when there is one.</param>
/// <param name="AllowedProjectIds">The only projects the caller may touch. Empty denies all.</param>
/// <param name="Scope">Read or Execute.</param>
/// <param name="HostClaims">The permission set the caller gets inside the host application.</param>
public sealed record McpCaller(
    McpCallerKind Kind,
    string Name,
    string SubjectHash,
    int? BeaconUserId,
    IReadOnlyList<int> AllowedProjectIds,
    McpCallerScope Scope,
    IReadOnlyList<Claim> HostClaims)
{
    /// <summary>
    /// When the caller's Beacon user was last signed out everywhere, as the mapper read it (null for a caller without a
    /// Beacon user, or one never signed out everywhere): the bearer authentication refuses a token issued before it.
    /// </summary>
    public DateTime? TokensValidAfter { get; init; }

    /// <summary>
    /// The highest audience the caller may be served (<see cref="DocumentAudience"/>): <c>Project</c>, the default, reads
    /// everything its projects allow; a narrower one is served imported documents of that audience and nothing else.
    /// </summary>
    public DocumentAudience MaxDocumentAudience { get; init; }
}

/// <summary>
/// Claim types and values minted for mapped MCP callers. Token-supplied claims of these types are stripped
/// by the JWT middleware so a token can never grant itself projects, a scope, or an audit identity.
/// </summary>
public static class McpCallerClaimTypes
{
    public const string AuthMethod = "auth_method";
    public const string AllowedProjects = "allowed_projects";
    public const string Scope = "scope";
    public const string CallerKind = "caller_kind";
    public const string CallerHash = "caller_hash";

    /// <summary>
    /// The configured system's name (<see cref="McpCaller.Name"/>), minted for a caller of kind
    /// <see cref="McpCallerKind.System"/> only: never for a user caller, whose name may be a person's.
    /// </summary>
    public const string CallerName = "caller_name";

    /// <summary>
    /// The highest document audience the credential may be served, by its <c>DocumentAudience</c> name. Minted for every API
    /// key and mapped MCP caller; a scoped principal without it, or with a value that is not a name, is served the narrowest.
    /// </summary>
    public const string MaxDocumentAudience = "max_document_audience";

    public const string ApiKeyId = "api_key_id";
    public const string ApiKeyName = "api_key_name";

    /// <summary>Claim type Beacon's API-key authentication mints with the linked user's user name.</summary>
    public const string UserNameClaim = "username";

    /// <summary><c>auth_method</c> value for an API-key caller. Scope-gated.</summary>
    public const string ApiKeyAuthMethod = "api_key";

    /// <summary>Authentication type of the identity Beacon's API-key authentication builds.</summary>
    public const string ApiKeyAuthenticationType = "ApiKey";

    /// <summary>
    /// Authentication type of the identity an <c>IBeaconAuthorizationProvider</c> sees while Beacon's API-key authentication
    /// asks it whether a key's owner has write permission: the owner as a signed-in session presents them
    /// (<c>NameIdentifier</c> = <c>Users.ExternalId</c>, name, email, display name, a role claim per role), without an
    /// <c>auth_method</c> marker.
    /// </summary>
    public const string ApiKeyOwnerAuthenticationType = "ApiKeyOwner";

    /// <summary><c>auth_method</c> value for a JWT caller on the MCP route. Scope-gated like an API key.</summary>
    public const string McpCallerAuthMethod = "mcp_caller";

    /// <summary><c>auth_method</c> value for a JWT caller on any other route. Not scope-gated.</summary>
    public const string JwtAuthMethod = "jwt";

    /// <summary>
    /// <c>auth_method</c> value for an embed grant's secret, presented by a host's backend to exchange it for embed tokens.
    /// Set only by Beacon's embed middleware, on the token exchange route.
    /// </summary>
    public const string EmbedGrantAuthMethod = "embed_grant";

    /// <summary><c>auth_method</c> value for an embed token. Set only by Beacon's embed middleware, on the render route.</summary>
    public const string EmbedTokenAuthMethod = "embed_token";

    /// <summary>The id (<c>EmbedGrants.Id</c>) of the grant an embed principal acts for.</summary>
    public const string EmbedGrantId = "embed_grant_id";

    /// <summary>Authentication type of the identity Beacon's embed middleware builds.</summary>
    public const string EmbedAuthenticationType = "BeaconEmbed";

    /// <summary>Claim types a bearer token must never be able to set for itself.</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        AuthMethod,
        AllowedProjects,
        Scope,
        CallerKind,
        CallerHash,
        CallerName,
        MaxDocumentAudience,
        ApiKeyId,
        ApiKeyName,
        EmbedGrantId
    };
}
