using System.Security.Claims;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Mcp;

namespace Beacon.Tests.Common;

/// <summary>The real audience resolver for a caller of a given highest audience.</summary>
internal static class TestAudiences
{
    public static IDocumentAudienceResolver Project => Of(DocumentAudience.Project);

    public static IDocumentAudienceResolver Of(DocumentAudience highest)
    {
        var identity = new ClaimsIdentity([new Claim(McpCallerClaimTypes.MaxDocumentAudience, highest.ToString())], "test");

        return new DocumentAudienceResolver(new Caller(new ClaimsPrincipal(identity)));
    }

    /// <summary>The request's caller as Core reads it: <paramref name="user"/>, or no request at all when null.</summary>
    public static IBeaconRequestPrincipal Request(ClaimsPrincipal? user) => new Caller(user);

    private sealed class Caller(ClaimsPrincipal? user) : IBeaconRequestPrincipal
    {
        public bool HasRequest => user != null;

        public ClaimsPrincipal? User => user;
    }
}
