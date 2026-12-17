using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.ExternalAccess;

/// <summary>
/// The reconciler against stored rows served from lists (§4.7: no database): what it writes for a token's roles and
/// groups, what it leaves alone, and its events. The rules themselves are in <see cref="ExternalAccessPlanTests"/>.
/// </summary>
[TestFixture]
public class ExternalAccessReconcilerTests
{
    private const int Ada = 11;
    private const int Ben = 12;
    private const int ViewerRole = 1;
    private const int EditorRole = 2;
    private const int AdminRole = 3;
    private const int Sales = 7;
    private const int Finance = 8;

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Off_WritesNothing()
    {
        var world = new World(McpMembershipManagement.Off);

        var result = await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        result.Should().Be(ExternalAccessResult.NotApplicable);
        world.SaveCount.Should().Be(0);
        world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task AMatchedAppRole_GivesTheGlobalRoleAndTheMemberships_MarkedAsFromTheIdentityProvider()
    {
        var world = new World(McpMembershipManagement.Additive);

        var result = await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        result.Should().Be(ExternalAccessResult.Reconciled);
        world.Saved.OfType<BeaconUserRole>().Should().ContainSingle()
            .Which.Should().Match<BeaconUserRole>(x => x.UserId == Ada && x.RoleId == EditorRole && x.Source == RoleGrantSource.IdentityProvider);
        world.Saved.OfType<ProjectMember>().Should().ContainSingle()
            .Which.Should().Match<ProjectMember>(x => x.UserId == Ada && x.ProjectId == Sales && x.Role == ProjectRole.Editor && x.Source == ProjectMemberSource.IdentityProvider);
        world.User(Ada).SecurityStamp.Should().NotBe("before", "a role change signs the user's sessions out");
        world.User(Ada).ExternalAccessTokenIssuedAt.Should().Be(Now.UtcDateTime);
        world.SaveCount.Should().Be(1);
    }

    [Test]
    public async Task ItsEvents_AreTheSystems_AndCarryIdsCodesAndCountsOnly()
    {
        var world = new World(McpMembershipManagement.Additive);

        await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        world.Audit.Events.Select(x => x.Action).Should().Equal(SecurityAuditActions.RolesChanged, SecurityAuditActions.MemberAdded);
        world.Audit.Events.Should().OnlyContain(x => x.ActorKind == SecurityAuditActorKinds.System);
        world.Audit.Events.Should().OnlyContain(x => x.DetailsJson!.Contains("\"source\":\"idp_mapping\"") && x.DetailsJson.Contains("\"matchedMappings\":1"));
        world.Audit.Events.Should().OnlyContain(x => !x.DetailsJson!.Contains("Beacon.Editors") && !x.DetailsJson.Contains("ada"));
        world.Audit.Events[1].ProjectId.Should().Be(Sales);
    }

    [Test]
    public async Task ASecondCallWithTheSameToken_ChangesNothingMore_AndKeepsTheStamp()
    {
        var world = new World(McpMembershipManagement.Managed);
        await world.ReconcileAsync(roles: ["Beacon.Editors"]);
        world.Commit();
        var stamp = world.User(Ada).SecurityStamp;
        var events = world.Audit.Events.Count;

        await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        world.User(Ada).SecurityStamp.Should().Be(stamp);
        world.Audit.Events.Should().HaveCount(events);
        world.UserRoles.Count(x => x.UserId == Ada).Should().Be(2);
        world.Members.Count(x => x.UserId == Ada).Should().Be(1);
    }

    [Test]
    public async Task Managed_WhenTheTokenNoLongerCarriesTheRole_RemovesItsOwnRowsOnly()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.Hold(Ada, EditorRole, RoleGrantSource.IdentityProvider);
        world.Member(Ada, Sales, ProjectRole.Editor, ProjectMemberSource.IdentityProvider);
        world.Member(Ada, Finance, ProjectRole.Viewer, ProjectMemberSource.Manual);

        await world.ReconcileAsync(roles: []);

        world.UserRoles.Where(x => x.UserId == Ada).Select(x => x.RoleId).Should().Equal(ViewerRole);
        world.Members.Where(x => x.UserId == Ada).Select(x => x.ProjectId).Should().Equal(Finance);
        world.Audit.Events.Select(x => x.Action).Should().Equal(SecurityAuditActions.RolesChanged, SecurityAuditActions.MemberRemoved);
    }

