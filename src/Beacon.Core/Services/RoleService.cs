using Microsoft.EntityFrameworkCore;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Models.UserManagement;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.Services;

internal class RoleService(
    IDbContextFactory<BeaconContext> contextFactory,
    IOptions<RoleMappingOptions> roleMapping,
    ILogger<RoleService> logger) : IRoleService
{
    public static class RoleNames
    {
        public const string Admin = "Admin";
        public const string Editor = "Editor";
        public const string Viewer = "Viewer";
    }

    public static class RoleLevels
    {
        public const int Admin = 3;
        public const int Editor = 2;
        public const int Viewer = 1;

        /// <summary>A functional role: it grants its permission, and neither read nor write access to project data.</summary>
        public const int Functional = 0;
    }

    public async Task<List<BeaconRoleData>> GetRolesAsync(CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return await context.Roles
            .OrderByDescending(r => r.Level)
            .Select(r => new BeaconRoleData
            {
                Id = r.Id,
                Name = r.Name,
                Description = r.Description,
                IsSystemRole = r.IsSystemRole,
                Level = r.Level
            })
            .ToListAsync(ct);
    }

    /// <summary>Adds the system roles that are missing, as migration does (<see cref="SystemRoleSeeder"/>).</summary>
    public Task SeedSystemRolesAsync(CancellationToken ct = default)
    {
        return SystemRoleSeeder.SeedAsync(contextFactory.CreateDbContextAsync, roleMapping.Value, logger, ct);
    }
}
