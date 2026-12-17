using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Models;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.ExternalAccess;

/// <summary>What a person may change by hand on a member row or role the access mappings wrote.</summary>
[TestFixture]
public class ExternalAccessHandRulesTests
{
    private const ProjectMemberSource Mapped = ProjectMemberSource.IdentityProvider;
    private const int Sales = 7;
    private const int Finance = 8;

    [TestCase(McpMembershipManagement.Off, true)]
    [TestCase(McpMembershipManagement.Additive, true)]
    [TestCase(McpMembershipManagement.Managed, false)]
    public void AMappedMembersRole_IsChangedByHand_ExceptInManagedMode(McpMembershipManagement mode, bool allowed)
    {
        ExternalAccessHandRules.MayChangeMemberRole(Users(mode), Mapped).Should().Be(allowed);
        ExternalAccessHandRules.MayChangeMemberRole(Users(mode), ProjectMemberSource.Manual).Should().BeTrue("a manual row is never held");
    }

    [TestCase(McpMembershipManagement.Off, Sales, true)]
    [TestCase(McpMembershipManagement.Additive, Sales, false)]
    [TestCase(McpMembershipManagement.Managed, Sales, false)]
    [TestCase(McpMembershipManagement.Additive, Finance, true)]
    [TestCase(McpMembershipManagement.Managed, Finance, true)]
    public void AMappedMember_IsRemovedByHand_OnlyOnceNoMappingNamesTheProject(McpMembershipManagement mode, int projectId, bool allowed)
    {
        ExternalAccessHandRules.MayRemoveMember(Users(mode), Mapped, projectId).Should().Be(allowed);
        ExternalAccessHandRules.MayRemoveMember(Users(mode), ProjectMemberSource.Manual, projectId).Should().BeTrue();
    }

    [Test]
    public void TheRefusals_AreConflicts_AndSayWhereToChangeIt()
    {
        var change = () => ExternalAccessHandRules.EnsureMayChangeMemberRole(Users(McpMembershipManagement.Managed), Mapped);
        var removal = () => ExternalAccessHandRules.EnsureMayRemoveMember(Users(McpMembershipManagement.Additive), Mapped, Sales);

        change.Should().Throw<BeaconConflictException>().WithMessage("*identity provider*");
        removal.Should().Throw<BeaconConflictException>().WithMessage("*granted again*");
    }

    [Test]
    public void TheProtectedGlobalRoles_AreThoseAMappingGives_WhileTheModeIsOn()
    {
        ExternalAccessHandRules.ProtectedGlobalRoles(Users(McpMembershipManagement.Managed)).Should().Equal("Editor");
        ExternalAccessHandRules.ProtectedGlobalRoles(Users(McpMembershipManagement.Off)).Should().BeEmpty();
        ExternalAccessHandRules.ProtectedGlobalRoles(null).Should().BeEmpty();
    }

    [TestCase(McpMembershipManagement.Additive)]
    [TestCase(McpMembershipManagement.Managed)]
    public void ARemovalAnyway_IsHeldByNoHandRule(McpMembershipManagement mode)
    {
        ExternalAccessHandRules.MayRemoveMember(Users(mode), Mapped, Sales, forced: true).Should().BeTrue();
        ExternalAccessHandRules.ProtectedGlobalRoles(Users(mode), forced: true).Should().BeEmpty();
        ExternalAccessHandRules.MayRemoveMember(Users(mode), Mapped, Sales).Should().BeFalse("unforced, the rule still holds");
    }

    [Test]
    public void ARemovalAnyway_IsAnAdminsAlone()
    {
        var actor = new BeaconActor("ext-ada", false) { Kind = BeaconPrincipalKind.User, BeaconUserId = 3, IsActiveUser = true };

        var byAdmin = () => ExternalAccessHandRules.EnsureMayForce(BeaconPermissionSet.Admin, actor, NullLogger.Instance, "project membership", Sales);
        var byUserAdmin = () => ExternalAccessHandRules.EnsureMayForce(
            new BeaconPermissionSet(false, new HashSet<string> { BeaconPermissions.UserAdmin }),
            actor,
            NullLogger.Instance,
            "project membership",
            Sales);
        var byNobody = () => ExternalAccessHandRules.EnsureMayForce(BeaconPermissionSet.None, actor, NullLogger.Instance, "user roles", 8);

        byAdmin.Should().NotThrow();
        byUserAdmin.Should().Throw<BeaconForbiddenException>().WithMessage(ExternalAccessHandRules.ForceMessage);
        byNobody.Should().Throw<BeaconForbiddenException>();
    }

    [Test]
    public async Task WithTheModeOff_TheMembersSourceIsNotRead()
    {
        using var context = NpgsqlTestContext.Create();

        var source = await ExternalAccessHandRules.MemberSourceAsync(context, Users(McpMembershipManagement.Off), Sales, 3, CancellationToken.None);

        source.Should().Be(ProjectMemberSource.Manual, "no query ran: the test context has no database");
    }

    [Test]
    public void MemberSource_Translates()
    {
        using var postgres = NpgsqlTestContext.Create();
        using var sqlServer = SqlServerTestContext.Create();

        var postgresSql = postgres.ProjectMembers.Where(x => x.ProjectId == Sales).Where(x => x.UserId == 3).Select(x => x.Source).ToQueryString();
        var sqlServerSql = sqlServer.ProjectMembers.Where(x => x.ProjectId == Sales).Where(x => x.UserId == 3).Select(x => x.Source).ToQueryString();

        postgresSql.Should().Contain("p.source").And.Contain("project_members");
        sqlServerSql.Should().Contain("[p].[Source]").And.Contain("[ProjectMembers]");
    }

    private static McpUserCallerOptions Users(McpMembershipManagement mode)
    {
        return new McpUserCallerOptions
        {
            ManageMembership = mode,
            AccessMappings = new Dictionary<string, McpAccessMappingOptions>
            {
                ["Beacon.Editors"] = new() { GlobalRole = "Editor", Projects = new Dictionary<string, string> { [Sales.ToString()] = "Editor" } }
            }
        };
    }
}
