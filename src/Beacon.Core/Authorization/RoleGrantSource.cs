namespace Beacon.Core.Authorization;

/// <summary>
/// Where a user's global role row came from. Only <see cref="IdentityProvider"/> rows are written or removed by the
/// identity-provider access mappings (<c>Beacon:Mcp:Callers:Users:AccessMappings</c>), and only <see cref="Host"/> rows
/// by the host user resolver (<see cref="Authentication.IBeaconHostUserResolver"/>); every other grant is
/// <see cref="Manual"/>.
/// </summary>
public enum RoleGrantSource
{
    Manual = 0,
    IdentityProvider = 1,
    Host = 2
}
