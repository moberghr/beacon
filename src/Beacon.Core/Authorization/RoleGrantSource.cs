namespace Beacon.Core.Authorization;

/// <summary>
/// Where a user's global role row came from. Only <see cref="IdentityProvider"/> rows are written or removed by the
/// identity-provider access mappings (<c>Beacon:Mcp:Callers:Users:AccessMappings</c>); every other grant is
/// <see cref="Manual"/>.
/// </summary>
public enum RoleGrantSource
{
    Manual = 0,
    IdentityProvider = 1
}
