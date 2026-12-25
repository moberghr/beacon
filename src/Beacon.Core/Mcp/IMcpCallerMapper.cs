using System.Security.Claims;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Mcp;

/// <summary>
/// Maps a validated JWT principal calling <c>/beacon/mcp</c> to a Beacon caller: its projects, scope, audit
/// identity and host permission set. The default is <see cref="ConfiguredMcpCallerMapper"/> (driven by
/// <c>Beacon:Mcp:Callers</c>); a host replaces it by registering its own implementation before
/// <c>AddBeaconServices</c> or by replacing the registration.
/// </summary>
public interface IMcpCallerMapper
{
    /// <summary>
    /// Returns the caller, or <c>null</c> when the principal is not an accepted caller. A null result gets no
    /// project access and no scope, so the MCP route rejects it with 403.
    /// </summary>
    /// <param name="jwtPrincipal">The raw token claims (unmapped claim names such as <c>oid</c>, <c>tid</c>, <c>groups</c>).</param>
    Task<McpCaller?> MapAsync(ClaimsPrincipal jwtPrincipal, CancellationToken cancellationToken);

    /// <summary>
    /// The highest document audience the token may be served on the REST API (<c>/beacon/api</c>), where
    /// <see cref="MapAsync"/> is never called. A mapper that limits <see cref="McpCaller.MaxDocumentAudience"/> answers the
    /// same limit here, or the limit holds on <c>/beacon/mcp</c> only.
    /// <para>
    /// Asked on every REST request with an accepted bearer token, so it must be quick and must have no side effects: it
    /// provisions no user and changes no role or membership. The answer only narrows: Beacon serves the narrowest of it,
    /// <c>Beacon:Mcp:Callers:Users:MaxDocumentAudience</c> and the matching <c>Systems</c> entry. When it throws or answers a
    /// value that is not defined, the request is served <see cref="DocumentAudience.Public"/> documents only.
    /// </para>
    /// <para>The default, <see cref="DocumentAudience.Project"/>, sets no limit of its own.</para>
    /// </summary>
    /// <param name="jwtPrincipal">The raw token claims, as <see cref="MapAsync"/> receives them.</param>
    Task<DocumentAudience> GetMaxDocumentAudienceAsync(ClaimsPrincipal jwtPrincipal, CancellationToken cancellationToken)
    {
        return Task.FromResult(DocumentAudience.Project);
    }
}
