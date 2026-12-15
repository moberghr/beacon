using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Services;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.ExternalAccess;

[TestFixture]
public class ExternalAccessPlanTests
{
    private const McpMembershipManagement Additive = McpMembershipManagement.Additive;
    private const McpMembershipManagement Managed = McpMembershipManagement.Managed;

    private static readonly ExternalAccessRoleRow ManualViewer = new(1, "Viewer", RoleService.RoleLevels.Viewer, RoleGrantSource.Manual);
    private static readonly ExternalAccessRoleRow ManualEditor = new(2, "Editor", RoleService.RoleLevels.Editor, RoleGrantSource.Manual);
    private static readonly ExternalAccessRoleRow MappedEditor = new(2, "Editor", RoleService.RoleLevels.Editor, RoleGrantSource.IdentityProvider);
    private static readonly ExternalAccessRoleRow MappedViewer = new(1, "Viewer", RoleService.RoleLevels.Viewer, RoleGrantSource.IdentityProvider);
    private static readonly ExternalAccessRoleRow Admin = new(3, "Admin", RoleService.RoleLevels.Admin, RoleGrantSource.Manual);
    private static readonly ExternalAccessRoleRow Approver = new(9, "Approver", RoleService.RoleLevels.Functional, RoleGrantSource.Manual);

    [Test]
    public void GrantOf_TakesTheHighestRoleOverTheMatchedKeys_AndIgnoresUnmatchedOnes()
    {
        var users = Users(
            ("readers", "Viewer", [(7, "Viewer"), (8, "Viewer")]),
            ("group-1", "Editor", [(7, "Editor")]),
            ("unmatched", null, [(99, "Editor")]));

        var matched = ExternalAccessMappings.MatchedKeys(users, Set("readers"), Set("group-1"));
        var grant = ExternalAccessMappings.GrantOf(users, matched);

        matched.Should().Equal("group-1", "readers");
        grant.GlobalRole.Should().Be("Editor");
        grant.Projects.Should().BeEquivalentTo(new Dictionary<int, ProjectRole> { [7] = ProjectRole.Editor, [8] = ProjectRole.Viewer });
    }

    [Test]
    public void GrantOf_LeavesOutWhatTheValidatorRefuses()
    {
        var users = Users(("k", "Admin", [(7, "ProjectAdmin"), (0, "Viewer"), (8, "editor")]));

        var grant = ExternalAccessMappings.GrantOf(users, ["k"]);

        grant.GlobalRole.Should().BeNull();
        grant.Projects.Should().BeEquivalentTo(new Dictionary<int, ProjectRole> { [8] = ProjectRole.Editor });
    }

    [Test]
    public void ANewUser_GetsTheMappedRoleAndMembers()
    {
        var plan = Compute(Additive, Grant("Editor", (7, ProjectRole.Editor), (8, ProjectRole.Viewer)), [ManualViewer], []);

        plan.RoleToAdd.Should().Be("Editor");
        plan.RolesToRemove.Should().BeEmpty();
        plan.MembersToAdd.Should().Equal(
            new ExternalAccessMemberChange(7, null, ProjectRole.Editor),
            new ExternalAccessMemberChange(8, null, ProjectRole.Viewer));
    }

    [Test]
    public void AMappingToTheDefaultRole_WritesNothing_TheDefaultRoleIsTheFloor()
    {
        var plan = Compute(Managed, Grant("Viewer"), [ManualViewer], []);

        plan.IsEmpty.Should().BeTrue();
    }

    [Test]
    public void Managed_RemovesOnlyTheRoleItAdded_NeverTheManualOne()
    {
        var plan = Compute(Managed, Grant(null), [ManualViewer, MappedEditor, Approver], []);

        plan.RolesToRemove.Should().Equal(MappedEditor);
        plan.RoleToAdd.Should().BeNull();
        plan.LevelAfter([ManualViewer, MappedEditor, Approver]).Should().Be(RoleService.RoleLevels.Viewer);
    }

