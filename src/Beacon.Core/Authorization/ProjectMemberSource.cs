namespace Beacon.Core.Authorization;

/// <summary>
/// Where a project member row came from. Only <see cref="IdentityProvider"/> rows are written, changed or removed by
/// the identity-provider access mappings (<c>Beacon:Mcp:Callers:Users:AccessMappings</c>); a row a person added or
/// changed is <see cref="Manual"/> and is never touched by them.
/// </summary>
public enum ProjectMemberSource
{
    Manual = 0,
    IdentityProvider = 1
}
