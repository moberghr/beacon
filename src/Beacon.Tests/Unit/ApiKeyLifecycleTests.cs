using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Beacon.Api;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.ApiKeys;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Api.Middleware;
using Beacon.Tests.Common;
using FluentAssertions;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Beacon.Core.Models;

namespace Beacon.Tests.Unit;

/// <summary>
/// API keys follow their owner's lifecycle: disabling or archiving a user revokes every key of theirs in the same
/// save, re-enabling revokes whatever is still active instead of restoring anything, and the key of a disabled or
/// archived owner no longer validates. Each of those changes also advances the owner's API-key generation in that save,
/// so a key approved before the change and stored after it never validates. With <c>MaxOwnerInactivityDays</c> set, a key
/// whose owner has not signed in for that long is refused with its reason (401) until the owner signs in again. The
/// listings call a key active by the same rule. Those user changes, and a password change or reset, also give the user a
/// new security stamp, which ends their sign-in sessions. Administrators list every key and revoke any of them, from a signed-in session only, and only while the user
/// store still has them as an administrator; nobody else can. No database: EF async operators run against mocked sets
/// backed by the TestAsyncQueryable doubles (§4.7); the handlers' real SQL through SqlCapture.
/// </summary>
[TestFixture]
public class ApiKeyLifecycleTests
{
    private const string PlainTextKey = "sk-sem_LifecycleRegressionKeyMaterial000000";
    private static readonly DateTimeOffset Now = new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    private const string TestPrincipalHeader = "X-Test-Principal";
    private const string AntiforgeryCookieName = "beacon-test-antiforgery";

    [Test]
    public async Task DisablingAUser_RevokesAllTheirActiveKeys_InTheSameSave()
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        var other = store.AddUser(3);
        var first = store.AddKey(11, user);
        var second = store.AddKey(12, user);
        var earlier = DateTime.UtcNow.AddDays(-3);
        var alreadyRevoked = store.AddKey(13, user, revokedAt: earlier);
        var othersKey = store.AddKey(14, other);

        var result = await BuildUsers(store).ToggleUserEnabledAsync(2, CancellationToken.None);