    [Test]
    public async Task Additive_WhenTheTokenNoLongerCarriesTheRole_RemovesNothing()
    {
        var world = new World(McpMembershipManagement.Additive);
        world.Hold(Ada, EditorRole, RoleGrantSource.IdentityProvider);
        world.Member(Ada, Sales, ProjectRole.Editor, ProjectMemberSource.IdentityProvider);

        await world.ReconcileAsync(roles: []);

        world.UserRoles.Count(x => x.UserId == Ada).Should().Be(2);
        world.Members.Should().ContainSingle(x => x.UserId == Ada);
        world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task Managed_WithoutAGroupsClaim_RemovesNothing_ButStillAdds()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.Member(Ada, Finance, ProjectRole.Viewer, ProjectMemberSource.IdentityProvider);

        await world.ReconcileAsync(roles: ["Beacon.Editors"], groupsKnown: false);

        world.Members.Should().ContainSingle(x => x.ProjectId == Finance, "a token without its groups cannot show that a group was left");
        world.Saved.OfType<ProjectMember>().Should().ContainSingle(x => x.ProjectId == Sales);
    }

    [Test]
    public async Task AnAdmin_IsNeverChanged()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.Hold(Ada, AdminRole, RoleGrantSource.Manual);
        world.Member(Ada, Finance, ProjectRole.Viewer, ProjectMemberSource.IdentityProvider);

        await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        world.Saved.Should().BeEmpty();
        world.Members.Should().ContainSingle(x => x.UserId == Ada);
        world.User(Ada).SecurityStamp.Should().Be("before");
        world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task ASuperAdmin_WithoutTheAdminRole_IsNeverChanged()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.DropRoles(Ada);
        world.User(Ada).IsSuperAdmin = true;

        await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        world.Saved.Should().BeEmpty();
        world.User(Ada).SecurityStamp.Should().Be("before");
        world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task AUserWithoutAnyRole_GetsTheMappedViewerRole()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.DropRoles(Ada);

        var result = await world.ReconcileAsync(roles: ["Beacon.Readers"]);

