using System.Data;
using Beacon.Core;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Models;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// The user store's identity queries, run as real service code. SQL is captured on the Npgsql provider without a
/// database (<see cref="SqlCapture"/>): the soft-delete filter is bypassed exactly where archived users must count or be
/// refused, and first-run creation is serializable. Behaviour is checked on in-memory sets
/// (<see cref="RecordingBeaconContext"/>): provisioning waits for first-run setup unless the host owns sign-in, refuses
/// archived and disabled users, and creates role-less users when no default role is configured.
/// </summary>
[TestFixture]
public class UserStoreIdentityTests
{
    private const string SoftDeleteFilter = "archived_time IS NULL";
    private const string Provider = "https://login.example.test/";

    [Test]
    public async Task IsFirstRun_AsksWhetherASuperAdminEverExisted_ArchivedOnesIncluded()
    {
        var capture = new SqlCapture().ThenScalar(true);

        var isFirstRun = await Service(capture).IsFirstRunAsync();

        isFirstRun.Should().BeFalse();
        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("is_super_admin");
        sql.Should().NotContain(SoftDeleteFilter, "an archived super admin still closes first-run setup");
    }

    [Test]
    public async Task CreateSuperAdmin_ChecksAndInserts_InOneSerializableTransaction()
    {
        var capture = new SqlCapture();

        var act = () => Service(capture).CreateSuperAdminAsync(new CreateSuperAdminRequest
        {
            UserName = "admin",
            Password = "Aa1!aaaaaaaa",
            ConfirmPassword = "Aa1!aaaaaaaa"
        });

        await act.Should().ThrowAsync<SqlCapturedException>();
        capture.TransactionIsolationLevels.Should().Equal(IsolationLevel.Serializable);
        var check = capture.Commands.Should().ContainSingle().Subject;
        check.Should().Contain("is_super_admin");
        check.Should().NotContain(SoftDeleteFilter);
    }

    [Test]
    public async Task ExternalSignIn_LooksUpArchivedUsersToo_AndChecksSetupWithoutTheSoftDeleteFilter()
    {
        var capture = new SqlCapture()
            .ThenNoRows()
            .ThenScalar(false);

        var act = () => Service(capture).GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, null);

