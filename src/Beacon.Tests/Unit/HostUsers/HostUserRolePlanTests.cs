using FluentAssertions;
using NUnit.Framework;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Services;

namespace Beacon.Tests.Unit.HostUsers;

/// <summary>Which role rows a host user's synchronization writes, for the names the host's resolver gave.</summary>
[TestFixture]
public class HostUserRolePlanTests
{
    private static readonly HostRole Viewer = new(1, RoleService.RoleNames.Viewer, true, RoleService.RoleLevels.Viewer);
    private static readonly HostRole Editor = new(2, RoleService.RoleNames.Editor, true, RoleService.RoleLevels.Editor);
    private static readonly HostRole Admin = new(3, RoleService.RoleNames.Admin, true, RoleService.RoleLevels.Admin);
    private static readonly HostRole Approver = new(4, "Approver", true, RoleService.RoleLevels.Functional);
    private static readonly HostRole UserAdmin = new(5, "UserAdmin", true, RoleService.RoleLevels.Functional);
    private static readonly HostRole SecurityAdmin = new(6, "SecurityAdmin", true, RoleService.RoleLevels.Functional);
    private static readonly HostRole Custom = new(9, "Reporting", false, RoleService.RoleLevels.Admin);

    private static readonly HostRole[] Stored = [Viewer, Editor, Admin, Approver, UserAdmin, SecurityAdmin, Custom];

    [Test]
    public void ViewerAndEditor_AreGiven_IgnoringCaseBlanksAndRepeats()
    {
        var plan = Plan([" viewer ", "Editor", "EDITOR", " "]);

        plan.ToAdd.Should().Equal(Viewer, Editor);
        plan.ToRemove.Should().BeEmpty();
        plan.Withheld.Should().Be(0);
    }

    [Test]
    public void ByDefault_AdminAndFunctionalRoles_AreNotGiven()
    {
        var plan = Plan(["Viewer", "Admin", "Approver"]);

        plan.ToAdd.Should().Equal(Viewer);
        plan.Withheld.Should().Be(2);
    }

    [Test]
    public void WhereAllowed_AdminAndFunctionalRoles_AreGiven()
    {
        var plan = Plan(["Admin", "Approver"], options: AllowAll());

        plan.ToAdd.Should().Equal(Admin, Approver);
        plan.Withheld.Should().Be(0);
    }

    [Test]
    public void WhileAdminGrantsAreReviewed_AdminIsNeverAdded_WhateverTheOptionSays()
    {
        var plan = Plan(["Viewer", "Admin"], options: AllowAll(), reviewsAdminGrants: true);

        plan.ToAdd.Should().Equal(Viewer);
        plan.Withheld.Should().Be(1);
    }

    [Test]
    public void WhileAdminGrantsAreReviewed_AnAdminRowGivenBefore_StaysWhileTheHostNamesIt()
    {
        HeldHostRole[] held = [new(Admin, RoleGrantSource.Host)];

        Plan(["Admin"], held, AllowAll(), reviewsAdminGrants: true).ChangesRoles.Should().BeFalse();
        Plan([], held, AllowAll(), reviewsAdminGrants: true).ToRemove.Should().Equal(Admin);
    }

    [Test]
    public void AnAdminRowGivenBefore_IsRemoved_OnceTheOptionIsOff()
    {
        var plan = Plan(["Admin"], [new HeldHostRole(Admin, RoleGrantSource.Host)]);

        plan.ToRemove.Should().Equal(Admin);
    }

    [TestCase("Reporting")]
    [TestCase("ProjectAdmin")]
    [TestCase("Nonsense")]
    public void AnyOtherName_GivesNothing(string name)
    {
        var plan = Plan([name], options: AllowAll());

        plan.ChangesRoles.Should().BeFalse("a role someone created is not the resolver's to give, whatever its level");
        plan.Withheld.Should().Be(1);
    }

    [Test]
    public void ACustomRoleNamedLikeABuiltInOne_IsNotGiven()
    {
        var impostor = Editor with { Id = 20, IsSystemRole = false };

        HostUserRolePlan.Compute(["Editor"], [impostor], [], new HostUserResolverOptions(), new RoleMappingOptions(), false)
            .ToAdd.Should().BeEmpty();
    }

    [Test]
    public void OnlyTheResolversOwnRows_AreRemoved()
    {
        HeldHostRole[] held =
        [
            new(Viewer, RoleGrantSource.Host),
            new(Editor, RoleGrantSource.Manual),
            new(Approver, RoleGrantSource.IdentityProvider)
        ];

        Plan([], held).ToRemove.Should().Equal(Viewer);
    }

    [Test]
    public void ARoleHeldThroughAnotherRow_IsNotGivenAgain()
    {
        Plan(["Editor"], [new HeldHostRole(Editor, RoleGrantSource.Manual)]).ChangesRoles.Should().BeFalse();
    }

    [Test]
    public void WithSeparationOfDuties_AConflictingSet_GivesNoFunctionalRole()
    {
        var (first, second) = BeaconPermissions.ConflictingPairs[0];
        var mapping = new RoleMappingOptions();
        mapping.SeparationOfDuties.Enabled = true;
        HostRole[] stored = [Viewer, new(21, first, true, 0), new(22, second, true, 0)];

        var both = HostUserRolePlan.Compute(["Viewer", first, second], stored, [], AllowAll(), mapping, false);
        var withManual = HostUserRolePlan.Compute([first], stored, [new HeldHostRole(stored[2], RoleGrantSource.Manual)], AllowAll(), mapping, false);
        var moved = HostUserRolePlan.Compute([first], stored, [new HeldHostRole(stored[2], RoleGrantSource.Host)], AllowAll(), mapping, false);

        both.ToAdd.Should().Equal(Viewer);
        both.Withheld.Should().Be(2);
        withManual.ToAdd.Should().BeEmpty("the user already holds the other half by hand");
        moved.ToAdd.Should().Equal([stored[1]], "the other half is taken away in the same change");
        moved.ToRemove.Should().Equal(stored[2]);
    }

    [Test]
    public void AFunctionalRole_IsNamedByTheRoleItsPermissionIsMappedTo()
    {
        var mapping = new RoleMappingOptions();
        mapping.Roles.Approver = "Release managers";
        HostRole[] stored = [new(30, "Release managers", true, 0)];

        HostUserRolePlan.Compute(["release managers"], stored, [], AllowAll(), mapping, false)
            .ToAdd.Should().Equal(stored[0]);
    }

    [Test]
    public void SeedingIsNeeded_OnlyWhenAKnownRoleHasNoRow()
    {
        var mapping = new RoleMappingOptions();

        HostUserRolePlan.NeedsSeeding(["viewer"], [], mapping).Should().BeTrue();
        HostUserRolePlan.NeedsSeeding(["viewer", "Approver"], Stored, mapping).Should().BeFalse();
        HostUserRolePlan.NeedsSeeding(["Nonsense"], [], mapping).Should().BeFalse("seeding would not create it");
    }

    private static HostUserResolverOptions AllowAll()
    {
        return new HostUserResolverOptions { AllowAdminRole = true, AllowFunctionalRoles = true };
    }

    private static HostUserRolePlan Plan(
        string[] names,
        HeldHostRole[]? held = null,
        HostUserResolverOptions? options = null,
        bool reviewsAdminGrants = false)
    {
        return HostUserRolePlan.Compute(names, Stored, held ?? [], options ?? new HostUserResolverOptions(), new RoleMappingOptions(), reviewsAdminGrants);
    }
}