        result.Success.Should().BeTrue();
        user.IsEnabled.Should().BeFalse();
        new[] { first, second }.Should().OnlyContain(x => x.IsRevoked && x.RevokedAt == Now.UtcDateTime);
        alreadyRevoked.RevokedAt.Should().Be(earlier, "an earlier revocation keeps its time");
        othersKey.IsRevoked.Should().BeFalse();
        store.Saves.Should().ContainSingle("the user and their keys change in one unit of work")
            .Which.Should().Be(new SaveSnapshot(UserEnabled: false, UserArchived: false, ActiveKeysOfUser: 0, ApiKeyGeneration: 1));
    }

    [Test]
    public async Task AUserTheHostDisabled_IsNoLongerTheHostsToEnable_OnceAPersonDecides()
    {
        var store = new FakeStore();
        var user = store.AddUser(2, enabled: false);
        user.HostDisabledTime = DateTime.UtcNow;
        var users = BuildUsers(store);

        await users.ToggleUserEnabledAsync(2, CancellationToken.None);
        await users.ToggleUserEnabledAsync(2, CancellationToken.None);

        user.IsEnabled.Should().BeFalse();
        user.HostDisabledTime.Should().BeNull("a person disabled the user last, so the host's resolver does not enable them");
    }

    [Test]
    public async Task ReEnablingAUser_DoesNotBringTheirKeysBack()
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        var key = store.AddKey(11, user);
        var users = BuildUsers(store);

        await users.ToggleUserEnabledAsync(2, CancellationToken.None);
        await users.ToggleUserEnabledAsync(2, CancellationToken.None);

        user.IsEnabled.Should().BeTrue();
        key.IsRevoked.Should().BeTrue();
    }

    [Test]
    public async Task ReEnablingAUser_RevokesAKeyStillActive_InTheSameSave()
    {
        // A key issued while the user was being disabled, or kept by a user disabled before keys followed their owner.
        var store = new FakeStore();
        var user = store.AddUser(2, enabled: false);
        var key = store.AddKey(11, user);

        var result = await BuildUsers(store).ToggleUserEnabledAsync(2, CancellationToken.None);

        result.Success.Should().BeTrue();
        user.IsEnabled.Should().BeTrue();
        key.IsRevoked.Should().BeTrue();
        key.RevokedAt.Should().Be(Now.UtcDateTime);
        store.Saves.Should().ContainSingle()
            .Which.Should().Be(new SaveSnapshot(UserEnabled: true, UserArchived: false, ActiveKeysOfUser: 0, ApiKeyGeneration: 1));
    }

    [Test]
    public async Task UpdatingADisabledUserToEnabled_RevokesTheirStillActiveKeys()
    {
        var store = new FakeStore();
        var user = store.AddUser(2, enabled: false);
        var key = store.AddKey(11, user);

        await BuildUsers(store).UpdateUserAsync(Update(2, isEnabled: true), CancellationToken.None);

        user.IsEnabled.Should().BeTrue();
        key.IsRevoked.Should().BeTrue();
    }

    [Test]
    public async Task SavingADisabledUserAgain_RevokesAnyKeyStillActive()
    {
        var store = new FakeStore();
        var user = store.AddUser(2, enabled: false);
        var key = store.AddKey(11, user);

        await BuildUsers(store).UpdateUserAsync(Update(2, isEnabled: false), CancellationToken.None);

        key.IsRevoked.Should().BeTrue();
        store.Saves.Should().ContainSingle()
            .Which.Should().Be(new SaveSnapshot(UserEnabled: false, UserArchived: false, ActiveKeysOfUser: 0, ApiKeyGeneration: 1));
    }

    [Test]
    public async Task UpdatingAUserToDisabled_RevokesTheirKeys_InTheSameSave()
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        var key = store.AddKey(11, user);

        var result = await BuildUsers(store).UpdateUserAsync(Update(2, isEnabled: false), CancellationToken.None);

        result.Success.Should().BeTrue();
        key.IsRevoked.Should().BeTrue();
        store.Saves.Should().ContainSingle()
            .Which.Should().Be(new SaveSnapshot(UserEnabled: false, UserArchived: false, ActiveKeysOfUser: 0, ApiKeyGeneration: 1));
    }

    [Test]
    public async Task UpdatingAnEnabledUserWithoutDisablingThem_LeavesTheirKeysAlone()
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        var key = store.AddKey(11, user);

        await BuildUsers(store).UpdateUserAsync(Update(2, isEnabled: true), CancellationToken.None);

        key.IsRevoked.Should().BeFalse();
        user.ApiKeyGeneration.Should().Be(0, "the user's keys keep working");
    }

    [Test]
    public async Task ArchivingAUser_RevokesTheirKeys_InTheSameSave()
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        var key = store.AddKey(11, user);

        var result = await BuildUsers(store).DeleteUserAsync(2, CancellationToken.None);

        result.Success.Should().BeTrue();
        key.IsRevoked.Should().BeTrue();
        store.Saves.Should().ContainSingle()
            .Which.Should().Be(new SaveSnapshot(UserEnabled: true, UserArchived: true, ActiveKeysOfUser: 0, ApiKeyGeneration: 1));
    }

    [Test]
    public async Task RefusingToDisableTheLastSuperAdmin_LeavesTheirKeysAlone()
    {
        var store = new FakeStore();
        var admin = store.AddUser(1, isSuperAdmin: true);
        var key = store.AddKey(11, admin);

        var result = await BuildUsers(store).ToggleUserEnabledAsync(1, CancellationToken.None);

        result.Success.Should().BeFalse();
        key.IsRevoked.Should().BeFalse();
        store.Saves.Should().BeEmpty();
    }

    [Test]
    public async Task KeyOfADisabledAndThenArchivedOwner_NoLongerValidates()
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        store.AddKey(11, user);
        var users = BuildUsers(store);
        var apiKeys = BuildApiKeys(store);

        var before = await apiKeys.ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);
        await users.ToggleUserEnabledAsync(2, CancellationToken.None);
        await users.DeleteUserAsync(2, CancellationToken.None);
        var after = await apiKeys.ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        before.Should().NotBeNull();
        after.Should().BeNull();
    }

    [Test]
    public async Task KeyApprovedBeforeADisableAndReEnable_AndStoredAfterThem_IsRefused()
    {
        // The issuing request reads the owner and approves the key; the owner is disabled and re-enabled before the
        // key is stored, so neither change saw the key to revoke it.
        var store = new FakeStore();
        var user = store.AddUser(1);
        var users = BuildUsers(store);
        var logs = new LogRecorder();
        var apiKeys = BuildApiKeys(store, logs: logs);
        var stalled = new Mock<IApiKeyService>();
        stalled
            .Setup(x => x.GenerateApiKeyAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string[]>(), It.IsAny<int[]?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<DocumentAudience>(), It.IsAny<CancellationToken>()))
            .Returns(async (int userId, string name, string[] scopes, int[]? projects, DateTime? expiresAt, int generation, DocumentAudience audience, CancellationToken ct) =>
            {
                await users.ToggleUserEnabledAsync(1, ct);
                await users.ToggleUserEnabledAsync(1, ct);
                return await apiKeys.GenerateApiKeyAsync(userId, name, scopes, projects, expiresAt, generation, audience, ct);
            });
        var handler = new CreateApiKeyHandler(stalled.Object, users, Mock.Of<IBeaconAuthorizationProvider>(), TestProjectAccess.Actors(), TestProjectAccess.Evaluator(TestProjectAccess.ReadableIn(1, 4, 5)), requestPrincipal: Principal(CookiePrincipal("editor")));

        var issued = await handler.HandleAsync(new CreateApiKeyCommand("ci", ["Read"], [1], null), CancellationToken.None);
        var validated = await apiKeys.ValidateApiKeyAsync(issued.PlainTextKey, CancellationToken.None);

        var stored = store.Keys.Should().ContainSingle().Subject;
        stored.IsRevoked.Should().BeFalse("it was stored after both changes enumerated the user's keys");
        stored.OwnerGeneration.Should().Be(0, "the generation read when the key was approved");
        user.IsEnabled.Should().BeTrue();
        user.ApiKeyGeneration.Should().Be(2);
        validated.Should().BeNull();
        logs.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning)
            .Which.Message.Should().Be($"API key {stored.Id} refused: owner_generation_changed");
    }

    [Test]
    public async Task KeyIssuedAfterTheOwnerWasDisabledAndReEnabled_Validates()
    {
        var store = new FakeStore();
        var user = store.AddUser(1);
        var users = BuildUsers(store);
        var apiKeys = BuildApiKeys(store);
        await users.ToggleUserEnabledAsync(1, CancellationToken.None);
        await users.ToggleUserEnabledAsync(1, CancellationToken.None);
        var handler = new CreateApiKeyHandler(apiKeys, users, Mock.Of<IBeaconAuthorizationProvider>(), TestProjectAccess.Actors(), TestProjectAccess.Evaluator(TestProjectAccess.ReadableIn(1, 4, 5)), requestPrincipal: Principal(CookiePrincipal("editor")));

        var issued = await handler.HandleAsync(new CreateApiKeyCommand("ci", ["Read"], [1], null), CancellationToken.None);
        var validated = await apiKeys.ValidateApiKeyAsync(issued.PlainTextKey, CancellationToken.None);

        store.Keys.Should().ContainSingle().Which.OwnerGeneration.Should().Be(user.ApiKeyGeneration).And.Be(2);
        validated.Should().NotBeNull();
        validated!.UserId.Should().Be(1);
    }

    [TestCase("demoted-to-editor")]
    [TestCase("demoted-to-viewer")]
    [TestCase("disabled")]
    public async Task AdminHandlers_RefuseAnAdministratorWhoIsNoLongerOne_ThoughTheSessionStillSaysAdmin(string change)
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var key = store.AddKey(21, owner);
        var users = StoredAdministrator(change);

        var revoke = () => new AdminRevokeApiKeyHandler(BuildApiKeys(store), users.Object, TestPermissions.None, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);
        var list = () => new GetAllApiKeysHandler(BuildFactory(store), users.Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        await revoke.Should().ThrowAsync<BeaconForbiddenException>().WithMessage("*administrator*");
        await list.Should().ThrowAsync<BeaconForbiddenException>().WithMessage("*administrator*");
        key.IsRevoked.Should().BeFalse();
        users.Verify(x => x.GetUserByExternalIdAsync("ext-1", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Test]
    public async Task AdminHandlers_AdmitAnAdministratorByTheirStoredAdminRole()
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var key = store.AddKey(21, owner);
        var users = StoredAdministrator("admin-role");

        var page = await new GetAllApiKeysHandler(BuildFactory(store), users.Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        await new AdminRevokeApiKeyHandler(BuildApiKeys(store), users.Object, TestPermissions.None, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        page.Items.Should().ContainSingle().Which.Id.Should().Be(21);
        key.IsRevoked.Should().BeTrue();
    }

    [Test]
    public async Task AnAuditor_ListsEveryUsersKeys_ButRevokesNone_AndAUserAdminDoesBoth()
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var key = store.AddKey(21, owner);
        var users = StoredAdministrator("demoted-to-viewer");
        var auditor = TestPermissions.Holding(BeaconPermissions.Auditor);
        var userAdmin = TestPermissions.Holding(BeaconPermissions.UserAdmin);

        var auditorPage = await new GetAllApiKeysHandler(BuildFactory(store), users.Object, auditor, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        var auditorRevoke = () => new AdminRevokeApiKeyHandler(BuildApiKeys(store), users.Object, auditor, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        auditorPage.Items.Should().ContainSingle().Which.Id.Should().Be(21);
        await auditorRevoke.Should().ThrowAsync<BeaconForbiddenException>();
        key.IsRevoked.Should().BeFalse();

        await new AdminRevokeApiKeyHandler(BuildApiKeys(store), users.Object, userAdmin, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        key.IsRevoked.Should().BeTrue();
    }

    [TestCase(BeaconPermissions.Approver)]
    [TestCase(BeaconPermissions.SecurityAdmin)]
    [TestCase(BeaconPermissions.DataSourceAdmin)]
    [TestCase(BeaconPermissions.MigrationOperator)]
    public async Task EveryUsersKeys_AreListedForAnAuditorOrAUserAdmin_NotForAnotherPermission(string permission)
    {
        var store = new FakeStore();
        store.AddKey(21, store.AddUser(2));
        var users = StoredAdministrator("demoted-to-viewer");

        var userAdminPage = await AllKeys(store, users, TestPermissions.Holding(BeaconPermissions.UserAdmin)).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        var other = () => AllKeys(store, users, TestPermissions.Holding(permission)).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        userAdminPage.Items.Should().ContainSingle().Which.Id.Should().Be(21);
        await other.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(ApiKeyManagementCaller.AdministratorRequired);
    }

    [Test]
    public async Task EveryUsersKeys_SayWhichTheCallerMayRevoke()
    {
        // Key 21 is a plain user's, 22 a super admin's, 23 the caller's own (Beacon user 1).
        var store = new FakeStore();
        store.AddKey(21, store.AddUser(2));
        store.AddKey(22, store.AddUser(5, isSuperAdmin: true));
        store.AddKey(23, store.AddUser(1, userName: "admin"));

        var asUserAdmin = await AllKeys(store, StoredAdministrator("demoted-to-viewer"), TestPermissions.Holding(BeaconPermissions.UserAdmin))
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        var asAuditor = await AllKeys(store, StoredAdministrator("demoted-to-viewer"), TestPermissions.Holding(BeaconPermissions.Auditor))
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        var asAdmin = await AllKeys(store, StoredAdministrator("admin-role"), TestPermissions.None)
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        asUserAdmin.Items.ToDictionary(x => x.Id, x => x.CanRevoke).Should().Equal(new Dictionary<int, bool> { [21] = true, [22] = false, [23] = true });
        asAuditor.Items.Should().OnlyContain(x => !x.CanRevoke, "an Auditor revokes no key");
        asAdmin.Items.Should().OnlyContain(x => x.CanRevoke, "an Admin revokes every key");
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task AUserAdmin_DoesNotRevokeTheKeysOfAUserOnlyAnAdminMayChange(bool ownerIsSuperAdmin, bool revoked)
    {
        var store = new FakeStore();
        var owner = store.AddUser(5, isSuperAdmin: ownerIsSuperAdmin);
        var key = store.AddKey(21, owner);
        var users = StoredAdministrator("demoted-to-viewer");
        var userAdmin = TestPermissions.Holding(BeaconPermissions.UserAdmin);

        var revoke = () => new AdminRevokeApiKeyHandler(BuildApiKeys(store), users.Object, userAdmin, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(CookiePrincipal("admin")))
            .HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        if (revoked)
        {
            await revoke.Should().NotThrowAsync();
        }
        else
        {
            await revoke.Should().ThrowAsync<BeaconForbiddenException>().WithMessage(AdminRevokeApiKeyHandler.ProtectedOwnerMessage);
        }

        key.IsRevoked.Should().Be(revoked);
    }

    [Test]
    public async Task AnAdmin_RevokesTheKeysOfAnotherAdmin()
    {
        var store = new FakeStore();
        var key = store.AddKey(21, store.AddUser(5, isSuperAdmin: true));

        await AdminRevoke(store).HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        key.IsRevoked.Should().BeTrue();
    }

    [Test]
    public async Task OwnerRevoke_StillOnlyRevokesTheCallersOwnKey()
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        store.AddKey(21, owner);
        var apiKeys = new Mock<IApiKeyService>();
        var handler = new RevokeApiKeyHandler(apiKeys.Object, BuildFactory(store), AdminUsers().Object, requestPrincipal: Principal(CookiePrincipal("admin")));

        var act = () => handler.HandleAsync(new RevokeApiKeyCommand(21), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>("another user's key goes through the admin route");
        apiKeys.Verify(x => x.RevokeApiKeyAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task AdminRevoke_RevokesAnyUsersKey_AtTheClocksTime()
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var key = store.AddKey(21, owner);

        await AdminRevoke(store).HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        key.IsRevoked.Should().BeTrue();
        key.RevokedAt.Should().Be(Now.UtcDateTime);
    }

    [Test]
    public async Task RevokingARevokedKey_KeepsTheFirstRevocationTime()
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var first = Now.UtcDateTime.AddDays(-2);
        var key = store.AddKey(21, owner, revokedAt: first);

        await AdminRevoke(store).HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        key.RevokedAt.Should().Be(first);
        store.Saves.Should().BeEmpty("nothing changed");
    }

    [Test]
    public async Task AdminRevoke_LogsTheActingAdministratorAndTheKey_AndNoKeyMaterial()
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        store.AddKey(21, owner);
        var logs = new LogRecorder();
        var handler = new AdminRevokeApiKeyHandler(BuildApiKeys(store), AdminUsers().Object, TestPermissions.None, BuildFactory(store), Options.Create(new RoleMappingOptions()), logs.For<AdminRevokeApiKeyHandler>(), requestPrincipal: Principal(CookiePrincipal("admin")));

        await handler.HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);

        logs.Entries.Should().ContainSingle()
            .Which.Message.Should().Be("API key 21 revoked by administrator 1");
        logs.Contains("sk-sem_").Should().BeFalse();
    }

    [Test]
    public async Task AdminRevoke_OfAnUnknownKey_IsRefused()
    {
        var store = new FakeStore();

        var act = () => AdminRevoke(store).HandleAsync(new AdminRevokeApiKeyCommand(99), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not found*");
    }

    [TestCase("api_key")]
    [TestCase("jwt")]
    public async Task AdminHandlers_RefuseACallerCarryingAnAuthMethod_EvenWithTheAdminRole(string authMethod)
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var key = store.AddKey(21, owner);
        var principal = CookiePrincipal("admin", new Claim(McpCallerClaimTypes.AuthMethod, authMethod));

        var revoke = () => new AdminRevokeApiKeyHandler(BuildApiKeys(store), AdminUsers().Object, TestPermissions.None, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(principal))
            .HandleAsync(new AdminRevokeApiKeyCommand(21), CancellationToken.None);
        var list = () => new GetAllApiKeysHandler(BuildFactory(store), AdminUsers().Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(principal))
            .HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        await revoke.Should().ThrowAsync<BeaconForbiddenException>().WithMessage("*signed-in session*");
        await list.Should().ThrowAsync<BeaconForbiddenException>().WithMessage("*signed-in session*");
        key.IsRevoked.Should().BeFalse();
    }

    [Test]
    public async Task AdminList_ShowsEveryKeyWithItsOwner_ScopesAndProjects_AndFiltersByUser()
    {
        var store = new FakeStore();
        var ada = store.AddUser(2, userName: "ada");
        var bob = store.AddUser(3, userName: "bob");
        var adaKey = store.AddKey(11, ada, scopes: "[\"Read\",\"Admin\"]", projects: "[4,5]");
        store.AddKey(12, bob, revokedAt: Now.UtcDateTime);
        var handler = AdminList(store);

        var all = await handler.HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        var onlyAda = await handler.HandleAsync(new GetAllApiKeysQuery { UserId = 2 }, CancellationToken.None);

        all.TotalCount.Should().Be(2);
        all.Items.Select(x => x.UserName).Should().BeEquivalentTo("ada", "bob");
        all.Items.Single(x => x.Id == 12).IsActive.Should().BeFalse();
        var entry = onlyAda.Items.Should().ContainSingle().Subject;
        entry.Id.Should().Be(adaKey.Id);
        entry.UserId.Should().Be(2);
        entry.Scopes.Should().Equal("Read", "Execute");
        entry.AllowedProjectIds.Should().Equal(4, 5);
        entry.IsActive.Should().BeTrue();
    }

    [Test]
    public async Task AdminList_ListsAnArchivedOwnersKeyUnderTheirName_AsInactive()
    {
        var store = new FakeStore();
        var carol = store.AddUser(2, userName: "carol");
        store.AddKey(11, carol);
        carol.Archive();

        var page = await AdminList(store).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        var entry = page.Items.Should().ContainSingle().Subject;
        entry.UserName.Should().Be("carol");
        entry.IsActive.Should().BeFalse();
    }

    [TestCase("revoked")]
    [TestCase("expired")]
    [TestCase("expires-now")]
    [TestCase("owner-disabled")]
    [TestCase("owner-archived")]
    [TestCase("owner-missing")]
    [TestCase("owner-generation-changed")]
    [TestCase("legacy-past-the-enforced-maximum")]
    public async Task Listings_CallAKeyActiveOnlyWhenValidationWouldAcceptIt(string state)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        var key = store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(1));
        var options = new ApiKeyOptions { MaxLifetimeDays = 30, EnforceMaxLifetimeOnExistingKeys = state.StartsWith("legacy") };
        switch (state)
        {
            case "revoked":
                key.IsRevoked = true;
                break;
            case "expired":
                key.ExpiresAt = Now.UtcDateTime.AddSeconds(-1);
                break;
            case "expires-now":
                key.ExpiresAt = Now.UtcDateTime;
                break;
            case "owner-disabled":
                owner.IsEnabled = false;
                break;
            case "owner-archived":
                owner.Archive();
                break;
            case "owner-missing":
                key.User = null;
                break;
            case "owner-generation-changed":
                owner.ApiKeyGeneration = 1;
                break;
            default:
                key.ExpiresAt = null;
                key.CreatedTime = Now.UtcDateTime.AddDays(-31);
                break;
        }

        var adminEntry = (await AdminList(store, options).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None)).Items.Single();
        var validated = await BuildApiKeys(store, options).ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        adminEntry.IsActive.Should().BeFalse();
        validated.Should().BeNull("the listing and validation apply one rule");
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task OwnList_CallsAKeyActiveByTheSameRule(bool ownerDisabled, bool active)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(1));
        var users = AdminUsers(enabled: !ownerDisabled);
        var handler = new GetApiKeysHandler(BuildFactory(store), users.Object, Options.Create(new ApiKeyOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        var page = await handler.HandleAsync(new GetApiKeysQuery(), CancellationToken.None);

        page.Items.Should().ContainSingle().Which.IsActive.Should().Be(active);
    }

    [TestCase(0, false)]
    [TestCase(1, true)]
    public async Task OwnList_CallsAKeyActiveOnlyInTheCallersCurrentGeneration(int keyGeneration, bool active)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        var key = store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(1));
        key.OwnerGeneration = keyGeneration;
        var handler = new GetApiKeysHandler(BuildFactory(store), AdminUsers(apiKeyGeneration: 1).Object, Options.Create(new ApiKeyOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        var page = await handler.HandleAsync(new GetApiKeysQuery(), CancellationToken.None);

        page.Items.Should().ContainSingle().Which.IsActive.Should().Be(active);
    }

    [Test]
    public async Task OwnList_ShowsOnlyTheCallersKeys_WithTheirScopesAndProjects()
    {
        var store = new FakeStore();
        var admin = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        var other = store.AddUser(2);
        store.AddKey(11, admin, scopes: "[\"Read\",\"Admin\"]", projects: "[4]", expiresAt: Now.UtcDateTime.AddDays(1));
        store.AddKey(12, other);
        var handler = new GetApiKeysHandler(BuildFactory(store), AdminUsers().Object, Options.Create(new ApiKeyOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        var page = await handler.HandleAsync(new GetApiKeysQuery(), CancellationToken.None);

        var entry = page.Items.Should().ContainSingle().Subject;
        entry.Id.Should().Be(11);
        entry.Scopes.Should().Equal("Read", "Execute");
        entry.AllowedProjectIds.Should().Equal(4);
        entry.IsActive.Should().BeTrue();
    }

    [Test]
    public async Task OwnListQuery_FiltersOnTheCallersUserId_Translates()
    {
        // The handler's own query against the Npgsql provider, without a database.
        var capture = new SqlCapture().ThenScalar(1).ThenNoRows();
        var handler = new GetApiKeysHandler(capture.Factory(), AdminUsers().Object, Options.Create(new ApiKeyOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        await handler.HandleAsync(new GetApiKeysQuery(), CancellationToken.None);

        var sql = capture.Commands.Should().HaveCount(2).And.Subject.Last();
        sql.Should().Contain("FROM beacon.api_key_credentials");
        sql.Should().Contain("WHERE a.user_id = @");
        sql.Should().Contain("allowed_project_ids");
        sql.Should().Contain("a.owner_generation");
        sql.Should().Contain("ORDER BY a.created_time DESC");
    }

    [Test]
    public async Task LegacyKeyWithoutExpiry_StaysActive_UnlessTheMaximumIsEnforced()
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        var key = store.AddKey(11, owner);
        key.CreatedTime = Now.UtcDateTime.AddDays(-400);

        var kept = await AdminList(store).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);
        var keptValid = await BuildApiKeys(store).ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        kept.Items.Single().IsActive.Should().BeTrue();
        keptValid.Should().NotBeNull();
    }

    // ── Owner inactivity (Beacon:ApiKeys:MaxOwnerInactivityDays) ─────────────

    [TestCase(31, false)]
    [TestCase(29, true)]
    public async Task AKeyOfAnOwnerWhoHasNotSignedInForTooLong_IsRefusedWithItsReason_AndListedInactive(int daysSinceSignIn, bool works)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        owner.LastLoginAt = Now.UtcDateTime.AddDays(-daysSinceSignIn);
        store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(10));
        var options = new ApiKeyOptions { MaxOwnerInactivityDays = 30 };
        var logs = new LogRecorder();

        var entry = (await AdminList(store, options).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None)).Items.Single();
        var validate = () => BuildApiKeys(store, options, logs).ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        entry.IsActive.Should().Be(works, "the listing and validation apply one rule");
        if (works)
        {
            (await validate()).Should().NotBeNull();
            return;
        }

        var refusal = await validate.Should().ThrowAsync<ApiKeyOwnerInactiveException>();
        refusal.Which.Message.Should().Contain("has not signed in to Beacon for 30 days").And.NotContain("admin");
        logs.Entries.Should().ContainSingle(x => x.Message == "API key 11 refused: owner_inactive");
    }

    [TestCase(40, false)]
    [TestCase(1, true)]
    public async Task AnOwnerWhoNeverSignedIn_CountsFromTheAccountsCreation(int accountAgeDays, bool works)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        owner.CreatedTime = Now.UtcDateTime.AddDays(-accountAgeDays);
        store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(10));
        var options = new ApiKeyOptions { MaxOwnerInactivityDays = 30 };

        var validate = () => BuildApiKeys(store, options).ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        if (works)
        {
            (await validate()).Should().NotBeNull();
        }
        else
        {
            await validate.Should().ThrowAsync<ApiKeyOwnerInactiveException>();
        }
    }

    // The rule's boundary: a key stops working the instant the owner's last sign-in is MaxOwnerInactivityDays old.
    [TestCase(0, false)]
    [TestCase(1, true)]
    public async Task AKeyStopsWorking_ExactlyMaxOwnerInactivityDaysAfterTheOwnersLastSignIn(int secondsLeft, bool works)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        owner.LastLoginAt = Now.UtcDateTime.AddDays(-30).AddSeconds(secondsLeft);
        store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(10));
        var options = new ApiKeyOptions { MaxOwnerInactivityDays = 30 };

        var entry = (await AdminList(store, options).HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None)).Items.Single();
        var validate = () => BuildApiKeys(store, options).ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        entry.IsActive.Should().Be(works);
        if (works)
        {
            (await validate()).Should().NotBeNull();
        }
        else
        {
            await validate.Should().ThrowAsync<ApiKeyOwnerInactiveException>();
        }
    }

    // The caller's own key list applies the rule to the caller's last sign-in, or, without one, to the account's creation.
    [TestCase(31, null, false)]
    [TestCase(29, null, true)]
    [TestCase(null, 40, false)]
    [TestCase(null, 1, true)]
    public async Task OwnList_CallsAKeyInactive_WhenItsOwnerHasNotSignedInForTooLong(int? daysSinceSignIn, int? accountAgeDays, bool active)
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(10));
        var users = AdminUsers(
            lastLoginAt: daysSinceSignIn == null ? null : Now.UtcDateTime.AddDays(-daysSinceSignIn.Value),
            createdTime: Now.UtcDateTime.AddDays(-(accountAgeDays ?? 400)));
        var handler = new GetApiKeysHandler(
            BuildFactory(store),
            users.Object,
            Options.Create(new ApiKeyOptions { MaxOwnerInactivityDays = 30 }),
            new FakeTimeProvider(Now),
            requestPrincipal: Principal(CookiePrincipal("admin")));

        var page = await handler.HandleAsync(new GetApiKeysQuery(), CancellationToken.None);

        page.Items.Should().ContainSingle().Which.IsActive.Should().Be(active);
    }

    // The own list reads the caller through the user store: its lookup carries the last sign-in and the creation time.
    [TestCase(false, "u.last_login_at", "u.created_time")]
    [TestCase(true, "[u].[LastLoginAt]", "[u].[CreatedTime]")]
    public async Task TheCallersLookup_ReadsTheirLastSignInAndCreation_Translates(bool sqlServer, string lastSignIn, string created)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).ThenNoRows();
        var users = new UserManagementService(capture.Factory(), Mock.Of<IPasswordHasher>(), Mock.Of<IRoleService>(), new BeaconConfiguration(), new FakeTimeProvider(Now), new RecordingSecurityAudit());

        await users.GetUserByExternalIdAsync("ext-1", CancellationToken.None);

        capture.Commands.Should().ContainSingle().Which.Should().Contain(lastSignIn).And.Contain(created);
    }

    [Test]
    public async Task OwnerInactivity_IsOffByDefault()
    {
        var store = new FakeStore();
        var owner = store.AddUser(1, userName: "admin", isSuperAdmin: true);
        owner.CreatedTime = Now.UtcDateTime.AddDays(-1000);
        store.AddKey(11, owner, expiresAt: Now.UtcDateTime.AddDays(10));

        var validated = await BuildApiKeys(store).ValidateApiKeyAsync(PlainTextKey, CancellationToken.None);

        validated.Should().NotBeNull();
    }

    [Test]
    public async Task TheMiddleware_AnswersAnInactiveOwnersKeyWith401AndTheReason()
    {
        var apiKeys = new Mock<IApiKeyService>();
        apiKeys
            .Setup(x => x.ValidateApiKeyAsync(PlainTextKey, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ApiKeyOwnerInactiveException(30));
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        context.Request.Path = "/beacon/api/queries";
        context.Request.Headers.Authorization = $"Bearer {PlainTextKey}";
        context.Response.Body = new MemoryStream();
        var reachedNext = false;
        var middleware = new ApiKeyAuthMiddleware(_ =>
        {
            reachedNext = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, apiKeys.Object, NullLogger<ApiKeyAuthMiddleware>.Instance);

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        body.Should().Contain("has not signed in to Beacon for 30 days");
        reachedNext.Should().BeFalse();
        context.User.Identity?.IsAuthenticated.Should().NotBe(true);
    }

    [TestCase(false, "COALESCE(u.last_login_at, u.created_time)")]
    [TestCase(true, "COALESCE([u].[LastLoginAt], [u].[CreatedTime])")]
    public async Task AdminListQuery_ReadsTheOwnersLastSignIn_Translates(bool sqlServer, string expected)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).ThenScalar(1).ThenNoRows();
        var handler = new GetAllApiKeysHandler(capture.Factory(), AdminUsers().Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        await handler.HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        capture.Commands.Should().HaveCount(2).And.Subject.Last().Should().Contain(sqlServer ? EfVersionSql.OnSqlServer(expected) : expected);
    }

    // ── Sessions follow the user's lifecycle (security stamp) ────────────────

    [Test]
    public async Task DisablingEnablingResettingOrChangingThePasswordAndArchiving_EachSignOutEverySessionOfTheUser()
    {
        var store = new FakeStore();
        store.AddUser(1, isSuperAdmin: true);
        var user = store.AddUser(2);
        user.IsInternalUser = true;
        user.PasswordHash = "hash";
        user.PasswordSalt = "salt";
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(x => x.HashPassword(It.IsAny<string>())).Returns(("new-hash", "new-salt"));
        hasher.Setup(x => x.VerifyPassword("current", It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        var users = new UserManagementService(BuildFactory(store), hasher.Object, Mock.Of<IRoleService>(), new BeaconConfiguration(), new FakeTimeProvider(Now), new RecordingSecurityAudit());
        var stamps = new List<string?>();

        (await users.ToggleUserEnabledAsync(2, CancellationToken.None)).Success.Should().BeTrue();
        stamps.Add(user.SecurityStamp);
        (await users.ToggleUserEnabledAsync(2, CancellationToken.None)).Success.Should().BeTrue();
        stamps.Add(user.SecurityStamp);
        (await users.ResetPasswordAsync(2, "Aa1!aaaaaaaa", CancellationToken.None)).Success.Should().BeTrue();
        stamps.Add(user.SecurityStamp);
        (await users.ChangePasswordAsync(2, "current", "Bb2@bbbbbbbb", CancellationToken.None)).Success.Should().BeTrue();
        stamps.Add(user.SecurityStamp);
        (await users.DeleteUserAsync(2, CancellationToken.None)).Success.Should().BeTrue();
        stamps.Add(user.SecurityStamp);

        stamps.Should().NotContainNulls().And.OnlyHaveUniqueItems("each change gives the user a new stamp");
    }

    [TestCase("display-name", false)]
    [TestCase("same-email-written-empty", false)]
    [TestCase("user-name", true)]
    [TestCase("email", true)]
    [TestCase("disable", true)]
    public async Task UpdatingAUser_SignsOutTheirSessions_WhenWhatTheySignInWithOrWhetherTheyMayChanges(string change, bool signsOut)
    {
        var store = new FakeStore();
        var user = store.AddUser(2);
        user.SecurityStamp = "before";
        var request = new Core.Models.UserManagement.UpdateUserRequest
        {
            UserId = 2,
            UserName = change == "user-name" ? "renamed" : user.UserName,
            Email = change switch
            {
                "same-email-written-empty" => string.Empty,
                "email" => "ben@example.test",
                _ => null
            },
            DisplayName = "Ben",
            IsEnabled = change != "disable"
        };

        (await BuildUsers(store).UpdateUserAsync(request, CancellationToken.None)).Success.Should().BeTrue();

        (user.SecurityStamp != "before").Should().Be(signsOut);
    }

    [Test]
    public async Task AdminListQuery_KeepsArchivedOwners_Translates()
    {
        // The handler's own query, run against the Npgsql provider without a database: the owner join must not drop
        // archived users, and their state is read from the join.
        var capture = new SqlCapture().ThenScalar(1).ThenNoRows();
        var handler = new GetAllApiKeysHandler(capture.Factory(), AdminUsers().Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        await handler.HandleAsync(new GetAllApiKeysQuery { UserId = 2 }, CancellationToken.None);

        var sql = capture.Commands.Should().HaveCount(2).And.Subject.Last();
        sql.Should().Contain("FROM beacon.api_key_credentials");
        sql.Should().Contain("LEFT JOIN beacon.users");
        sql.Should().Contain("user_id");
        sql.Should().Contain("archived_time IS NOT NULL");
        sql.Should().Contain("max_document_audience", "the list says what a key is served");
        sql.Should().NotContain("archived_time IS NULL");
    }

    [Test]
    public async Task AdminListQuery_ComparesEachKeyWithItsOwnersGeneration_Translates()
    {
        // A key stored after its owner's generation moved on is listed inactive: the comparison runs in the query.
        var capture = new SqlCapture().ThenScalar(1).ThenNoRows();
        var handler = new GetAllApiKeysHandler(capture.Factory(), AdminUsers().Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

        await handler.HandleAsync(new GetAllApiKeysQuery(), CancellationToken.None);

        var sql = capture.Commands.Should().HaveCount(2).And.Subject.Last();
        sql.Should().MatchRegex(@"u\.id IS NOT NULL AND u\.api_key_generation = a\d*\.owner_generation\b[^,]* AS ""OwnerGenerationIsCurrent""");
    }

    [TestCase("GET", "/beacon/api/api-keys/admin")]
    [TestCase("DELETE", "/beacon/api/api-keys/admin/21")]
    public async Task AdminEndpoints_AdmitOnlyTheAdminRole_InASignedInSession(string method, string path)
    {
        var mediator = new Mock<IMediator>();
        mediator
            .Setup(x => x.Send(It.IsAny<GetAllApiKeysQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedList<AdminApiKeyEntry>.Create([], 0, 20));
        await using var app = await StartApiAsync(mediator);

        var admin = await SendAsync(app, method, path, principal: "admin");
        var editor = await SendAsync(app, method, path, principal: "editor");
        var bearerAdmin = await SendAsync(app, method, path, principal: "jwt-admin");
        var executeKey = await SendAsync(app, method, path, apiKey: PlainTextKey);

        admin.IsSuccessStatusCode.Should().BeTrue();
        editor.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        bearerAdmin.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a bearer token is not a signed-in session");
        executeKey.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an API key never carries a role");
        mediator.Invocations.Should().HaveCount(1, "only the administrator's request reaches the handler");
    }

    [TestCase("GET", "/beacon/api/api-keys/admin")]
    [TestCase("DELETE", "/beacon/api/api-keys/admin/21")]
    public async Task AdminEndpoints_Answer403_WhenTheSessionStillSaysAdmin_ButTheUserStoreNoLongerDoes(string method, string path)
    {
        var store = new FakeStore();
        var owner = store.AddUser(2);
        var key = store.AddKey(21, owner);
        var users = StoredAdministrator("demoted-to-editor");
        var mediator = new Mock<IMediator>();
        await using var app = await StartApiAsync(mediator, users.Object);
        var accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
        mediator
            .Setup(x => x.Send(It.IsAny<GetAllApiKeysQuery>(), It.IsAny<CancellationToken>()))
            .Returns((GetAllApiKeysQuery query, CancellationToken ct) =>
                new GetAllApiKeysHandler(BuildFactory(store), users.Object, TestPermissions.None, Options.Create(new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: TestRequestPrincipal.Of(accessor))
                    .HandleAsync(query, ct));
        mediator
            .Setup(x => x.Send(It.IsAny<AdminRevokeApiKeyCommand>(), It.IsAny<CancellationToken>()))
            .Returns((AdminRevokeApiKeyCommand command, CancellationToken ct) =>
                new AdminRevokeApiKeyHandler(BuildApiKeys(store), users.Object, TestPermissions.None, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: TestRequestPrincipal.Of(accessor))
                    .HandleAsync(command, ct));

        var response = await SendAsync(app, method, path, principal: "admin");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        mediator.Invocations.Should().HaveCount(1, "the session's Admin claim passes the route; the handler refuses");
        key.IsRevoked.Should().BeFalse();
    }

    [TestCase("GET", "/beacon/api/api-keys", null)]
    [TestCase("POST", "/beacon/api/api-keys", "{\"name\":\"ci\",\"scopes\":[\"Read\"]}")]
    [TestCase("DELETE", "/beacon/api/api-keys/5", null)]
    public async Task OwnKeyEndpoints_RefuseKeysAndBearerTokens(string method, string path, string? json)
    {
        var mediator = new Mock<IMediator>();
        await using var app = await StartApiAsync(mediator);

        var executeKey = await SendAsync(app, method, path, apiKey: PlainTextKey, json: json);
        var bearer = await SendAsync(app, method, path, principal: "jwt-admin", json: json);

        executeKey.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        bearer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        mediator.Invocations.Should().BeEmpty("keys are managed from a signed-in session only");
    }

    private static UserManagementService BuildUsers(FakeStore store) =>
        new(BuildFactory(store), Mock.Of<IPasswordHasher>(), Mock.Of<IRoleService>(), new BeaconConfiguration(), new FakeTimeProvider(Now), new RecordingSecurityAudit());

    private static ApiKeyService BuildApiKeys(FakeStore store, ApiKeyOptions? options = null, LogRecorder? logs = null) =>
        new(
            BuildFactory(store),
            Options.Create(options ?? new ApiKeyOptions()),
            new FakeTimeProvider(Now),
            new RecordingSecurityAudit(),
            TestProjectAccess.Actors(),
            logs?.For<ApiKeyService>() ?? NullLogger<ApiKeyService>.Instance);

    private static AdminRevokeApiKeyHandler AdminRevoke(FakeStore store) =>
        new(BuildApiKeys(store), AdminUsers().Object, TestPermissions.None, BuildFactory(store), Options.Create(new RoleMappingOptions()), NullLogger<AdminRevokeApiKeyHandler>.Instance, requestPrincipal: Principal(CookiePrincipal("admin")));

    private static GetAllApiKeysHandler AdminList(FakeStore store, ApiKeyOptions? options = null) =>
        new(BuildFactory(store), AdminUsers().Object, TestPermissions.None, Options.Create(options ?? new ApiKeyOptions()), Options.Create(new RoleMappingOptions()), new FakeTimeProvider(Now), requestPrincipal: Principal(CookiePrincipal("admin")));

    // The signed-in administrator behind CookiePrincipal: Users.ExternalId "ext-1", Beacon user id 1.
    private static Mock<IUserManagementService> AdminUsers(
        bool enabled = true,
        int apiKeyGeneration = 0,
        DateTime? lastLoginAt = null,
        DateTime createdTime = default)
    {
        var users = new Mock<IUserManagementService>();
        users
            .Setup(x => x.GetUserByExternalIdAsync("ext-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BeaconUserData
            {
                Id = 1,
                ExternalId = "ext-1",
                UserName = "admin",
                IsSuperAdmin = true,
                IsEnabled = enabled,
                ApiKeyGeneration = apiKeyGeneration,
                LastLoginAt = lastLoginAt,
                CreatedTime = createdTime
            });
        return users;
    }

    // The user behind CookiePrincipal("admin") as the user store has them now, after a change the session's claims do
    // not show: demoted, disabled, or still holding the Admin role (without being a super admin).
    private static GetAllApiKeysHandler AllKeys(FakeStore store, Mock<IUserManagementService> users, IBeaconPermissionAccessor permissions)
    {
        return new GetAllApiKeysHandler(
            BuildFactory(store),
            users.Object,
            permissions,
            Options.Create(new ApiKeyOptions()),
            Options.Create(new RoleMappingOptions()),
            new FakeTimeProvider(Now),
            requestPrincipal: Principal(CookiePrincipal("admin")));
    }

    private static Mock<IUserManagementService> StoredAdministrator(string change)
    {
        var role = change switch
        {
            "demoted-to-editor" => new BeaconRoleData { Name = RoleService.RoleNames.Editor, Level = RoleService.RoleLevels.Editor },
            "demoted-to-viewer" => new BeaconRoleData { Name = RoleService.RoleNames.Viewer, Level = RoleService.RoleLevels.Viewer },
            _ => new BeaconRoleData { Name = RoleService.RoleNames.Admin, Level = RoleService.RoleLevels.Admin }
        };
        var users = new Mock<IUserManagementService>();
        users
            .Setup(x => x.GetUserByExternalIdAsync("ext-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BeaconUserData
            {
                Id = 1,
                ExternalId = "ext-1",
                UserName = "admin",
                IsEnabled = change != "disabled",
                Roles = [role]
            });
        return users;
    }

    private static IBeaconRequestPrincipal Principal(ClaimsPrincipal principal) =>
        TestRequestPrincipal.For(principal);

    private static Core.Models.UserManagement.UpdateUserRequest Update(int userId, bool isEnabled) =>
        new() { UserId = userId, UserName = $"user{userId}", IsEnabled = isEnabled };

    private static Task<HttpResponseMessage> SendAsync(WebApplication app, string method, string path, string? principal = null, string? apiKey = null, string? json = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (json != null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (principal == "jwt-admin")
        {
            // A REST bearer caller: its middleware's identity and marker, its header, and no antiforgery token.
            request.Headers.Add(TestPrincipalHeader, principal);
            request.Headers.Add("Authorization", "Bearer header.payload.signature");
        }
        else if (principal != null)
        {
            request.Headers.Add(TestPrincipalHeader, principal);

            // A cookie session's mutation carries the antiforgery pair GET /beacon/api/csrf would have issued.
            var tokens = app.Services
                .GetRequiredService<IAntiforgery>()
                .GetAndStoreTokens(new DefaultHttpContext { RequestServices = app.Services, User = CookiePrincipal(principal) });
            request.Headers.Add("Cookie", $"{AntiforgeryCookieName}={tokens.CookieToken}");
            request.Headers.Add("X-XSRF-TOKEN", tokens.RequestToken);
        }

        if (apiKey != null)
        {
            request.Headers.Add("Authorization", $"Bearer {apiKey}");
        }

        return app.GetTestClient().SendAsync(request);
    }

    private static async Task<WebApplication> StartApiAsync(Mock<IMediator> mediator, IUserManagementService? users = null)
    {
        var apiKeys = new Mock<IApiKeyService>();
        apiKeys
            .Setup(x => x.ValidateApiKeyAsync(PlainTextKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiKeyCredential
            {
                Id = 3,
                UserId = 1,
                Name = "automation",
                KeyHash = "hash",
                KeyPrefix = "sk-sem_",
                Scopes = "[\"Execute\"]",
                User = new BeaconUser { Id = 1, UserName = "root", ExternalId = "ext-1", IsEnabled = true }
            });

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(mediator.Object);
        builder.Services.AddSingleton(apiKeys.Object);
        builder.Services.AddSingleton(new BeaconConfiguration());
        builder.Services.AddSingleton(Mock.Of<IActorUserResolver>());
        builder.Services.AddSingleton(Mock.Of<IBeaconAuthorizationProvider>());
        builder.Services.AddSingleton(Mock.Of<IBeaconUserContext>());
        builder.Services.AddSingleton(users ?? Mock.Of<IUserManagementService>());
        builder.Services.AddSingleton(Mock.Of<IDbContextFactory<BeaconContext>>());
        builder.Services.AddSingleton(new BeaconApiOptions { Realtime = false });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAntiforgery(x =>
        {
            x.Cookie.Name = AntiforgeryCookieName;
            x.HeaderName = "X-XSRF-TOKEN";
        });
        builder.Services.AddBeaconApiAuthorization();
        builder.Services.AddWebRequestPrincipal();
        builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, StatusCodeResultHandler>();

        var app = builder.Build();

        // The host's own exception handling, behind the API group's mapping of Beacon's refusals.
        app.UseApiExceptionHandler("/beacon/api");
        app.UseMiddleware<ApiKeyAuthMiddleware>();
        app.Use((context, next) =>
        {
            // Stands in for the cookie middleware.
            if (context.Request.Headers.TryGetValue(TestPrincipalHeader, out var kind))
            {
                context.User = CookiePrincipal(kind.ToString());
            }

            return next(context);
        });
        app.UseRouting();
        app.UseAuthorization();
        app.MapBeaconApi();
        await app.StartAsync();

        return app;
    }

    private static ClaimsPrincipal CookiePrincipal(string role, params Claim[] extra) =>
        role == "jwt-admin"
            ? new(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "ext-1"), new Claim(ClaimTypes.Role, "Admin"), new Claim(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.JwtAuthMethod)],
                "Bearer"))
            : new(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "ext-1"), new Claim(ClaimTypes.Role, role == "admin" ? "Admin" : "Editor"), .. extra],
                "Beacon.Auth"));

    private static IDbContextFactory<BeaconContext> BuildFactory(FakeStore store)
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new FakeBeaconContext(store));
        return factory.Object;
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    private sealed record SaveSnapshot(bool UserEnabled, bool UserArchived, int ActiveKeysOfUser, int ApiKeyGeneration);

    private sealed class FakeStore
    {
        private int _trackedUserId;

        public List<BeaconUser> Users { get; } = [];

        public List<ApiKeyCredential> Keys { get; } = [];

        /// <summary>The tracked user (the first one added) and their active keys, as each save sees them.</summary>
        public List<SaveSnapshot> Saves { get; } = [];

        public BeaconUser AddUser(int id, bool isSuperAdmin = false, string? userName = null, bool enabled = true)
        {
            var user = new BeaconUser { Id = id, ExternalId = $"ext-{id}", UserName = userName ?? $"user{id}", IsEnabled = enabled, IsSuperAdmin = isSuperAdmin };
            if (Users.Count == 0)
            {
                _trackedUserId = id;
            }

            Users.Add(user);
            return user;
        }

        public ApiKeyCredential AddKey(int id, BeaconUser owner, DateTime? revokedAt = null, string scopes = "[\"Read\"]", string? projects = null, DateTime? expiresAt = null)
        {
            var key = new ApiKeyCredential
            {
                Id = id,
                UserId = owner.Id,
                User = owner,
                Name = $"key{id}",
                KeyHash = Keys.Count == 0 ? Hash(PlainTextKey) : $"hash-{id}",
                KeyPrefix = PlainTextKey[..16],
                Scopes = scopes,
                AllowedProjectIds = projects,
                IsRevoked = revokedAt != null,
                RevokedAt = revokedAt,
                ExpiresAt = expiresAt,
                CreatedTime = Now.UtcDateTime.AddDays(-1)
            };
            Keys.Add(key);
            return key;
        }

        // A key added through the set, as the database stores and joins it: an id, and its owner.
        public void StoreKey(ApiKeyCredential key)
        {
            key.Id = 100 + Keys.Count;
            key.User = Users.FirstOrDefault(x => x.Id == key.UserId);
            Keys.Add(key);
        }

        public void RecordSave()
        {
            var user = Users.First(x => x.Id == _trackedUserId);
            Saves.Add(new SaveSnapshot(
                user.IsEnabled,
                user.ArchivedTime != null,
                Keys.Count(x => x.UserId == user.Id && !x.IsRevoked),
                user.ApiKeyGeneration));
        }
    }

    private sealed class FakeBeaconContext(FakeStore store) : BeaconContext(ContextOptions, "beacon")
    {
        private static readonly DbContextOptions<FakeBeaconContext> ContextOptions =
            new DbContextOptionsBuilder<FakeBeaconContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(new SqlCapture().OfflineInterceptors())
                .Options;

        public override DbSet<TEntity> Set<TEntity>()
        {
            if (typeof(TEntity) == typeof(BeaconUser))
            {
                return (DbSet<TEntity>)(object)BuildSet(store.Users, x => x.Id);
            }

            if (typeof(TEntity) == typeof(ApiKeyCredential))
            {
                return (DbSet<TEntity>)(object)BuildSet(store.Keys, x => x.Id, store.StoreKey);
            }

            return base.Set<TEntity>();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            store.RecordSave();
            return Task.FromResult(0);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
            SaveChangesAsync(cancellationToken);
    }

    private static DbSet<T> BuildSet<T>(List<T> backing, Func<T, int> key, Action<T>? add = null) where T : class
    {
        var data = backing.AsQueryable();
        var set = new Mock<DbSet<T>>();
        if (add != null)
        {
            set.Setup(x => x.Add(It.IsAny<T>())).Callback(add);
        }

        set.As<IAsyncEnumerable<T>>()
            .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(() => new TestAsyncEnumerator<T>(backing.GetEnumerator()));
        set.As<IQueryable<T>>().Setup(x => x.Provider).Returns(new TestAsyncQueryProvider<T>(data.Provider));
        set.As<IQueryable<T>>().Setup(x => x.Expression).Returns(data.Expression);
        set.As<IQueryable<T>>().Setup(x => x.ElementType).Returns(data.ElementType);
        set.As<IQueryable<T>>().Setup(x => x.GetEnumerator()).Returns(() => backing.GetEnumerator());
        set.Setup(x => x.FindAsync(It.IsAny<object?[]?>(), It.IsAny<CancellationToken>()))
            .Returns((object?[]? keys, CancellationToken _) =>
                new ValueTask<T?>(backing.FirstOrDefault(x => key(x) == (int)keys![0]!)));
        return set.Object;
    }

    /// <summary>Writes 401/403 directly so no authentication scheme is needed for Forbid/Challenge.</summary>
    private sealed class StatusCodeResultHandler : IAuthorizationMiddlewareResultHandler
    {
        public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Succeeded)
            {
                return next(context);
            }

            context.Response.StatusCode = authorizeResult.Forbidden
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
    }
}
