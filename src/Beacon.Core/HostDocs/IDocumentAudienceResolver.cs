using System.Security.Claims;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Enums;
using Beacon.Core.Mcp;
using Beacon.Core.Models;

namespace Beacon.Core.HostDocs;

/// <summary>
/// The audience a retrieval serves the request's caller, from its credential: an API key's highest audience is fixed when it
/// is issued, a mapped MCP caller's is configured (<c>Beacon:Mcp:Callers</c>). A signed-in session and work without a request
/// have no limit of their own (<see cref="DocumentAudienceScope.Project"/>).
/// </summary>
public interface IDocumentAudienceResolver
{
    /// <summary>The highest audience the caller may be served, and what a call that names none is served.</summary>
    DocumentAudienceScope Highest { get; }

    /// <summary>
    /// The scope of a call that asks for <paramref name="requested"/>: that audience when the caller may have it, its
    /// highest one when null. A wider one throws <see cref="BeaconForbiddenException"/>; it is never lowered. A host's own resolver may
    /// answer a narrower scope than asked for; Beacon refuses a call for which it answers a wider one.
    /// </summary>
    DocumentAudienceScope Resolve(DocumentAudience? requested);
}

internal sealed class DocumentAudienceResolver(IBeaconRequestPrincipal requestPrincipal) : IDocumentAudienceResolver
{
    internal const string WiderThanAllowedMessage = "This credential may not be served that audience: ask for a narrower one, or leave it out.";

    public DocumentAudienceScope Highest => HighestOf(requestPrincipal.User);

    public DocumentAudienceScope Resolve(DocumentAudience? requested)
    {
        var highest = Highest;
        if (requested == null)
        {
            return highest;
        }

        if (!highest.Allows(requested.Value))
        {
            throw new BeaconForbiddenException(WiderThanAllowedMessage);
        }

        return DocumentAudienceScope.Of(requested.Value);
    }

    /// <summary>
    /// The highest audience <paramref name="principal"/> carries, the narrowest when it carries several. A value that is not
    /// an audience's name is the narrowest, and so is a scoped caller (an API key, a mapped MCP caller) without the claim:
    /// Beacon mints it for every one of them.
    /// </summary>
    internal static DocumentAudienceScope HighestOf(ClaimsPrincipal? principal)
    {
        if (principal == null)
        {
            return DocumentAudienceScope.Project;
        }

        var scopes = principal
            .FindAll(McpCallerClaimTypes.MaxDocumentAudience)
            .Select(x => ScopeOf(x.Value))
            .ToList();
        if (scopes.Count == 0)
        {
            return BeaconScopes.IsScopedCaller(principal) ? DocumentAudienceScope.Public : DocumentAudienceScope.Project;
        }

        return scopes.MinBy(x => x.Served.Count)!;
    }

    /// <summary>
    /// The highest audience the request is served: that of its credential, <paramref name="principal"/>, or what
    /// <paramref name="audience"/> answers. They differ only on a host that registers its own
    /// <see cref="IBeaconRequestPrincipal"/> or <see cref="IDocumentAudienceResolver"/>; then the narrower one decides.
    /// </summary>
    internal static DocumentAudienceScope NarrowerOf(IDocumentAudienceResolver? audience, ClaimsPrincipal? principal)
    {
        var credential = HighestOf(principal);
        var resolved = audience?.Highest ?? credential;

        return credential.Allows(resolved.Audience) ? resolved : credential;
    }

    /// <summary>Whether the request is served imported documents only, by <see cref="NarrowerOf"/>.</summary>
    internal static bool IsDocumentsOnly(IDocumentAudienceResolver? audience, ClaimsPrincipal? principal)
    {
        return NarrowerOf(audience, principal).DocumentsOnly;
    }

    /// <summary>
    /// Whether what <paramref name="audience"/> serves is no wider than what <paramref name="principal"/>, the credential of
    /// the request, allows. They differ only under a host's own <see cref="IDocumentAudienceResolver"/>, or its own
    /// <see cref="IBeaconRequestPrincipal"/> that leaves the claim out; such a request is refused, never served the wider one.
    /// </summary>
    internal static bool ServesNoMoreThan(IDocumentAudienceResolver audience, ClaimsPrincipal? principal)
    {
        return HighestOf(principal).Allows(audience.Highest.Audience);
    }

    private static DocumentAudienceScope ScopeOf(string value) =>
        value switch
        {
            nameof(DocumentAudience.Project) => DocumentAudienceScope.Project,
            nameof(DocumentAudience.SignedIn) => DocumentAudienceScope.SignedIn,
            _ => DocumentAudienceScope.Public
        };
}