        await act.Should().ThrowAsync<BeaconException>().WithMessage("First-run setup has not been completed*");
        capture.Commands.Should().HaveCount(2);
        capture.Commands[0].Should().Contain("external_id").And.Contain("identity_provider");
        capture.Commands[0].Should().NotContain(SoftDeleteFilter, "an archived subject is refused, not provisioned again");
        capture.Commands[1].Should().Contain("is_super_admin").And.NotContain(SoftDeleteFilter);
    }

    [Test]
    public async Task BearerCandidates_AreOneQuery_WithoutInternalUsersOrSuperAdmins_ArchivedIncluded()
    {
        var capture = new SqlCapture().ThenNoRows();

        var candidates = await Service(capture).GetBearerUserCandidatesAsync("sub-1", Provider, includeWithoutIdentityProvider: true);

        candidates.Should().BeEmpty();
        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("is_internal_user").And.Contain("is_super_admin");
        sql.Should().Contain("identity_provider IS NULL");
        sql.Should().NotContain(SoftDeleteFilter);
    }

    [Test]
    public async Task InternalLogin_PrefersAnExactUserName_InTheQueryItself()
    {
        var capture = new SqlCapture().ThenNoRows().ThenRowsAffected(0).ThenRowsAffected(0).ThenRowsAffected(0).ThenRowsAffected(0);

        var result = await Service(capture).AuthenticateInternalUserAsync("ana", "pw");

        result.Success.Should().BeFalse();
        var sql = capture.Commands.First();
        sql.Should().Contain("is_internal_user");
        sql.Should().MatchRegex(@"ORDER BY CASE\s+WHEN \w+\.user_name = @\w+");
    }

    [Test]
    public async Task FailedInternalLogin_OfAnUnknownName_RunsTheSameLockoutUpdates_Translates()
    {
        var capture = new SqlCapture().ThenNoRows().ThenRowsAffected(0).ThenRowsAffected(0).ThenRowsAffected(0);

        var result = await Service(capture).AuthenticateInternalUserAsync("nobody", "pw");

        result.Success.Should().BeFalse();
        // The break-glass delay is off by default, so its statement does not run (SignInLockoutTests pin it switched on).
        capture.Commands.Should().HaveCount(4, "a wrong password for an unknown name runs the claim and lockout statements too, matching no row");
        capture.Commands[1].Should().StartWith("UPDATE").And.Contain("lockout_end_time = NULL,")
            .And.Contain("last_failed_sign_in_time = NULL")
            .And.Contain("lockout_end_time IS NULL OR");
        capture.Commands[2].Should().StartWith("UPDATE").And.Contain("failed_sign_in_count = CASE")
            .And.Contain("ELSE u.failed_sign_in_count + 1")
            .And.Contain("last_failed_sign_in_time = @")
            .And.Contain("lockout_end_time IS NULL OR");
        capture.Commands[3].Should().StartWith("UPDATE").And.Contain("lockout_end_time =").And.Contain("failed_sign_in_count >=")
            .And.Contain("last_failed_sign_in_time = NULL");
    }

    [Test]
    public async Task IsFirstRun_TrueUntilASuperAdminExists_FalseEvenWhenItIsArchived()
    {
        (await Service([SsoUser("sub-1")]).IsFirstRunAsync()).Should().BeTrue("other users never close first-run setup");

        var archivedSuperAdmin = SuperAdmin();
        archivedSuperAdmin.ArchivedTime = DateTime.UtcNow;

        (await Service([archivedSuperAdmin]).IsFirstRunAsync()).Should().BeFalse();
    }

    [Test]
    public async Task Provisioning_BeforeFirstRunSetup_IsRefused_AndCreatesNothing()
    {
        var saved = new List<object>();
        var roles = new Mock<IRoleService>();

        var act = () => Service([], saved, roleService: roles).GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, "Viewer");

        await act.Should().ThrowAsync<BeaconException>().WithMessage("First-run setup has not been completed*");
        saved.Should().BeEmpty();
        roles.Verify(x => x.SeedSystemRolesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task IsFirstRun_WhenTheHostOwnsSignIn_IsFalse_WithoutAskingTheDatabase()
    {
        var capture = new SqlCapture();

        var isFirstRun = await Service(capture, hostOwnsSignIn: true).IsFirstRunAsync();

        isFirstRun.Should().BeFalse("a host that owns sign-in has no first-run setup to open");
        capture.Commands.Should().BeEmpty();
    }

    [Test]
    public async Task Provisioning_WhenTheHostOwnsSignIn_NeedsNoSuperAdmin()
    {
        var saved = new List<object>();

        var user = await Service([], saved, hostOwnsSignIn: true).GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, null);

        user.ExternalId.Should().Be("sub-1");
        user.IsSuperAdmin.Should().BeFalse();
        saved.OfType<BeaconUser>().Should().ContainSingle()
            .Which.IsSuperAdmin.Should().BeFalse();
    }

    [TestCase(true, false, "*archived*")]
    [TestCase(false, false, "*disabled*")]
    public async Task ExistingArchivedOrDisabledUser_IsRefused_AndNothingIsCreated(bool archived, bool enabled, string message)
    {
        var user = SsoUser("sub-1");
        user.IsEnabled = enabled;
        user.ArchivedTime = archived ? DateTime.UtcNow : null;
        var saved = new List<object>();

        var act = () => Service([SuperAdmin(), user], saved).GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, "Viewer");

        await act.Should().ThrowAsync<BeaconException>().WithMessage(message);
        saved.Should().BeEmpty();
    }

    [Test]
    public async Task AParallelFirstSignIn_ThatCreatedTheUserFirst_IsReadAgainOnAFreshContext()
    {
        var users = new List<BeaconUser> { SuperAdmin() };
        var winner = SsoUser("sub-1", id: 9);
        var contexts = new List<RecordingBeaconContext>();
        var service = Service(users, contexts: contexts, onSave: () =>
        {
            users.Add(winner);
            throw UniqueViolation();
        });

        var user = await service.GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, null);

        user.Id.Should().Be(9, "the request that lost the race signs in as the user the other one created");
        contexts.Should().HaveCount(2, "the failed save's context (an aborted transaction on PostgreSQL) is not read again");
        winner.LastLoginAt.Should().NotBeNull();
    }

    [Test]
    public async Task AParallelFirstSignIn_ReadAgain_KeepsTheRefusalOfADisabledUser()
    {
        var users = new List<BeaconUser> { SuperAdmin() };
        var winner = SsoUser("sub-1", id: 9);
        winner.IsEnabled = false;
        var service = Service(users, onSave: () =>
        {
            users.Add(winner);
            throw UniqueViolation();
        });

        var act = () => service.GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, null);

        await act.Should().ThrowAsync<BeaconException>().WithMessage("*disabled*");
    }

    [TestCase(null)]
    [TestCase("https://elsewhere.example.test/")]
    public async Task AFirstSignIn_ThatCollidesWithAnotherAccount_IsRefused_WithoutNamingAValue(string? sameIdUnderProvider)
    {
        // Another account holds the user name (no row of this subject), or the subject id under another identity provider.
        var users = new List<BeaconUser> { SuperAdmin() };
        if (sameIdUnderProvider != null)
        {
            users.Add(SsoUser("sub-1", id: 9, provider: sameIdUnderProvider));
        }

        var service = Service(users, onSave: () => throw UniqueViolation());

        var act = () => service.GetOrCreateExternalUserAsync("sub-1", Provider, "ana@corp.example", "ana@corp.example", "Ana", null);

        var refusal = (await act.Should().ThrowAsync<BeaconException>()).Which;
        refusal.Message.Should().NotContain("ana").And.NotContain("Ana").And.NotContain("sub-1").And.NotContain("example");
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task NoDefaultRole_ProvisionsAUserWithoutRoles_AndLooksNoRoleUp(string? defaultRole)
    {
        var saved = new List<object>();

        // No role set is served: a role lookup would reach the (absent) database and fail the test.
        var user = await Service([SuperAdmin()], saved).GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, defaultRole);

        user.Roles.Should().BeEmpty();
        saved.OfType<BeaconUser>().Should().ContainSingle()
            .Which.UserRoles.Should().BeEmpty();
    }

    [Test]
    public async Task UnknownDefaultRole_IsRefused()
    {
        var saved = new List<object>();

        var act = () => Service([SuperAdmin()], saved, roles: []).GetOrCreateExternalUserAsync("sub-1", Provider, "ana", null, null, "Nope");

        await act.Should().ThrowAsync<BeaconException>().WithMessage("*'Nope' does not exist*");
        saved.Should().BeEmpty();
    }

    [Test]
    public async Task BearerCandidates_ExcludeInternalUsersAndSuperAdmins_AndFlagArchivedOnes()
    {
        var internalUser = SsoUser("sub-1", id: 1, provider: null);
        internalUser.IsInternalUser = true;
        var superAdmin = SsoUser("sub-1", id: 2);
        superAdmin.IsSuperAdmin = true;
        var archived = SsoUser("sub-1", id: 3);
        archived.ArchivedTime = DateTime.UtcNow;
        var preRegistered = SsoUser("sub-1", id: 4, provider: null);
        var otherProvider = SsoUser("sub-1", id: 5, provider: "https://elsewhere.example.test/");

        var store = Service([internalUser, superAdmin, archived, preRegistered, otherProvider]);

        var withPreRegistered = await store.GetBearerUserCandidatesAsync("sub-1", Provider, includeWithoutIdentityProvider: true);
        var issuerOnly = await store.GetBearerUserCandidatesAsync("sub-1", Provider, includeWithoutIdentityProvider: false);

        withPreRegistered.Select(x => (x.User.Id, x.IsArchived)).Should().Equal((3, true), (4, false));
        issuerOnly.Select(x => x.User.Id).Should().Equal(3);
    }

    [Test]
    public async Task UpdateLastLogin_TouchesOnlyTheUserWithThatId()
    {
        var bound = SsoUser("shared-id", id: 7);
        var other = SsoUser("shared-id", id: 8, provider: null);

        await Service([other, bound]).UpdateLastLoginAsync(7);

        bound.LastLoginAt.Should().NotBeNull();
        other.LastLoginAt.Should().BeNull();
    }

    private static BeaconUser SuperAdmin()
    {
        return new BeaconUser
        {
            Id = 100,
            ExternalId = Guid.NewGuid().ToString(),
            UserName = "admin",
            IsInternalUser = true,
            IsSuperAdmin = true,
            IsEnabled = true
        };
    }

    private static BeaconUser SsoUser(string externalId, int id = 1, string? provider = Provider)
    {
        return new BeaconUser
        {
            Id = id,
            ExternalId = externalId,
            IdentityProvider = provider,
            UserName = $"user-{id}",
            IsEnabled = true
        };
    }

    private static UserManagementService Service(SqlCapture capture, bool hostOwnsSignIn = false)
    {
        return new UserManagementService(
            capture.Factory(),
            Mock.Of<IPasswordHasher>(),
            Mock.Of<IRoleService>(),
            Configuration(hostOwnsSignIn),
            TimeProvider.System,
            new RecordingSecurityAudit());
    }

    private static UserManagementService Service(
        List<BeaconUser> users,
        List<object>? saved = null,
        List<BeaconRole>? roles = null,
        Mock<IRoleService>? roleService = null,
        bool hostOwnsSignIn = false,
        Action? onSave = null,
        List<RecordingBeaconContext>? contexts = null)
    {
        saved ??= [];
        var sets = new Dictionary<Type, object>
        {
            [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(users, saved)
        };
        if (roles != null)
        {
            sets[typeof(BeaconRole)] = RecordingBeaconContext.MemorySet(roles, saved);
        }

        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var context = new RecordingBeaconContext(sets, saved, onSave: onSave);
                contexts?.Add(context);

                return context;
            });

        return new UserManagementService(
            factory.Object,
            Mock.Of<IPasswordHasher>(),
            (roleService ?? new Mock<IRoleService>()).Object,
            Configuration(hostOwnsSignIn),
            TimeProvider.System,
            new RecordingSecurityAudit());
    }

    private static BeaconConfiguration Configuration(bool hostOwnsSignIn)
    {
        return new BeaconConfiguration { UserManagement = { HostOwnsSignIn = hostOwnsSignIn } };
    }

    private static DbUpdateException UniqueViolation()
    {
        return new DbUpdateException("duplicate key value violates unique constraint", new PostgresException("duplicate key", "ERROR", "ERROR", "23505"));
    }
}
