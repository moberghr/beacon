using Beacon.Core.Models.UserManagement;

namespace Beacon.Core.Services;

/// <summary>
/// Service for managing predefined roles.
/// </summary>
public interface IRoleService
{
    /// <summary>
    /// Gets all available roles.
    /// </summary>
    Task<List<BeaconRoleData>> GetRolesAsync(CancellationToken ct = default);

    /// <summary>
    /// Seeds the system roles (Admin, Editor, Viewer and the functional roles) that don't exist. Migration
    /// (<c>UseBeacon</c>, the standalone migrators) does the same, so a host that migrates that way need not call this.
    /// </summary>
    Task SeedSystemRolesAsync(CancellationToken ct = default);
}
