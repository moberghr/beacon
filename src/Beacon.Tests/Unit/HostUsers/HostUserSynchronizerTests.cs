using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.HostUsers;

/// <summary>
/// The stored user behind a host session, brought to what the resolver says, over rows served from lists (§4.7: no
/// database): what is written, what is left alone, and the events.
/// </summary>
[TestFixture]
public class HostUserSynchronizerTests
{
    private const int ViewerRole = 1;
    private const int EditorRole = 2;
    private const int AdminRole = 3;
    private const int Ada = 11;

    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task ANewPerson_IsCreated_WithTheRolesMarkedAsTheHosts()
    {
        var world = new World();

        var session = await world.SyncAsync(Person("ext-new", "new.person", "Viewer", "Editor"));

        session.IsAllowed.Should().BeTrue();
        session.RoleNames.Should().Equal("Viewer", "Editor");
        var user = world.Saved.OfType<BeaconUser>().Should().ContainSingle().Subject;
        user.Should().Match<BeaconUser>(x => x.ExternalId == "ext-new" && x.UserName == "new.person" && x.IsEnabled && !x.IsInternalUser && !x.IsSuperAdmin);
        user.IdentityProvider.Should().Be("host");
        user.UserRoles.Should().HaveCount(2).And.OnlyContain(x => x.Source == RoleGrantSource.Host && x.AssignedByUserId == null);
        var recorded = world.Audit.Single("ext-new", "new.person", "new.person@example.test");
        recorded.Action.Should().Be(SecurityAuditActions.UserProvisioned);
        recorded.ActorKind.Should().Be(SecurityAuditActorKinds.System);
        recorded.DetailsJson.Should().Contain("\"source\":\"host_resolver\"").And.Contain("\"roleIds\":[1,2]");
    }

    [Test]
    public async Task ANewDatabase_GetsItsSystemRolesFirst()
    {
        var world = new World();
        var roles = world.Roles.ToList();
        world.Roles.Clear();
        world.RoleService
            .Setup(x => x.SeedSystemRolesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => world.Roles.AddRange(roles))
            .Returns(Task.CompletedTask);

        var session = await world.SyncAsync(Person("ext-new", "new.person", "Viewer"));

        session.RoleNames.Should().Equal("Viewer");
        world.RoleService.Verify(x => x.SeedSystemRolesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task NothingChanged_WritesNothing()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);

        var session = await world.SyncAsync(Person("ext-ada", "ada", "Viewer"));

        session.Should().BeEquivalentTo(new HostUserSession(null, Ada, ["Viewer"]));
        world.SaveCount.Should().Be(0);
        world.Audit.Events.Should().BeEmpty();
        world.Users[0].SecurityStamp.Should().Be("before");
    }

