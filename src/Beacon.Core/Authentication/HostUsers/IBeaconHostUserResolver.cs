using System.Security.Claims;

namespace Beacon.Core.Authentication;

/// <summary>
/// Who a signed-in session of the host is in Beacon: the seam that lets a host that owns sign-in
/// (<see cref="UserManagementOptions.HostOwnsSignIn"/>) decide who may use Beacon and with which roles. Register it with
/// <see cref="HostUserResolverRegistrationExtensions.AddHostUserResolver{TResolver}"/>; without one nothing changes. Beacon
/// asks it for every session on its own routes (never for an API key, a bearer token, a mapped MCP caller or an embed
/// token), keeps the answer for <see cref="HostUserResolverOptions.CacheDuration"/>, and creates or updates the Beacon user
/// to match.
/// </summary>
/// <remarks>
/// It runs in a DI scope of its own, before Beacon knows the request's user: read the host's own store in it, and do not
/// call Beacon. An exception refuses the request and changes nothing, so throw when the host's store cannot be read, and
/// answer <c>null</c> only when the person may not use Beacon.
/// </remarks>
public interface IBeaconHostUserResolver
{
    /// <summary>
    /// The Beacon user <paramref name="principal"/> is, or <c>null</c> when this person may not use Beacon: the request is
    /// refused, and the stored user, when there is one, is disabled and their API keys revoked until the resolver returns
    /// them again.
    /// </summary>
    Task<BeaconHostUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken);
}

/// <summary>A person of the host as Beacon stores them.</summary>
/// <param name="ExternalId">
/// The session's <see cref="ClaimTypes.NameIdentifier"/>, which is how Beacon finds the user on every request. Any other
/// value refuses the request.
/// </param>
/// <param name="UserName">The user name, unique in Beacon, at most 100 characters.</param>
/// <param name="Email">The e-mail address, at most 255 characters, or null.</param>
/// <param name="DisplayName">The name other users see, at most 200 characters; the user name when null or blank.</param>
/// <param name="Roles">
/// Every role the host gives the person: <c>Viewer</c>, <c>Editor</c>, and, where the options allow it, <c>Admin</c> and
/// the functional roles by the name each permission is mapped to. Any other name gives nothing. A role left out is taken
/// away when the resolver gave it; a role assigned in Beacon stays.
/// </param>
public sealed record BeaconHostUser(
    string ExternalId,
    string UserName,
    string? Email,
    string? DisplayName,
    IReadOnlyCollection<string> Roles);