    [Test]
    public void Managed_LoweringTheMappedRole_RemovesTheHigherRowAndAddsTheLowerOnlyWhenNothingKeptCoversIt()
    {
        Compute(Managed, Grant("Viewer"), [MappedEditor], []).Should().Match<ExternalAccessPlan>(x =>
            x.RoleToAdd == "Viewer" && x.RolesToRemove.Single() == MappedEditor);
        Compute(Managed, Grant("Viewer"), [ManualViewer, MappedEditor], []).Should().Match<ExternalAccessPlan>(x =>
            x.RoleToAdd == null && x.RolesToRemove.Single() == MappedEditor);
    }

    [Test]
    public void Additive_NeverRemovesOrLowers()
    {
        var members = new[] { Member(7, ProjectRole.Editor, mapped: true), Member(8, ProjectRole.Viewer, mapped: true) };

        var plan = Compute(Additive, Grant(null, (7, ProjectRole.Viewer)), [ManualViewer, MappedEditor], members);

        plan.IsEmpty.Should().BeTrue();
    }

    [Test]
    public void AManualRole_IsNeverRemoved_AndAHigherManualRoleMeansNothingIsAdded()
    {
        var plan = Compute(Managed, Grant("Viewer"), [ManualEditor], []);

        plan.IsEmpty.Should().BeTrue();
    }

    [Test]
    public void AManualMemberRow_Stands_WhateverTheMappingSays()
    {
        var members = new[] { Member(7, ProjectRole.Viewer, mapped: false), Member(8, ProjectRole.ProjectAdmin, mapped: false), Member(9, ProjectRole.Editor, mapped: false) };

        var plan = Compute(Managed, Grant(null, (7, ProjectRole.Editor), (8, ProjectRole.Viewer)), [ManualViewer], members);

        plan.IsEmpty.Should().BeTrue("a manual row is neither raised, lowered nor removed, and nothing is added beside it");
    }

    [Test]
    public void ItsOwnMemberRows_AreRaisedInBothModes_AndLoweredOrRemovedOnlyInManaged()
    {
        var members = new[] { Member(7, ProjectRole.Viewer, mapped: true), Member(8, ProjectRole.Editor, mapped: true), Member(9, ProjectRole.Viewer, mapped: true) };
        var grant = Grant(null, (7, ProjectRole.Editor), (8, ProjectRole.Viewer));

        var additive = Compute(Additive, grant, [ManualViewer], members);
        var managed = Compute(Managed, grant, [ManualViewer], members);

        additive.MembersToChange.Should().Equal(new ExternalAccessMemberChange(7, ProjectRole.Viewer, ProjectRole.Editor));
        additive.MembersToRemove.Should().BeEmpty();
        managed.MembersToChange.Should().Equal(
            new ExternalAccessMemberChange(7, ProjectRole.Viewer, ProjectRole.Editor),
            new ExternalAccessMemberChange(8, ProjectRole.Editor, ProjectRole.Viewer));
        managed.MembersToRemove.Should().Equal(Member(9, ProjectRole.Viewer, mapped: true));
    }

    [Test]
    public void AnAdmin_IsLeftAloneEntirely()
    {
        var plan = ExternalAccessPlan.Compute(
            Managed,
            Grant("Viewer", (7, ProjectRole.Viewer)),
            isAdmin: true,
            [Admin, MappedEditor],
            [Member(9, ProjectRole.Viewer, mapped: true)],
            reconcileMembers: true,
            new HashSet<int> { 7 });

        plan.IsEmpty.Should().BeTrue();
    }

    [Test]
    public void AFunctionalRole_IsNeverTouched_AndDoesNotCountAsAGlobalRole()
    {
        var plan = Compute(Managed, Grant("Viewer"), [Approver], []);

        plan.RoleToAdd.Should().Be("Viewer");
        plan.RolesToRemove.Should().BeEmpty();
    }