        result.Should().Be(ExternalAccessResult.Reconciled);
        var added = world.Saved.OfType<BeaconUserRole>().Should().ContainSingle().Subject;
        added.Should().BeEquivalentTo(new { UserId = Ada, RoleId = ViewerRole, Source = RoleGrantSource.IdentityProvider }, x => x.ExcludingMissingMembers());
        world.User(Ada).SecurityStamp.Should().NotBe("before");
    }

    [Test]
    public async Task AnOlderToken_ThanTheOneLastApplied_ChangesNothing()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.User(Ada).ExternalAccessTokenIssuedAt = Now.UtcDateTime;
        world.Hold(Ada, EditorRole, RoleGrantSource.IdentityProvider);

        var result = await world.ReconcileAsync(roles: [], issuedAt: Now.AddMinutes(-10));

        result.Should().Be(ExternalAccessResult.OlderToken);
        world.UserRoles.Count(x => x.UserId == Ada).Should().Be(2);
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task ATokenWithoutAnIssueTime_ChangesNothing()
    {
        var world = new World(McpMembershipManagement.Managed);

        var result = await world.ReconcileAsync(roles: ["Beacon.Editors"], noIssueTime: true);

        result.Should().Be(ExternalAccessResult.OlderToken);
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task WhereBeaconDoesNotManageMembership_OnlyTheGlobalRoleIsWritten()
    {
        var world = new World(McpMembershipManagement.Additive, userManagement: false);

        await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        world.Reconciler().ManagesMembership.Should().BeFalse();
        world.Saved.OfType<BeaconUserRole>().Should().ContainSingle();
        world.Saved.OfType<ProjectMember>().Should().BeEmpty();
    }

    [Test]
    public async Task RemovingTheEditorRoleOfAProjectsOnlyAdmin_IsApplied_AndCounted()
    {
        var world = new World(McpMembershipManagement.Managed);
        world.Hold(Ada, EditorRole, RoleGrantSource.IdentityProvider);
        world.Member(Ada, Finance, ProjectRole.ProjectAdmin, ProjectMemberSource.Manual);
        world.Member(Ada, Sales, ProjectRole.ProjectAdmin, ProjectMemberSource.Manual);
        world.Hold(Ben, EditorRole, RoleGrantSource.Manual);
        world.Member(Ben, Sales, ProjectRole.ProjectAdmin, ProjectMemberSource.Manual);

        await world.ReconcileAsync(roles: []);

        world.UserRoles.Where(x => x.UserId == Ada).Select(x => x.RoleId).Should().Equal(ViewerRole);
        world.Audit.Events.Should().ContainSingle()
            .Which.DetailsJson.Should().Contain("\"projectsWithoutAdmin\":1", "Finance has no other effective project admin, Sales has Ben");
    }

    [Test]
    public async Task AConcurrentChange_IsTriedOnceMore_OnANewContext()
    {
        var world = new World(McpMembershipManagement.Additive) { FailSaves = 1 };

        var result = await world.ReconcileAsync(roles: ["Beacon.Editors"]);

        result.Should().Be(ExternalAccessResult.Reconciled);
        world.ContextsCreated.Should().Be(2);
    }

    [Test]
    public async Task ASecondConcurrentChange_Fails_SoTheCallIsRefused()
    {
        var world = new World(McpMembershipManagement.Additive) { FailSaves = 2 };

        var act = () => world.ReconcileAsync(roles: ["Beacon.Editors"]);

        await act.Should().ThrowAsync<BeaconConflictException>();
    }

    [Test]
    public async Task ADisabledOrUnknownUser_IsNotReconciled()
    {
        var world = new World(McpMembershipManagement.Additive);
        world.User(Ada).IsEnabled = false;

        (await world.ReconcileAsync(roles: ["Beacon.Editors"])).Should().Be(ExternalAccessResult.NotApplicable);
        (await world.ReconcileAsync(roles: ["Beacon.Editors"], userId: 999)).Should().Be(ExternalAccessResult.NotApplicable);
        world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task AMappedProjectThatDoesNotExist_IsWarnedAboutOncePerProcess()
    {
        // Used by this test only: the ids already warned about are remembered for the whole process.
        const int missingProject = 98_761;
        var world = new World(McpMembershipManagement.Additive);
        world.MapToProject("Beacon.Ghosts", missingProject);

        await world.ReconcileAsync(roles: ["Beacon.Ghosts"]);
        await world.ReconcileAsync(roles: ["Beacon.Ghosts"], issuedAt: Now.AddMinutes(1));

        world.Log.Entries
            .Where(x => x.Message.Contains("do not exist", StringComparison.Ordinal))
            .Should().ContainSingle("configuration does not change between reconciliations, so it is named once")
            .Which.Message.Should().Contain(missingProject.ToString()).And.Contain($"user {Ada}");
    }

    [Test]
    public void ProjectsLeftWithoutAdmin_Translates()
    {
        using var postgres = NpgsqlTestContext.Create();
        using var sqlServer = SqlServerTestContext.Create();

        var postgresSql = ExternalAccessReconciler.ProjectsLeftWithoutAdmin(postgres, Ada).ToQueryString();
        var sqlServerSql = ExternalAccessReconciler.ProjectsLeftWithoutAdmin(sqlServer, Ada).ToQueryString();

        postgresSql.Should().Contain("NOT EXISTS").And.Contain("project_members").And.Contain("user_roles");
        sqlServerSql.Should().Contain("NOT EXISTS").And.Contain("[ProjectMembers]").And.Contain("[UserRoles]");
    }

    [Test]
    public void TheSourceColumns_AreInBothModels_AndDefaultToManual()
    {
        using var postgres = NpgsqlTestContext.Create();
        using var sqlServer = SqlServerTestContext.Create();

        foreach (var context in new BeaconContext[] { postgres, sqlServer })
        {
            context.Model.FindEntityType(typeof(ProjectMember))!.FindProperty(nameof(ProjectMember.Source))!.GetDefaultValue().Should().Be(ProjectMemberSource.Manual);
            context.Model.FindEntityType(typeof(BeaconUserRole))!.FindProperty(nameof(BeaconUserRole.Source))!.GetDefaultValue().Should().Be(RoleGrantSource.Manual);
        }

        new ProjectMember().Source.Should().Be(ProjectMemberSource.Manual);
        new BeaconUserRole().Source.Should().Be(RoleGrantSource.Manual);
    }

    private sealed class World
    {
        private readonly McpCallerOptions _options;
        private readonly bool _userManagement;
        private readonly SqlCapture _offline = new();

        public World(McpMembershipManagement mode, bool userManagement = true)
        {
            _userManagement = userManagement;
            _options = new McpCallerOptions
            {
                Users = new McpUserCallerOptions
                {
                    Enabled = true,
                    ManageMembership = mode,
                    AccessMappings = new Dictionary<string, McpAccessMappingOptions>
                    {
                        ["Beacon.Editors"] = new() { GlobalRole = "Editor", Projects = new Dictionary<string, string> { [Sales.ToString()] = "Editor" } },
                        ["Beacon.Readers"] = new() { GlobalRole = "Viewer" }
                    }
                }
            };

            Roles.Add(new BeaconRole { Id = ViewerRole, Name = RoleService.RoleNames.Viewer, Level = RoleService.RoleLevels.Viewer });
            Roles.Add(new BeaconRole { Id = EditorRole, Name = RoleService.RoleNames.Editor, Level = RoleService.RoleLevels.Editor });
            Roles.Add(new BeaconRole { Id = AdminRole, Name = RoleService.RoleNames.Admin, Level = RoleService.RoleLevels.Admin });
            Projects.Add(new Project { Id = Sales, Name = "sales" });
            Projects.Add(new Project { Id = Finance, Name = "finance" });
            foreach (var (id, name) in new[] { (Ada, "ada"), (Ben, "ben") })
            {
                Users.Add(new BeaconUser { Id = id, ExternalId = name, UserName = name, IsEnabled = true, SecurityStamp = "before" });
                Hold(id, ViewerRole, RoleGrantSource.Manual);
            }
        }

        public List<BeaconUser> Users { get; } = [];

        public List<BeaconRole> Roles { get; } = [];

        public List<BeaconUserRole> UserRoles { get; } = [];

        public List<ProjectMember> Members { get; } = [];

        public List<Project> Projects { get; } = [];

        public List<object> Saved { get; } = [];

        public RecordingSecurityAudit Audit { get; } = new();

        public LogRecorder Log { get; } = new();

        public int SaveCount { get; private set; }

        public int ContextsCreated { get; private set; }

        /// <summary>How many of the next saves fail as a concurrent change does.</summary>
        public int FailSaves { get; set; }

        public BeaconUser User(int id) => Users.Single(x => x.Id == id);

        public void Hold(int userId, int roleId, RoleGrantSource source)
        {
            var user = User(userId);
            var row = new BeaconUserRole { UserId = userId, User = user, RoleId = roleId, Role = Roles.Single(x => x.Id == roleId), Source = source };
            UserRoles.Add(row);
            user.UserRoles.Add(row);
        }

        public void DropRoles(int userId)
        {
            UserRoles.RemoveAll(x => x.UserId == userId);
            User(userId).UserRoles.Clear();
        }

        public void Member(int userId, int projectId, ProjectRole role, ProjectMemberSource source)
        {
            Members.Add(new ProjectMember { UserId = userId, User = User(userId), ProjectId = projectId, Role = role, Source = source });
        }

        /// <summary>Moves what was saved into the lists, as a commit makes it visible to the next call.</summary>
        public void Commit()
        {
            foreach (var row in Saved.OfType<BeaconUserRole>().Where(x => !UserRoles.Contains(x)))
            {
                row.Role = Roles.Single(x => x.Id == row.RoleId);
                UserRoles.Add(row);
            }

            Members.AddRange(Saved.OfType<ProjectMember>().Where(x => !Members.Contains(x)));
        }

        public ExternalAccessReconciler Reconciler()
        {
            var configuration = new BeaconConfiguration();
            configuration.UserManagement.Enabled = _userManagement;

            return new ExternalAccessReconciler(
                Factory(),
                Options.Create(_options),
                new DatabaseProjectMembershipSource(configuration, Factory()),
                Audit,
                new FakeTimeProvider(Now),
                Log.For<ExternalAccessReconciler>());
        }

        /// <summary>Maps <paramref name="key"/> to Viewer membership of <paramref name="projectId"/>.</summary>
        public void MapToProject(string key, int projectId)
        {
            _options.Users.AccessMappings[key] = new McpAccessMappingOptions
            {
                Projects = new Dictionary<string, string> { [projectId.ToString()] = "Viewer" }
            };
        }

        public Task<ExternalAccessResult> ReconcileAsync(
            string[] roles,
            bool groupsKnown = true,
            DateTimeOffset? issuedAt = null,
            bool noIssueTime = false,
            int userId = Ada)
        {
            return Reconciler().ReconcileAsync(
                userId,
                roles.ToHashSet(),
                new HashSet<string>(),
                groupsKnown,
                noIssueTime ? null : issuedAt ?? Now,
                CancellationToken.None);
        }

        private IDbContextFactory<BeaconContext> Factory()
        {
            var sets = new Dictionary<Type, object>
            {
                [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(Users, Saved),
                [typeof(BeaconRole)] = RecordingBeaconContext.MemorySet(Roles, Saved),
                [typeof(BeaconUserRole)] = RecordingBeaconContext.MemorySet(UserRoles, Saved),
                [typeof(ProjectMember)] = RecordingBeaconContext.MemorySet(Members, Saved),
                [typeof(Project)] = RecordingBeaconContext.MemorySet(Projects, Saved)
            };

            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    ContextsCreated++;

                    return new RecordingBeaconContext(sets, Saved, _offline, OnSave);
                });

            return factory.Object;
        }

        private void OnSave()
        {
            if (FailSaves > 0)
            {
                FailSaves--;

                throw new BeaconConflictException("concurrent change");
            }

            SaveCount++;
        }
    }
}
