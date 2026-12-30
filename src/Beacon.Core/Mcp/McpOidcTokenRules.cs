using System.Security.Claims;
using Beacon.Core.Authentication;
using Beacon.Core.Configuration;

namespace Beacon.Core.Mcp;

/// <summary>What <see cref="McpOidcTokenRules"/> found: the person the token names, or why it is refused.</summary>
/// <param name="Refusal">A <see cref="McpCallerRefusalCodes"/> code; null for an accepted token.</param>
/// <param name="Explanation">Why, in fixed words without a token value.</param>
/// <param name="Subject">The person, also for a refusal once it is known.</param>
internal sealed record McpOidcVerdict(string? Refusal, string Explanation, string? Subject, string? ClientId, IReadOnlyList<string> Scopes);

/// <summary>
/// Whether a validated token of an OpenID Connect provider (<see cref="McpOidcOptions"/>) is a person's access token for
/// this MCP server. One set of rules for the MCP gateway (<see cref="HostUserMcpCallerMapper"/>) and the configured callers
/// (<see cref="ConfiguredMcpCallerMapper"/>). Issuer and audience were validated with the signature already and are
/// checked again, so a mapper fails closed on its own. Claims are read by their exact names.
/// </summary>
internal static class McpOidcTokenRules
{
    // Users.ExternalId holds the subject.
    private const int MaxSubjectLength = 200;

    private static readonly string[] ClientClaims = ["client_id", "azp"];

    private static readonly string[] ScopeClaims = ["scope", "scp"];

    public static McpOidcVerdict Judge(ClaimsPrincipal token, McpOidcOptions options)
    {
        if (!string.Equals(BearerUserBinding.ExactClaim(token, "iss"), options.Authority, StringComparison.Ordinal))
        {
            return Refused(McpCallerRefusalCodes.IssuerNotAllowed, "the token's issuer is not the configured authority");
        }

        if (!BearerUserBinding.ExactClaims(token, "aud").Contains(options.Audience, StringComparer.Ordinal))
        {
            return Refused(McpCallerRefusalCodes.AudienceNotAllowed, "the token's audience is not the configured one");
        }

        if (BearerUserBinding.HasIdTokenClaim(token)
            || !BearerUserBinding.HasAccessTokenEvidence(token, ValidatedTokenIdentity.TokenTypeOf(token), options.AccessTokenClaim))
        {
            return Refused(
                McpCallerRefusalCodes.NotAccessToken,
                "not provably an access token (neither typ at+jwt nor the configured AccessTokenClaim), or an ID token");
        }

        var subject = BearerUserBinding.ExactClaim(token, options.SubjectClaim);
        if (subject == null || subject.Length > MaxSubjectLength)
        {
            return Refused(McpCallerRefusalCodes.SubjectMissing, "the token has no usable subject claim");
        }

        var clients = (options.ClientIdClaim == null ? ClientClaims : [options.ClientIdClaim])
            .SelectMany(x => BearerUserBinding.ExactClaims(token, x))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // A client's own token (client credentials) is nobody's: RFC 9068 makes its sub the client id.
        var isClientsOwn = clients.Contains(subject, StringComparer.Ordinal)
            || BearerUserBinding.ExactClaims(token, "sub").Any(x => clients.Contains(x, StringComparer.Ordinal))
            || BearerUserBinding.ExactClaims(token, "gty").Any(x => x is "client-credentials" or "client_credentials");
        if (isClientsOwn)
        {
            return Refused(McpCallerRefusalCodes.SystemNotConfigured, "a client's own token: only people are accepted from this provider", subject);
        }

        var scopes = ScopeClaims
            .SelectMany(x => BearerUserBinding.ExactClaims(token, x))
            .SelectMany(x => x.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (options.RequiredScopes.Count == 0 || options.RequiredScopes.Any(x => !scopes.Contains(x, StringComparer.Ordinal)))
        {
            return Refused(McpCallerRefusalCodes.ScopeMissing, "the token does not carry every required scope", subject);
        }

        // Several names for the client do not say which one the token was issued to.
        var clientId = clients.Count == 1 ? clients[0] : null;
        var isClientAllowed = options.AllowAnyClient
            ? clients.Count <= 1
            : clientId != null && options.AllowedClientIds.Contains(clientId, StringComparer.Ordinal);
        if (!isClientAllowed)
        {
            return Refused(McpCallerRefusalCodes.ClientNotAllowed, "the token was issued to a client application that is not allowed", subject);
        }

        return new McpOidcVerdict(null, string.Empty, subject, clientId, scopes);
    }

    private static McpOidcVerdict Refused(string code, string explanation, string? subject = null)
    {
        return new McpOidcVerdict(code, explanation, subject, ClientId: null, Scopes: []);
    }
}