    [Test]
    public async Task ARoleChange_ReplacesTheHostsRows_AndRenewsTheStamp()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);

        var session = await world.SyncAsync(Person("ext-ada", "ada", "Editor"));

        session.RoleNames.Should().Equal("Editor");
        world.UserRoles.Should().BeEmpty("the viewer row was the resolver's own");
        world.Saved.OfType<BeaconUserRole>().Should().ContainSingle()
            .Which.Should().Match<BeaconUserRole>(x => x.UserId == Ada && x.RoleId == EditorRole && x.Source == RoleGrantSource.Host);
        world.Users[0].SecurityStamp.Should().NotBe("before");
        world.SaveCount.Should().Be(1);
        var recorded = world.Audit.Single("ext-ada", "ada@example.test");
        recorded.Action.Should().Be(SecurityAuditActions.RolesChanged);
        recorded.ResourceId.Should().Be("11");
        recorded.DetailsJson.Should().Contain("\"addedRoleIds\":[2]").And.Contain("\"removedRoleIds\":[1]").And.Contain("host_resolver");
    }

    [TestCase(RoleGrantSource.Manual)]
    [TestCase(RoleGrantSource.IdentityProvider)]
    public async Task ARoleGivenAnotherWay_IsNeverTakenAway(RoleGrantSource source)
    {
        var world = new World();
        world.AddAda(source, EditorRole);

        var session = await world.SyncAsync(Person("ext-ada", "ada"));

        session.RoleNames.Should().Equal("Editor");
        world.UserRoles.Should().ContainSingle();
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task TheAdminRole_IsNotGiven_WhileItsGrantsAreReviewed()
    {
        var world = new World(new HostUserResolverOptions { AllowAdminRole = true }, reviewAdminGrants: true);

        var session = await world.SyncAsync(Person("ext-new", "new.person", "Admin", "Viewer"));

        session.RoleNames.Should().Equal("Viewer");
        world.Saved.OfType<BeaconUser>().Single().UserRoles.Select(x => x.RoleId).Should().Equal(ViewerRole);
        world.Log.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning);
    }

    [Test]
    public async Task WithheldRoles_AreWarnedAboutOncePerUser_WithoutNames()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);

        await world.SyncAsync(Person("ext-ada", "ada", "Viewer", "Admin", "secret-team"));
        await world.SyncAsync(Person("ext-ada", "ada", "Viewer", "Admin", "secret-team"));

        var entry = world.Log.Entries.Where(x => x.Level == LogLevel.Warning).Should().ContainSingle().Subject;
        entry.Message.Should().StartWith("2 role(s)").And.Contain("user 11").And.NotContain("secret-team");
    }

    [Test]
    public async Task AChangedName_IsStored_AndSignsOut_ButADisplayNameDoesNot()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);

        await world.SyncAsync(Person("ext-ada", "ada", "Viewer") with { DisplayName = "Ada L." });
        var afterDisplayName = world.Users[0].SecurityStamp;
        await world.SyncAsync(Person("ext-ada", "ada.l", "Viewer") with { DisplayName = "Ada L." });

        afterDisplayName.Should().Be("before");
        world.Users[0].Should().Match<BeaconUser>(x => x.UserName == "ada.l" && x.DisplayName == "Ada L." && x.SecurityStamp != "before");
        world.Audit.Of(SecurityAuditActions.UserUpdated).Should().HaveCount(2);
        world.Audit.Events.ForEach(x => SecurityAuditTestKit.AssertNoPii(x, "Ada L.", "ada.l", "ext-ada"));
    }

    [Test]
    public async Task AUserNameSomeoneElseHas_IsRefused_AndNothingIsWritten()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);

        var act = () => world.SyncAsync(Person("ext-new", "ada", "Viewer"));

        (await act.Should().ThrowAsync<HostUserResolutionException>()).Which.Reason.Should().Be("user_name_taken");
        world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task APersonTheHostRefuses_IsDisabled_WithTheirKeysRevoked_AndEnabledAgainOnceTheHostAllowsThem()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);
        world.Keys.Add(new ApiKeyCredential { Id = 5, UserId = Ada, Name = "key", KeyHash = "hash", KeyPrefix = "prefix" });

        var refused = await world.DisableAsync("ext-ada");

        refused.Should().BeEquivalentTo(new HostUserSession(HostUserRefusals.RefusedByHost, Ada, []));
        world.Users[0].Should().Match<BeaconUser>(x => !x.IsEnabled && x.HostDisabledTime == Now.UtcDateTime && x.SecurityStamp != "before" && x.ApiKeyGeneration == 1);
        world.Keys[0].IsRevoked.Should().BeTrue();
        world.Audit.Of(SecurityAuditActions.UserDisabled).Should().ContainSingle()
            .Which.DetailsJson.Should().Contain("\"apiKeysRevoked\":1").And.Contain("host_resolver");

        await world.DisableAsync("ext-ada");
        world.SaveCount.Should().Be(1, "an already disabled user is only refused");

        var allowed = await world.SyncAsync(Person("ext-ada", "ada", "Viewer"));

        allowed.IsAllowed.Should().BeTrue();
        world.Users[0].Should().Match<BeaconUser>(x => x.IsEnabled && x.HostDisabledTime == null);
        world.Keys[0].IsRevoked.Should().BeTrue("a revoked key never comes back");
        world.Audit.Of(SecurityAuditActions.UserEnabled).Should().ContainSingle();
    }

    [Test]
    public async Task AUserDisabledInBeacon_StaysDisabled()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole).IsEnabled = false;

        var session = await world.SyncAsync(Person("ext-ada", "ada", "Editor"));

        session.Refusal.Should().Be(HostUserRefusals.DisabledInBeacon);
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task AnArchivedOrInternalUser_IsRefused_AndNeverCreatedAgain()
    {
        var archived = new World();
        archived.AddAda(RoleGrantSource.Host, ViewerRole).Archive();
        var internalUser = new World();
        internalUser.AddAda(RoleGrantSource.Manual, ViewerRole).IsInternalUser = true;

        (await archived.SyncAsync(Person("ext-ada", "ada", "Viewer"))).Refusal.Should().Be(HostUserRefusals.Archived);
        (await internalUser.SyncAsync(Person("ext-ada", "ada", "Viewer"))).Refusal.Should().Be(HostUserRefusals.InternalUser);

        archived.SaveCount.Should().Be(0);
        internalUser.SaveCount.Should().Be(0);
    }

    [TestCase("https://id.example.test/realms/main")]
    [TestCase("entra:11111111-1111-1111-1111-111111111111")]
    public async Task AUserATokenCreated_IsRefused_AndNeitherChangedNorDisabled(string identityProvider)
    {
        var world = new World();
        world.AddAda(RoleGrantSource.IdentityProvider, ViewerRole).IdentityProvider = identityProvider;

        var session = await world.SyncAsync(Person("ext-ada", "ada", "Editor"));
        var refused = await world.DisableAsync("ext-ada");

        session.Should().BeEquivalentTo(new HostUserSession(HostUserRefusals.OtherIdentityProvider, Ada, []));
        refused.IsAllowed.Should().BeFalse();
        world.Users[0].IsEnabled.Should().BeTrue();
        world.UserRoles.Should().ContainSingle().Which.RoleId.Should().Be(ViewerRole);
        world.SaveCount.Should().Be(0);
    }

    [TestCase(null)]
    [TestCase("host")]
    [TestCase("my-application")]
    public async Task AUserTheHostOrAnAdministratorCreated_IsTakenOver(string? identityProvider)
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Manual, ViewerRole).IdentityProvider = identityProvider;

        var session = await world.SyncAsync(Person("ext-ada", "ada", "Editor"));

        session.RoleNames.Should().BeEquivalentTo("Viewer", "Editor");
    }

    [Test]
    public async Task ASuperAdminTheHostRefuses_IsRefused_ButNotDisabled()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Manual, AdminRole).IsSuperAdmin = true;

        var session = await world.DisableAsync("ext-ada");

        session.IsAllowed.Should().BeFalse();
        world.Users[0].IsEnabled.Should().BeTrue();
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task ARefusedPersonBeaconDoesNotKnow_IsNotCreated()
    {
        var world = new World();

        var session = await world.DisableAsync("ext-unknown");

        session.Should().BeEquivalentTo(new HostUserSession(HostUserRefusals.RefusedByHost, null, []));
        world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task AnAnswerForAnotherPerson_IsRefused()
    {
        var world = new World();
        world.AddAda(RoleGrantSource.Host, ViewerRole);

        var act = () => world.Synchronizer().SyncAsync("ext-new", Person("ext-ada", "ada", "Editor"), CancellationToken.None);

        (await act.Should().ThrowAsync<HostUserResolutionException>()).Which.Reason.Should().Be("external_id_is_not_the_sessions_name_identifier");
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task AnUnusableAnswer_IsRefused_NamingTheFieldOnly()
    {
        var world = new World();
        var person = Person("ext-new", "new.person", "Viewer");

        await Reason(world, person with { UserName = " " }, "invalid_user_name");
        await Reason(world, person with { UserName = new string('u', 101) }, "invalid_user_name");
        await Reason(world, person with { UserName = "a\nb" }, "invalid_user_name");
        await Reason(world, person with { Email = new string('e', 256) }, "invalid_email");
        await Reason(world, person with { DisplayName = new string('d', 201) }, "invalid_display_name");
        await Reason(world, person with { Roles = null! }, "no_role_list");
        world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task AConcurrentChange_IsTriedAgain_AndAPersistentOneIsThrown()
    {
        var world = new World { FailSaves = 2 };
        world.AddAda(RoleGrantSource.Host, ViewerRole);
        await world.SyncAsync(Person("ext-ada", "ada", "Editor"));
        world.SaveCount.Should().Be(1);

        var stuck = new World { FailSaves = 3 };
        stuck.AddAda(RoleGrantSource.Host, ViewerRole);
        var act = () => stuck.SyncAsync(Person("ext-ada", "ada", "Editor"));

        await act.Should().ThrowAsync<BeaconConflictException>("the request is then refused");
    }

    [Test]
    public void TheUserLookup_Translates_AndReadsArchivedUsersToo()
    {
        using var postgres = NpgsqlTestContext.Create();
        using var sqlServer = SqlServerTestContext.Create();

        foreach (var context in new BeaconContext[] { postgres, sqlServer })
        {
            var sql = HostUserSynchronizer.ByExternalId(context, "ext-ada")
                .Include(x => x.UserRoles)
                .ThenInclude(x => x.Role)
                .ToQueryString();

            sql.Should().Contain("WHERE").And.Contain("LEFT JOIN");
            sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..].ToLowerInvariant().Replace("_", "").Should().NotContain("archivedtime");
        }
    }

    private static async Task Reason(World world, BeaconHostUser person, string reason)
    {
        var act = () => world.SyncAsync(person);

        (await act.Should().ThrowAsync<HostUserResolutionException>()).Which.Reason.Should().Be(reason);
    }

    private static BeaconHostUser Person(string externalId, string userName, params string[] roles)
    {
        return new BeaconHostUser(externalId, userName, $"{userName}@example.test", null, roles);
    }

    private sealed class World
    {
        private readonly HostUserResolverRegistration _registration;
        private readonly BeaconConfiguration _configuration = new();
        private readonly SqlCapture _offline = new();

        public World(HostUserResolverOptions? options = null, bool reviewAdminGrants = false)
        {
            _registration = new HostUserResolverRegistration(options ?? new HostUserResolverOptions());
            _configuration.UserManagement.Enabled = true;
            _configuration.UserManagement.HostOwnsSignIn = true;
            _configuration.ApprovalWorkflow.Enabled = reviewAdminGrants;
            _configuration.ApprovalWorkflow.CoversAdminRoleGrants = reviewAdminGrants;
            Roles.Add(new BeaconRole { Id = ViewerRole, Name = "Viewer", Level = 1, IsSystemRole = true });
            Roles.Add(new BeaconRole { Id = EditorRole, Name = "Editor", Level = 2, IsSystemRole = true });
            Roles.Add(new BeaconRole { Id = AdminRole, Name = "Admin", Level = 3, IsSystemRole = true });
        }

        public List<BeaconUser> Users { get; } = [];

        public List<BeaconRole> Roles { get; } = [];

        public List<BeaconUserRole> UserRoles { get; } = [];

        public List<ApiKeyCredential> Keys { get; } = [];

        public List<object> Saved { get; } = [];

        public RecordingSecurityAudit Audit { get; } = new();

        public LogRecorder Log { get; } = new();

        public Mock<IRoleService> RoleService { get; } = new();

        public int SaveCount { get; private set; }

        /// <summary>How many of the next saves fail as a concurrent change does.</summary>
        public int FailSaves { get; set; }

        public BeaconUser AddAda(RoleGrantSource source, params int[] roleIds)
        {
            var user = new BeaconUser
            {
                Id = Ada,
                ExternalId = "ext-ada",
                UserName = "ada",
                Email = "ada@example.test",
                DisplayName = "ada",
                IsEnabled = true,
                SecurityStamp = "before"
            };
            foreach (var roleId in roleIds)
            {
                var row = new BeaconUserRole { UserId = Ada, User = user, RoleId = roleId, Role = Roles.Single(x => x.Id == roleId), Source = source };
                user.UserRoles.Add(row);
                UserRoles.Add(row);
            }

            Users.Add(user);

            return user;
        }

        public Task<HostUserSession> SyncAsync(BeaconHostUser person) => Synchronizer().SyncAsync(person.ExternalId, person, CancellationToken.None);

        public Task<HostUserSession> DisableAsync(string externalId) => Synchronizer().DisableAsync(externalId, CancellationToken.None);

        public HostUserSynchronizer Synchronizer()
        {
            return new HostUserSynchronizer(
                Factory(),
                RoleService.Object,
                _registration,
                _configuration,
                Options.Create(new RoleMappingOptions()),
                new AdminRoleGrantApproval(RecordingSecurityAudit.Accessor(BeaconActor.Nobody), _configuration, NullLogger<AdminRoleGrantApproval>.Instance),
                Audit,
                new FakeTimeProvider(Now),
                Log.For<HostUserSynchronizer>());
        }

        private IDbContextFactory<BeaconContext> Factory()
        {
            var sets = new Dictionary<Type, object>
            {
                [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(Users, Saved),
                [typeof(BeaconRole)] = RecordingBeaconContext.MemorySet(Roles, Saved),
                [typeof(BeaconUserRole)] = RecordingBeaconContext.MemorySet(UserRoles, Saved),
                [typeof(ApiKeyCredential)] = RecordingBeaconContext.MemorySet(Keys, Saved),
                [typeof(ProjectMember)] = RecordingBeaconContext.MemorySet(new List<ProjectMember>(), Saved),
                [typeof(Project)] = RecordingBeaconContext.MemorySet(new List<Project>(), Saved),
                [typeof(ChangeApprovalRequest)] = RecordingBeaconContext.MemorySet(new List<ChangeApprovalRequest>(), Saved)
            };
            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new RecordingBeaconContext(sets, Saved, _offline, OnSave));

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