    [Test]
    public void AMappedProjectThatDoesNotExist_IsSkipped()
    {
        var plan = ExternalAccessPlan.Compute(
            Additive,
            Grant(null, (7, ProjectRole.Viewer), (404, ProjectRole.Viewer)),
            isAdmin: false,
            [ManualViewer],
            [],
            reconcileMembers: true,
            new HashSet<int> { 7 });

        plan.MembersToAdd.Should().Equal(new ExternalAccessMemberChange(7, null, ProjectRole.Viewer));
        plan.SkippedProjectIds.Should().Equal(404);
    }

    [Test]
    public void WhereBeaconDoesNotManageMembership_OnlyTheGlobalRoleIsPlanned()
    {
        var plan = ExternalAccessPlan.Compute(
            Managed,
            Grant("Editor", (7, ProjectRole.Viewer)),
            isAdmin: false,
            [ManualViewer],
            [],
            reconcileMembers: false,
            new HashSet<int>());

        plan.RoleToAdd.Should().Be("Editor");
        plan.MembersToAdd.Should().BeEmpty();
        plan.SkippedProjectIds.Should().BeEmpty();
    }

    [Test]
    public void Off_PlansNothing()
    {
        Compute(McpMembershipManagement.Off, Grant("Editor", (7, ProjectRole.Editor)), [ManualViewer], []).IsEmpty.Should().BeTrue();
    }

    [Test]
    public void NamesProjectAndRole_LookAtEveryConfiguredMapping_NotOnlyMatchedOnes()
    {
        var users = Users(("a", "editor", [(7, "Viewer")]));

        ExternalAccessMappings.NamesProject(users, 7).Should().BeTrue();
        ExternalAccessMappings.NamesProject(users, 8).Should().BeFalse();
        ExternalAccessMappings.NamesGlobalRole(users, "Editor").Should().BeTrue();
        ExternalAccessMappings.NamesGlobalRole(users, "Viewer").Should().BeFalse();
    }

    [Test]
    public void ConfigurationStamp_ChangesWithTheModeAndTheMappings_AndCarriesNoKey()
    {
        var users = Users(("secret-group", "Viewer", [(7, "Viewer")]));
        var before = ExternalAccessMappings.ConfigurationStamp(users);

        users.AccessMappings["secret-group"].Projects["7"] = "Editor";
        var afterMapping = ExternalAccessMappings.ConfigurationStamp(users);
        users.ManageMembership = Managed;
        var afterMode = ExternalAccessMappings.ConfigurationStamp(users);

        new[] { before, afterMapping, afterMode }.Should().OnlyHaveUniqueItems();
        before.Should().NotContain("secret-group");
    }

    private static ExternalAccessPlan Compute(
        McpMembershipManagement mode,
        ExternalAccessGrant grant,
        ExternalAccessRoleRow[] roles,
        ExternalAccessMemberRow[] members)
    {
        return ExternalAccessPlan.Compute(mode, grant, isAdmin: false, roles, members, reconcileMembers: true, grant.Projects.Keys.ToHashSet());
    }

    private static ExternalAccessGrant Grant(string? globalRole, params (int ProjectId, ProjectRole Role)[] projects)
    {
        return new ExternalAccessGrant(globalRole, projects.ToDictionary(x => x.ProjectId, x => x.Role));
    }

    private static ExternalAccessMemberRow Member(int projectId, ProjectRole role, bool mapped)
    {
        return new ExternalAccessMemberRow(projectId, role, mapped ? ProjectMemberSource.IdentityProvider : ProjectMemberSource.Manual);
    }

    private static HashSet<string> Set(params string[] values)
    {
        return values.ToHashSet();
    }

    private static McpUserCallerOptions Users(params (string Key, string? GlobalRole, (int ProjectId, string Role)[] Projects)[] mappings)
    {
        return new McpUserCallerOptions
        {
            ManageMembership = Additive,
            AccessMappings = mappings.ToDictionary(
                x => x.Key,
                x => new McpAccessMappingOptions
                {
                    GlobalRole = x.GlobalRole,
                    Projects = x.Projects.ToDictionary(y => y.ProjectId.ToString(), y => y.Role)
                })
        };
    }
}
