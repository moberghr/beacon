using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Services;

namespace Beacon.Core.Authentication;

/// <summary>A stored role, as the plan judges it.</summary>
internal sealed record HostRole(int Id, string Name, bool IsSystemRole, int Level);

/// <summary>A role the user holds and where it came from.</summary>
internal sealed record HeldHostRole(HostRole Role, RoleGrantSource Source);

/// <summary>
/// The role rows a host user's synchronization writes. Pure, so the rules are tested here.
/// <list type="bullet">
/// <item>Only <see cref="RoleGrantSource.Host"/> rows are ever removed; a role held through any other row is not given again.</item>
/// <item>Viewer and Editor are given as named. Admin and the functional roles only where the options allow them.</item>
/// <item>While the approval workflow reviews grants of the Admin role it is never added; a row given before stays while the
/// host still names the role, so turning the review on does not take the reviewers away.</item>
/// <item>With separation of duties on, functional roles that would give a conflicting pair are all left out.</item>
/// <item>Any other name gives nothing.</item>
/// </list>
/// </summary>
/// <param name="Withheld">How many of the named roles are not given.</param>
internal sealed record HostUserRolePlan(IReadOnlyList<HostRole> ToAdd, IReadOnlyList<HostRole> ToRemove, int Withheld)
{
    public bool ChangesRoles => ToAdd.Count > 0 || ToRemove.Count > 0;

    public static HostUserRolePlan Compute(
        IEnumerable<string> names,
        IReadOnlyList<HostRole> stored,
        IReadOnlyList<HeldHostRole> held,
        HostUserResolverOptions options,
        RoleMappingOptions mapping,
        bool reviewsAdminGrants)
    {
        var requested = Normalized(names);
        var given = new List<HostRole>();
        var functional = new List<HostRole>();
        foreach (var role in requested.Select(x => Find(x, stored, mapping)).OfType<HostRole>())
        {
            if (role.Name == RoleService.RoleNames.Admin)
            {
                var alreadyHeld = held.Any(x => x.Role.Id == role.Id);
                if (options.AllowAdminRole && (!reviewsAdminGrants || alreadyHeld))
                {
                    given.Add(role);
                }
            }
            else if (role.Level != RoleService.RoleLevels.Functional)
            {
                given.Add(role);
            }
            else if (options.AllowFunctionalRoles)
            {
                functional.Add(role);
            }
        }

        if (!Conflicts(functional, held, mapping))
        {
            given.AddRange(functional);
        }

        var givenIds = given
            .Select(x => x.Id)
            .ToHashSet();

        return new HostUserRolePlan(
            given
                .Where(x => held.All(y => y.Role.Id != x.Id))
                .ToList(),
            held
                .Where(x => x.Source == RoleGrantSource.Host)
                .Where(x => !givenIds.Contains(x.Role.Id))
                .Select(x => x.Role)
                .ToList(),
            requested.Count - given.Count);
    }

    /// <summary>
    /// True when a named role Beacon knows (a built-in one, or a functional one) has no stored row yet: the system roles are
    /// still to be seeded.
    /// </summary>
    public static bool NeedsSeeding(IEnumerable<string> names, IReadOnlyList<HostRole> stored, RoleMappingOptions mapping)
    {
        return Normalized(names)
            .Select(x => CanonicalName(x, mapping))
            .OfType<string>()
            .Any(x => stored.All(y => !string.Equals(y.Name, x, StringComparison.OrdinalIgnoreCase)));
    }

    private static List<string> Normalized(IEnumerable<string> names)
    {
        return names
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // The stored role behind a name: Beacon's own built-in and functional roles only, never one someone created.
    private static HostRole? Find(string name, IReadOnlyList<HostRole> stored, RoleMappingOptions mapping)
    {
        var builtIn = BuiltIn(name);
        if (builtIn != null)
        {
            return stored.FirstOrDefault(x => x.IsSystemRole && x.Name == builtIn);
        }

        var permission = mapping.PermissionOfRole(name);

        return permission == null
            ? null
            : stored.FirstOrDefault(x => mapping.PermissionOfStoredRole(x.Name, x.IsSystemRole, x.Level) == permission);
    }

    private static string? CanonicalName(string name, RoleMappingOptions mapping)
    {
        return BuiltIn(name) ?? (mapping.PermissionOfRole(name) is { } permission ? mapping.RoleNameFor(permission) : null);
    }

    private static string? BuiltIn(string name)
    {
        return new[] { RoleService.RoleNames.Viewer, RoleService.RoleNames.Editor, RoleService.RoleNames.Admin }
            .FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
    }

    // What the user would hold: the functional roles named now and those held through rows the resolver does not write.
    private static bool Conflicts(List<HostRole> functional, IReadOnlyList<HeldHostRole> held, RoleMappingOptions mapping)
    {
        if (!mapping.SeparationOfDuties.Enabled || functional.Count == 0)
        {
            return false;
        }

        var permissions = held
            .Where(x => x.Source != RoleGrantSource.Host)
            .Select(x => x.Role)
            .Concat(functional)
            .Select(x => mapping.PermissionOfStoredRole(x.Name, x.IsSystemRole, x.Level))
            .OfType<string>()
            .ToHashSet();

        return BeaconPermissions.FirstConflict(permissions) != null;
    }
}
