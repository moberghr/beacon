using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;

namespace Beacon.Core.Services;

/// <summary>
/// Adds the built-in roles and the functional roles (under the names the permissions are mapped to,
/// <c>Beacon:Authorization:Roles</c>) that are missing: as the last step of migration (<c>UseBeacon</c>, the standalone
/// migrators), so they exist before the first request, and wherever roles are about to be used. Names are compared
/// ignoring case. A role that already has a functional role's name but is not one (created by someone, or at another
/// level) is left as it is and grants nothing; that is logged with its id. Each role is added in its own context and save,
/// so one lost to a concurrent seeding (a unique name) does not keep the others out; a role still missing after that is
/// logged. Nothing is written when no role is missing.
/// </summary>
internal static class SystemRoleSeeder
{
    private static readonly IReadOnlyDictionary<string, string> FunctionalRoleDescriptions = new Dictionary<string, string>
    {
        [BeaconPermissions.Approver] = "Approves and rejects query changes. Grants no access to project data.",
        [BeaconPermissions.Auditor] = "Reads the MCP audit, the MCP and admin settings and every user's API keys. Grants no access to project data.",
        [BeaconPermissions.SecurityAdmin] = "Changes the MCP and admin settings (not the LLM connection), recipients, MCP tool publishing and repository tokens. Grants no access to project data.",
        [BeaconPermissions.UserAdmin] = "Manages users, their API keys, resource owners and project members, except Admins and functional roles. Grants no access to project data.",
        [BeaconPermissions.DataSourceAdmin] = "Creates, tests and deletes data sources and links any data source into a project. Grants no access to project data.",
        [BeaconPermissions.MigrationOperator] = "Runs data migration between data sources the user may run and write. Grants no access to project data."
    };

    public static async Task SeedAsync(
        Func<CancellationToken, Task<BeaconContext>> createContext,
        RoleMappingOptions mapping,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        List<ExistingRole> existing;
        await using (var context = await createContext(cancellationToken))
        {
            existing = await ExistingRoles(context).ToListAsync(cancellationToken);
        }

        foreach (var role in MissingRoles(existing, mapping, logger))
        {
            await using var context = await createContext(cancellationToken);
            context.Roles.Add(role);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
            {
                await using var reread = await createContext(cancellationToken);
                NoteIfStillMissing(await ExistingRoles(reread).ToListAsync(cancellationToken), role, mapping, logger);
            }
        }
    }

    /// <summary><see cref="SeedAsync"/> for <c>UseBeacon</c>, which is synchronous.</summary>
    public static void Seed(Func<BeaconContext> createContext, RoleMappingOptions mapping, ILogger logger)
    {
        List<ExistingRole> existing;
        using (var context = createContext())
        {
            existing = ExistingRoles(context).ToList();
        }

        foreach (var role in MissingRoles(existing, mapping, logger))
        {
            using var context = createContext();
            context.Roles.Add(role);
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
            {
                using var reread = createContext();
                NoteIfStillMissing(ExistingRoles(reread).ToList(), role, mapping, logger);
            }
        }
    }

    private static IQueryable<ExistingRole> ExistingRoles(BeaconContext context)
    {
        return context.Roles
            .Select(x =>
                new ExistingRole(x.Id, x.Name, x.IsSystemRole, x.Level));
    }

    private static List<BeaconRole> MissingRoles(List<ExistingRole> existingRoles, RoleMappingOptions mapping, ILogger logger)
    {
        var missing = BuiltInRoles()
            .Where(x => Find(existingRoles, x.Name) == null)
            .ToList();

        foreach (var permission in BeaconPermissions.All)
        {
            var name = mapping.RoleNameFor(permission);
            var existing = Find(existingRoles, name);
            if (existing == null)
            {
                missing.Add(new BeaconRole
                {
                    Name = name,
                    Description = FunctionalRoleDescriptions[permission],
                    IsSystemRole = true,
                    Level = RoleService.RoleLevels.Functional
                });
                continue;
            }

            if (!existing.IsSystemRole || existing.Level != RoleService.RoleLevels.Functional)
            {
                logger.LogWarning(
                    "Role {RoleId} has the name of the {Permission} role but is not a functional role, so it grants nothing; rename it, or map the permission to another role name (Beacon:Authorization:Roles)",
                    existing.Id,
                    permission);
            }
        }

        return missing;
    }

    private static List<BeaconRole> BuiltInRoles()
    {
        return
        [
            new BeaconRole
            {
                Name = RoleService.RoleNames.Admin,
                Description = "Full administrative access. Can manage users, roles, and all system settings.",
                IsSystemRole = true,
                Level = RoleService.RoleLevels.Admin
            },
            new BeaconRole
            {
                Name = RoleService.RoleNames.Editor,
                Description = "Can create, edit, and delete queries, subscriptions, and data sources.",
                IsSystemRole = true,
                Level = RoleService.RoleLevels.Editor
            },
            new BeaconRole
            {
                Name = RoleService.RoleNames.Viewer,
                Description = "Read-only access to view queries, subscriptions, and notifications.",
                IsSystemRole = true,
                Level = RoleService.RoleLevels.Viewer
            }
        ];
    }

    // A unique violation is a concurrent seeding, or a collation that takes two names for one: the role may be missing
    // after all.
    private static void NoteIfStillMissing(List<ExistingRole> existingRoles, BeaconRole role, RoleMappingOptions mapping, ILogger logger)
    {
        if (Find(existingRoles, role.Name) == null)
        {
            logger.LogWarning("The {Role} role could not be added and is still missing", mapping.PermissionOfRole(role.Name) ?? role.Name);
        }
    }

    private static ExistingRole? Find(List<ExistingRole> roles, string name)
    {
        return roles
            .Where(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    private sealed record ExistingRole(int Id, string Name, bool IsSystemRole, int Level);
}
