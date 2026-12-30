using System.Security.Claims;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Handlers.McpSettings;
using Beacon.Core.Mcp;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using Beacon.Core.Data.Enums;

namespace Beacon.Tests.Unit.ExternalAccess;

/// <summary>
/// Project grants an Admin stores in Beacon: how they are checked and kept, how they add to the configured ones, and
/// that the caller mapper, the reconciler and the hand rules read the two together (§4.7: rows served from lists).
/// </summary>
[TestFixture]
public class McpCallerGrantsTests
{
    private const string TenantId = "11111111-2222-3333-4444-555555555555";
    private const string Audience = "api://beacon-mcp";
    private const string GroupId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private const int Ada = 11;
    private const int ViewerRole = 1;
    private const int EditorRole = 2;
    private const int Sales = 7;
    private const int Finance = 8;
    private const int Legal = 9;

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void AKeyInBothSets_GetsTheProjectsOfBoth_AndTheHigherRole()
    {
        var configured = new McpUserCallerOptions
        {
            GroupProjects = { ["Beacon.Sales"] = [Sales] },
            AccessMappings =
            {
                ["Beacon.Sales"] = new McpAccessMappingOptions
                {
                    GlobalRole = "Viewer",
                    Projects = { [Sales.ToString()] = "Editor", [Finance.ToString()] = "Viewer" }
                }
            }
        };
        var stored = McpCallerGrantRules.Normalise(
            new Dictionary<string, IReadOnlyList<int>> { ["beacon.sales"] = [Finance, Sales], [GroupId] = [Legal] },
            new Dictionary<string, McpCallerAccessGrant>
            {
                ["BEACON.SALES"] = new("Editor", new Dictionary<int, string> { [Sales] = "Viewer", [Finance] = "Editor", [Legal] = "Viewer" })
            });

        var merged = McpCallerGrantRules.Merge(configured, stored);

        merged.GroupProjects["Beacon.Sales"].Should().BeEquivalentTo([Sales, Finance]);
        merged.GroupProjects[GroupId].Should().Equal(Legal);
        var grant = ExternalAccessMappings.GrantOf(merged, ExternalAccessMappings.MatchedKeys(merged, Set("beacon.sales"), Set()));
        grant.GlobalRole.Should().Be("Editor");
        grant.Projects.Should().BeEquivalentTo(new Dictionary<int, ProjectRole>
        {
            [Sales] = ProjectRole.Editor,
            [Finance] = ProjectRole.Editor,
            [Legal] = ProjectRole.Viewer
        });
        configured.GroupProjects["Beacon.Sales"].Should().Equal([Sales], "the bound options are never changed");
        configured.AccessMappings["Beacon.Sales"].GlobalRole.Should().Be("Viewer");
    }

    [Test]
    public void Merge_CarriesEveryOtherUserOption_AsConfigured()
    {
        var configured = new McpUserCallerOptions
        {
            Enabled = true,
            RequiredRoles = ["Mcp.Analyst"],
            RequiredGroups = [GroupId],
            AllowAnyTenantUser = true,
            ProjectIds = [Sales],
            HostClaimMappings = { ["Mcp.Analyst"] = [new McpHostClaimOptions { Type = "permission", Value = "read" }] },
            ManageMembership = McpMembershipManagement.Managed,
            Scope = McpCallerScope.Read,
            MaxDocumentAudience = DocumentAudience.Public,
            AutoProvision = false,
            DefaultRoleName = "Editor"
        };

        var merged = McpCallerGrantRules.Merge(configured, StoredProjects("Mcp.Analyst", Finance));

        merged.Should().NotBeSameAs(configured);
        merged.Should().BeEquivalentTo(
            configured,
            x => x.Excluding(y => y.GroupProjects),
            "a user option added later must be copied by Merge too");
        typeof(McpUserCallerOptions).GetProperties().Select(x => x.Name).Should().BeEquivalentTo(
            [
                nameof(McpUserCallerOptions.Enabled), nameof(McpUserCallerOptions.RequiredRoles), nameof(McpUserCallerOptions.RequiredGroups),
                nameof(McpUserCallerOptions.AllowAnyTenantUser), nameof(McpUserCallerOptions.ProjectIds), nameof(McpUserCallerOptions.GroupProjects),
                nameof(McpUserCallerOptions.HostClaimMappings), nameof(McpUserCallerOptions.AccessMappings), nameof(McpUserCallerOptions.ManageMembership),
                nameof(McpUserCallerOptions.Scope), nameof(McpUserCallerOptions.MaxDocumentAudience), nameof(McpUserCallerOptions.AutoProvision), nameof(McpUserCallerOptions.DefaultRoleName)
            ],
            "Merge copies each property by name: copy a new one there and list it here");
    }

    [Test]
    public void WithNothingStored_TheConfiguredOptionsAreUsedAsTheyAre()
    {
        var configured = new McpUserCallerOptions { GroupProjects = { ["Beacon.Sales"] = [Sales] } };

        McpCallerGrantRules.Merge(configured, McpCallerGrants.None).Should().BeSameAs(configured);
    }

    [Test]
    public void AStoredMapping_ChangesTheConfigurationStamp()
    {
        var configured = new McpUserCallerOptions { ManageMembership = McpMembershipManagement.Additive };
        var first = McpCallerGrantRules.Merge(configured, StoredMapping("Beacon.Sales", null, (Sales, "Viewer")));
        var second = McpCallerGrantRules.Merge(configured, StoredMapping("Beacon.Sales", null, (Sales, "Editor")));

        var stamps = new[]
        {
            ExternalAccessMappings.ConfigurationStamp(configured),
            ExternalAccessMappings.ConfigurationStamp(first),
            ExternalAccessMappings.ConfigurationStamp(second)
        };

        stamps.Should().OnlyHaveUniqueItems();
    }

    [TestCase("Admin", "a global role other than Viewer or Editor")]
    [TestCase("SecurityAdmin", "a global role other than Viewer or Editor")]
    public void AGlobalRoleAboveEditor_IsRefused(string role, string reason)
    {
        var act = () => McpCallerGrantRules.Normalise(null, Mappings("Beacon.Sales", new(role, new Dictionary<int, string>())));

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{reason}*");
    }

    [Test]
    public void GrantsThatCannotBeStored_AreRefused()
    {
        var longKey = new string('k', McpCallerGrantRules.MaxKeyLength + 1);
        var tooMany = Enumerable.Range(1, McpCallerGrantRules.MaxEntriesPerList + 1)
            .ToDictionary(x => $"role-{x}", _ => (IReadOnlyList<int>)[Sales]);
        var tooLong = Enumerable.Range(1, 800).ToList();

        var tooLongMapping = Enumerable.Range(1, 200).ToDictionary(x => x, _ => "Viewer");
        var tooManyMappings = Enumerable.Range(1, McpCallerGrantRules.MaxEntriesPerList + 1)
            .ToDictionary(x => $"role-{x}", _ => new McpCallerAccessGrant("Viewer", new Dictionary<int, string>()));

        var refused = new (Action Act, string Reason)[]
        {
            (() => McpCallerGrantRules.Normalise(Projects("", Sales), null), "*empty key*"),
            (() => McpCallerGrantRules.Normalise(Projects("   ", Sales), null), "*empty key*"),
            (() => McpCallerGrantRules.Normalise(Projects("a:b", Sales), null), "*contains ':'*"),
            (() => McpCallerGrantRules.Normalise(Projects("a\tb", Sales), null), "*control character*"),
            (() => McpCallerGrantRules.Normalise(Projects(longKey, Sales), null), "*longer than*"),
            (() => McpCallerGrantRules.Normalise(Projects("Beacon.Sales"), null), "*names no project*"),
            (() => McpCallerGrantRules.Normalise(Projects("Beacon.Sales", 0), null), "*not a positive number*"),
            (() => McpCallerGrantRules.Normalise(Projects("Beacon.Sales", tooLong.ToArray()), null), "*too many projects*"),
            (() => McpCallerGrantRules.Normalise(tooMany, null), "*At most 200 entries*"),
            (() => McpCallerGrantRules.Normalise(null, tooManyMappings), "*At most 200 entries*"),
            (() => McpCallerGrantRules.Normalise(null, Mappings("Beacon.Sales", new(null, tooLongMapping))), "*too many projects*"),
            (() => McpCallerGrantRules.Normalise(null, Mappings("Beacon.Sales", new(null, new Dictionary<int, string>()))), "*grants nothing*"),
            (() => McpCallerGrantRules.Normalise(null, Mappings("Beacon.Sales", new(null, new Dictionary<int, string> { [Sales] = "ProjectAdmin" }))), "*project role other than Viewer or Editor*"),
            (() => McpCallerGrantRules.Normalise(null, Mappings("Beacon.Sales", new(null, new Dictionary<int, string> { [-1] = "Viewer" }))), "*not a positive number*"),
            (() => McpCallerGrantRules.Normalise(
                new Dictionary<string, IReadOnlyList<int>> { ["Beacon.Sales"] = [Sales], ["beacon.sales"] = [Finance] },
                null), "*more than once*")
        };

        foreach (var (act, reason) in refused)
        {
            act.Should().Throw<InvalidOperationException>().WithMessage(reason);
        }
    }

    [Test]
    public void AStoredRowThatCannotBeRead_GrantsNothing_AndIsCounted()
    {
        var (grants, unreadable) = McpCallerGrantRules.Read(
        [
            (McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), "[7]"),
            (McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Broken"), "not json"),
            (McpCallerGrantRules.AccessMappingSettingKey("Beacon.Admins"), """{"globalRole":"Admin","projects":{}}"""),
            (McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"), """{"globalRole":null,"projects":{"9":"Editor"}}"""),
            ("Mcp.Other", "ignored")
        ]);

        unreadable.Should().Be(2);
        grants.GroupProjects.Keys.Should().Equal("Beacon.Sales");
        grants.AccessMappings.Keys.Should().Equal("Beacon.Legal");
        grants.AccessMappings["Beacon.Legal"].Projects.Should().Equal(new Dictionary<int, string> { [Legal] = "Editor" });
    }

    [Test]
    public async Task TheProvider_ReadsTheStoreOnce_AndAgainAfterASave()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), "[8]");
        var provider = world.Provider(new McpUserCallerOptions { GroupProjects = { ["Beacon.Sales"] = [Sales] } });

        var first = await provider.GetEffectiveUsersAsync(CancellationToken.None);
        var again = await provider.GetEffectiveUsersAsync(CancellationToken.None);
        await provider.GetStoredAsync(CancellationToken.None);

        first.GroupProjects["Beacon.Sales"].Should().Equal(Sales, Finance);
        again.Should().BeSameAs(first);
        world.ContextsCreated.Should().Be(1);

        world.Store(McpCallerGrantRules.GroupProjectsSettingKey(GroupId), "[9]");
        provider.Invalidate();
        var after = await provider.GetEffectiveUsersAsync(CancellationToken.None);

        after.GroupProjects.Keys.Should().BeEquivalentTo(["Beacon.Sales", GroupId]);
        world.ContextsCreated.Should().Be(2);
    }

    [Test]
    public async Task AStoredGroupProjectsGrant_ReachesTheCaller_WithTheConfiguredProjects()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Mcp.Analyst"), "[8]");
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey(GroupId), "[9]");
        var options = new McpCallerOptions
        {
            AllowedTenants = [TenantId],
            Users = new McpUserCallerOptions
            {
                Enabled = true,
                AutoProvision = false,
                AllowAnyTenantUser = true,
                ProjectIds = [3],
                GroupProjects = { ["Mcp.Analyst"] = [Sales] }
            }
        };
        var token = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("tid", TenantId),
            new Claim("aud", Audience),
            new Claim("oid", "22222222-3333-4444-5555-666666666666"),
            new Claim("scp", "Mcp.Access"),
            new Claim("roles", "Mcp.Analyst"),
            new Claim("groups", GroupId)
        ], "Bearer"));

        var withStored = await Mapper(options, world.Provider(options.Users)).MapAsync(token, CancellationToken.None);
        var configuredOnly = await Mapper(options, null).MapAsync(token, CancellationToken.None);

        withStored!.AllowedProjectIds.Should().Equal(3, Sales, Finance, Legal);
        configuredOnly!.AllowedProjectIds.Should().Equal(3, Sales);
    }

    [Test]
    public async Task AStoredAccessMapping_IsReconciledLikeAConfiguredOne_AndNotAtAllWhileOff()
    {
        var additive = new World();
        additive.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"), """{"globalRole":null,"projects":{"9":"Editor"}}""");
        var off = new World();
        off.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"), """{"globalRole":null,"projects":{"9":"Editor"}}""");

        var reconciled = await additive.ReconcileAsync(McpMembershipManagement.Additive, "Beacon.Legal");
        var notApplicable = await off.ReconcileAsync(McpMembershipManagement.Off, "Beacon.Legal");

        reconciled.Should().Be(ExternalAccessResult.Reconciled);
        var member = additive.Saved.OfType<ProjectMember>().Should().ContainSingle().Which;
        member.ProjectId.Should().Be(Legal);
        member.Role.Should().Be(ProjectRole.Editor);
        member.Source.Should().Be(ProjectMemberSource.IdentityProvider);
        notApplicable.Should().Be(ExternalAccessResult.NotApplicable);
        off.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task AMemberRowAStoredMappingNames_IsNotRemovedByHand()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"), """{"globalRole":"Editor","projects":{"9":"Editor"}}""");
        var provider = world.Provider(new McpUserCallerOptions { ManageMembership = McpMembershipManagement.Managed });

        var users = await provider.UsersAsync(null, CancellationToken.None);

        var remove = () => ExternalAccessHandRules.EnsureMayRemoveMember(users, ProjectMemberSource.IdentityProvider, Legal);
        remove.Should().Throw<BeaconConflictException>();
        ExternalAccessHandRules.MayRemoveMember(users, ProjectMemberSource.IdentityProvider, Sales).Should().BeTrue();
        ExternalAccessHandRules.ProtectedGlobalRoles(users).Should().Equal(RoleService.RoleNames.Editor);
    }

    [Test]
    public async Task ASave_WritesOneRowPerEntry_ItsHistory_AndOneEventWithoutKeys()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Old"), "[7]");
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), "[7]");
        var command = new UpdateMcpCallerGrantsCommand(
            [new McpGroupProjectsConfiguration("Beacon.Sales", [Finance, Sales])],
            [new McpAccessMappingConfiguration(GroupId, "editor", [new McpAccessMappingProject("9", "viewer")])], 0);

        await world.Handler(isAdmin: true).HandleAsync(command, CancellationToken.None);

        world.Settings.Select(x => x.Key).Should().Equal(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"));
        world.Settings.Single().Value.Should().Be("[7,8]");
        var added = world.Saved.OfType<AppSetting>().Should().ContainSingle().Which;
        added.Key.Should().Be(McpCallerGrantRules.AccessMappingSettingKey(GroupId));
        added.Value.Should().Be("""{"globalRole":"Editor","projects":{"9":"Viewer"}}""");
        added.Category.Should().Be(McpCallerGrantRules.Category);
        added.IsSensitive.Should().BeFalse();
        var history = world.Saved.OfType<AppSettingHistory>().ToList();
        history.Should().HaveCount(3);
        history.Should().OnlyContain(x => x.ChangedByUserId == "9");
        history.Single(x => x.SettingKey.EndsWith("Beacon.Old", StringComparison.Ordinal)).NewValue.Should().BeNull();
        world.SaveCount.Should().Be(1);
        var saved = world.Audit.Events.Should().ContainSingle().Which;
        saved.Action.Should().Be(SecurityAuditActions.McpCallerGrantsChanged);
        saved.DetailsJson.Should().Contain("\"groupProjectsRemoved\":1")
            .And.Contain("\"groupProjectsChanged\":1")
            .And.Contain("\"accessMappingsAdded\":1")
            .And.Contain("\"projectIds\":[7,8,9]")
            .And.NotContain(GroupId)
            .And.NotContain("Beacon.");
    }

    [Test]
    public async Task ASaveThatChangesNothing_WritesNothing()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), "[7,8]");
        var command = new UpdateMcpCallerGrantsCommand([new McpGroupProjectsConfiguration("beacon.sales", [Finance, Sales, Sales])], [], 0);

        await world.Handler(isAdmin: true).HandleAsync(command, CancellationToken.None);

        world.SaveCount.Should().Be(0);
        world.Saved.Should().BeEmpty();
        world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task AStoredRowTheProviderCannotRead_GrantsNothing_IsCounted_AndLoggedWithoutItsKey()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Admins"), """{"globalRole":"Admin","projects":{}}""");
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), "[7]");
        var provider = world.Provider(new McpUserCallerOptions());

        var users = await provider.GetEffectiveUsersAsync(CancellationToken.None);
        var stored = await provider.GetStoredAsync(CancellationToken.None);

        users.AccessMappings.Should().BeEmpty();
        users.GroupProjects.Keys.Should().Equal("Beacon.Sales");
        stored.UnreadableEntries.Should().Be(1);
        var warning = world.Logs.Entries.Should().ContainSingle(x => x.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Which;
        warning.Message.Should().Contain("1 stored MCP caller grant").And.NotContain("Beacon.Admins");
    }

    [Test]
    public async Task ASave_IsServedAtOnce_ByTheProviderTheHandlerInvalidates()
    {
        var world = new World();
        var provider = world.Provider(new McpUserCallerOptions());
        (await provider.GetStoredAsync(CancellationToken.None)).IsEmpty.Should().BeTrue();

        await world.Handler(isAdmin: true, provider).HandleAsync(
            new UpdateMcpCallerGrantsCommand([new McpGroupProjectsConfiguration("Beacon.Sales", [Sales])], [], 0),
            CancellationToken.None);
        world.Commit();

        (await provider.GetEffectiveUsersAsync(CancellationToken.None)).GroupProjects["Beacon.Sales"].Should().Equal(Sales);
    }

    [Test]
    public async Task ASaveInAnotherProcess_IsServedOnceTheSettingsStampMoved()
    {
        var world = new World();
        var provider = world.Provider(new McpUserCallerOptions(), converging: true);
        (await provider.GetStoredAsync(CancellationToken.None)).IsEmpty.Should().BeTrue();

        // Another replica saves: the row and its history row appear, and nothing invalidates this process's copy.
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), "[7]");
        world.History.Add(new AppSettingHistory { Id = 41, SettingKey = McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), NewValue = "[7]" });

        (await provider.GetStoredAsync(CancellationToken.None)).IsEmpty.Should().BeTrue("the stamp is checked at most once a minute");
        world.Time.Advance(StoredSettingsConvergence.CheckInterval + TimeSpan.FromSeconds(1));

        (await provider.GetEffectiveUsersAsync(CancellationToken.None)).GroupProjects["Beacon.Sales"].Should().Equal(Sales);
    }

    [Test]
    public async Task AStoredGrant_NeverAdmitsACaller_TheDeploymentDoesNot()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.GroupProjectsSettingKey("Mcp.Other"), "[8]");
        var options = new McpCallerOptions
        {
            AllowedTenants = [TenantId],
            Users = new McpUserCallerOptions { Enabled = true, AutoProvision = false, RequiredRoles = ["Mcp.Analyst"] }
        };
        var token = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("tid", TenantId),
            new Claim("aud", Audience),
            new Claim("oid", "22222222-3333-4444-5555-666666666666"),
            new Claim("scp", "Mcp.Access"),
            new Claim("roles", "Mcp.Other")
        ], "Bearer"));

        var caller = await Mapper(options, world.Provider(options.Users)).MapAsync(token, CancellationToken.None);

        caller.Should().BeNull();
    }

    [Test]
    public async Task AStoredGlobalRole_IsGivenAsAnIdentityProviderRole()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Editors"), """{"globalRole":"Editor","projects":{}}""");

        var result = await world.ReconcileAsync(McpMembershipManagement.Managed, "Beacon.Editors");

        result.Should().Be(ExternalAccessResult.Reconciled);
        var role = world.Saved.OfType<BeaconUserRole>().Should().ContainSingle().Which;
        role.RoleId.Should().Be(EditorRole);
        role.Source.Should().Be(RoleGrantSource.IdentityProvider);
    }

    [Test]
    public async Task ASaveOverMappings_CountsThemApartFromProjectGrants_AndRemovesAnUnreadableRow()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"), """{"globalRole":null,"projects":{"9":"Viewer"}}""");
        world.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Gone"), """{"globalRole":"Viewer","projects":{"8":"Viewer"}}""");
        world.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Broken"), "not json");
        var command = new UpdateMcpCallerGrantsCommand(
            [],
            [new McpAccessMappingConfiguration("Beacon.Legal", null, [new McpAccessMappingProject("9", "Editor")])], 0);

        await world.Handler(isAdmin: true).HandleAsync(command, CancellationToken.None);

        world.Settings.Select(x => x.Key).Should().Equal(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"));
        world.Audit.Events.Should().ContainSingle().Which.DetailsJson.Should()
            .Contain("\"accessMappingsChanged\":1")
            .And.Contain("\"accessMappingsRemoved\":2")
            .And.Contain("\"groupProjectsRemoved\":0")
            .And.Contain("\"projectIds\":[8,9]")
            .And.Contain("\"historyIds\"");
    }

    [TestCase("x", "*not a positive number*")]
    [TestCase("7", "*more than once*")]
    public async Task ASaveWithAProjectIdThatIsNoNumberOrRepeats_IsRefused(string secondProjectId, string reason)
    {
        var world = new World();
        var command = new UpdateMcpCallerGrantsCommand(
            [],
            [new McpAccessMappingConfiguration("Beacon.Sales", null, [new McpAccessMappingProject("7", "Viewer"), new McpAccessMappingProject(secondProjectId, "Viewer")])], 0);

        var act = () => world.Handler(isAdmin: true).HandleAsync(command, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(reason);
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task TwoMappingKeysThatDifferOnlyInCase_AreRefusedOnSave()
    {
        var world = new World();
        var command = new UpdateMcpCallerGrantsCommand(
            [],
            [new McpAccessMappingConfiguration("Beacon.Sales", "Viewer", []), new McpAccessMappingConfiguration("beacon.sales", "Editor", [])], 0);

        var act = () => world.Handler(isAdmin: true).HandleAsync(command, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*more than once*");
        world.SaveCount.Should().Be(0);
    }

    [Test]
    public async Task ASaveMadeOnGrantsSavedOverSince_IsRefused_SoARemovedGrantDoesNotReturn()
    {
        var world = new World();
        world.History.Add(new AppSettingHistory { Id = 41, SettingKey = McpCallerGrantRules.GroupProjectsSettingKey("Beacon.Sales"), OldValue = "[7]" });
        var stale = new UpdateMcpCallerGrantsCommand([new McpGroupProjectsConfiguration("Beacon.Sales", [Sales])], [], 40);

        var act = () => world.Handler(isAdmin: true).HandleAsync(stale, CancellationToken.None);

        (await act.Should().ThrowAsync<BeaconConflictException>()).WithMessage(UpdateMcpCallerGrantsHandler.ChangedMessage);
        world.SaveCount.Should().Be(0);
        world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task WhileAStoredMappingCannotBeRead_ManagedTakesNothingAway()
    {
        var unreadable = new World();
        unreadable.MappedMember(Legal, ProjectRole.Editor);
        unreadable.Store(McpCallerGrantRules.AccessMappingSettingKey("Beacon.Legal"), "not json");
        var removed = new World();
        removed.MappedMember(Legal, ProjectRole.Editor);

        await unreadable.ReconcileAsync(McpMembershipManagement.Managed, "Beacon.Legal");
        await removed.ReconcileAsync(McpMembershipManagement.Managed, "Beacon.Legal");

        unreadable.Members.Should().ContainSingle("a mapping Beacon cannot read is not a removed one");
        removed.Members.Should().BeEmpty("with every mapping readable, Managed removes what no mapping gives");
    }

    [Test]
    public async Task WhenTheStoredGrantsCannotBeRead_TheCallerIsRefusedWithItsReason()
    {
        var provider = new Mock<IMcpCallerGrantsProvider>();
        provider
            .Setup(x => x.GetEffectiveUsersAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("store down"));
        var options = new McpCallerOptions
        {
            AllowedTenants = [TenantId],
            Users = new McpUserCallerOptions { Enabled = true, AutoProvision = false, AllowAnyTenantUser = true, ProjectIds = [3] }
        };
        var token = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("tid", TenantId),
            new Claim("aud", Audience),
            new Claim("oid", "22222222-3333-4444-5555-666666666666"),
            new Claim("scp", "Mcp.Access")
        ], "Bearer"));
        var logs = new LogRecorder();

        var caller = await Mapper(options, provider.Object, logs).MapAsync(token, CancellationToken.None);

        caller.Should().BeNull();
        logs.Contains(McpCallerRefusalCodes.GrantsUnavailable).Should().BeTrue();
        logs.Contains("store down").Should().BeFalse("a failure is logged by its type, never its message");
    }

    [Test]
    public async Task ASaveByAnyoneButAnAdmin_IsRefused_AndASecurityAdminIsNotAnAdmin()
    {
        var world = new World();
        var command = new UpdateMcpCallerGrantsCommand([new McpGroupProjectsConfiguration("Beacon.Sales", [Sales])], [], 0);

        var act = () => world.Handler(isAdmin: false).HandleAsync(command, CancellationToken.None);

        await act.Should().ThrowAsync<BeaconForbiddenException>();
        world.SaveCount.Should().Be(0);
        world.Saved.Should().BeEmpty();
    }

    [TestCase(404, "viewer", "*No project has the id 404*")]
    [TestCase(7, "Admin", "*other than Viewer or Editor*")]
    public async Task ASaveNamingAnUnknownProjectOrAHigherRole_IsRefused_AndNothingIsStored(int projectId, string role, string reason)
    {
        var world = new World();
        var command = new UpdateMcpCallerGrantsCommand(
            [],
            [new McpAccessMappingConfiguration("Beacon.Sales", null, [new McpAccessMappingProject(projectId.ToString(), role)])], 0);

        var act = () => world.Handler(isAdmin: true).HandleAsync(command, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(reason);
        world.SaveCount.Should().Be(0);
        world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task TheView_ShowsConfiguredAndStoredGrantsApart_AndWhoMayEdit()
    {
        var world = new World();
        world.Store(McpCallerGrantRules.AccessMappingSettingKey(GroupId), """{"globalRole":"Viewer","projects":{"9":"Editor"}}""");
        var users = new McpUserCallerOptions
        {
            ManageMembership = McpMembershipManagement.Additive,
            GroupProjects = { ["Beacon.Sales"] = [Finance, Sales] }
        };
        world.History.Add(new AppSettingHistory { Id = 41, SettingKey = McpCallerGrantRules.AccessMappingSettingKey(GroupId) });
        world.History.Add(new AppSettingHistory { Id = 57, SettingKey = "Mcp.EnforceReadOnly" });
        var handler = world.View(users, TestPermissions.Holding(BeaconPermissions.SecurityAdmin));

        var result = await handler.HandleAsync(new GetMcpCallerGrantsQuery(), CancellationToken.None);

        var forAdmin = await world.View(users, TestPermissions.Admin).HandleAsync(new GetMcpCallerGrantsQuery(), CancellationToken.None);

        forAdmin.CanEdit.Should().BeTrue();
        result.CanEdit.Should().BeFalse();
        result.UnreadableEntries.Should().Be(0);
        result.Version.Should().Be(41, "the highest history id of a grant entry, not of another setting");
        result.ManageMembership.Should().Be("Additive");
        result.Configured.GroupProjects.Should().ContainSingle().Which.Should().BeEquivalentTo(new McpGroupProjectsConfiguration("Beacon.Sales", [Sales, Finance]));
        result.Configured.AccessMappings.Should().BeEmpty();
        result.Stored.GroupProjects.Should().BeEmpty();
        var mapping = result.Stored.AccessMappings.Should().ContainSingle().Which;
        mapping.Key.Should().Be(GroupId);
        mapping.GlobalRole.Should().Be("Viewer");
        mapping.Projects.Should().Equal(new McpAccessMappingProject("9", "Editor"));
    }

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, IReadOnlyList<int>> Projects(string key, params int[] projectIds)
    {
        return new Dictionary<string, IReadOnlyList<int>> { [key] = projectIds };
    }

    private static Dictionary<string, McpCallerAccessGrant> Mappings(string key, McpCallerAccessGrant mapping)
    {
        return new Dictionary<string, McpCallerAccessGrant> { [key] = mapping };
    }

    private static McpCallerGrants StoredProjects(string key, params int[] projectIds)
    {
        return McpCallerGrantRules.Normalise(Projects(key, projectIds), null);
    }

    private static McpCallerGrants StoredMapping(string key, string? globalRole, params (int ProjectId, string Role)[] projects)
    {
        return McpCallerGrantRules.Normalise(
            null,
            Mappings(key, new(globalRole, projects.ToDictionary(x => x.ProjectId, x => x.Role))));
    }

    private static ConfiguredMcpCallerMapper Mapper(McpCallerOptions options, IMcpCallerGrantsProvider? provider, LogRecorder? logs = null)
    {
        return new ConfiguredMcpCallerMapper(
            Options.Create(options),
            new MemoryCache(new MemoryCacheOptions()),
            SecurityAuditTestKit.CallerHasher,
            logs?.For<ConfiguredMcpCallerMapper>() ?? NullLogger<ConfiguredMcpCallerMapper>.Instance,
            jwtOptions: new JwtAuthenticationOptions
            {
                EnableBearerAuthentication = true,
                Validation = new JwtValidationOptions
                {
                    JwksEndpoint = "https://login.microsoftonline.com/common/discovery/v2.0/keys",
                    ValidIssuer = "https://login.microsoftonline.com/" + TenantId + "/v2.0",
                    ValidAudience = Audience,
                    ValidateIssuer = true,
                    ValidateAudience = true
                }
            },
            grantsProvider: provider);
    }

    private sealed class World
    {
        private readonly SqlCapture _offline = new();
        private readonly List<BeaconUser> _users = [];
        private readonly List<BeaconRole> _roles = [];
        private readonly List<BeaconUserRole> _userRoles = [];
        private readonly List<ProjectMember> _members = [];
        private readonly List<Project> _projects = [];

        public World()
        {
            _roles.Add(new BeaconRole { Id = ViewerRole, Name = RoleService.RoleNames.Viewer, Level = RoleService.RoleLevels.Viewer });
            _roles.Add(new BeaconRole { Id = EditorRole, Name = RoleService.RoleNames.Editor, Level = RoleService.RoleLevels.Editor });
            foreach (var (id, name) in new[] { (Sales, "sales"), (Finance, "finance"), (Legal, "legal") })
            {
                _projects.Add(new Project { Id = id, Name = name });
            }

            var ada = new BeaconUser { Id = Ada, ExternalId = "ada", UserName = "ada", IsEnabled = true, SecurityStamp = "before" };
            var holds = new BeaconUserRole { UserId = Ada, User = ada, RoleId = ViewerRole, Role = _roles[0], Source = RoleGrantSource.Manual };
            ada.UserRoles.Add(holds);
            _users.Add(ada);
            _userRoles.Add(holds);
        }

        public List<AppSetting> Settings { get; } = [];

        public List<object> Saved { get; } = [];

        public RecordingSecurityAudit Audit { get; } = new();

        public int SaveCount { get; private set; }

        public int ContextsCreated { get; private set; }

        public void Store(string key, string value)
        {
            Settings.Add(new AppSetting { Key = key, Value = value, Category = McpCallerGrantRules.Category });
        }

        public List<AppSettingHistory> History { get; } = [];

        public FakeTimeProvider Time { get; } = new(Now);

        public LogRecorder Logs { get; } = new();

        public IMcpCallerGrantsProvider Provider(McpUserCallerOptions users, bool converging = false)
        {
            var convergence = converging
                ? new StoredSettingsConvergence(Factory(), Mock.Of<IServiceScopeFactory>(), Time, NullLogger<StoredSettingsConvergence>.Instance)
                : null;

            return new McpCallerGrantsProvider(
                Factory(),
                Options.Create(new McpCallerOptions { Users = users }),
                Logs.For<McpCallerGrantsProvider>(),
                convergence);
        }

        /// <summary>Moves what a save added into the stored rows, as a commit makes it visible to the next read.</summary>
        public void Commit()
        {
            Settings.AddRange(Saved.OfType<AppSetting>().Where(x => !Settings.Contains(x)));
        }

        public GetMcpCallerGrantsHandler View(McpUserCallerOptions users, IBeaconPermissionAccessor permissions)
        {
            return new GetMcpCallerGrantsHandler(Options.Create(new McpCallerOptions { Users = users }), Factory(), permissions);
        }

        /// <summary>A member row the identity provider mappings gave earlier.</summary>
        public void MappedMember(int projectId, ProjectRole role)
        {
            _members.Add(new ProjectMember { UserId = Ada, User = _users[0], ProjectId = projectId, Role = role, Source = ProjectMemberSource.IdentityProvider });
        }

        public IReadOnlyList<ProjectMember> Members => _members;

        public UpdateMcpCallerGrantsHandler Handler(bool isAdmin, IMcpCallerGrantsProvider? provider = null)
        {
            return new UpdateMcpCallerGrantsHandler(
                Factory(),
                provider ?? Provider(new McpUserCallerOptions()),
                isAdmin ? TestPermissions.Admin : TestPermissions.Holding(BeaconPermissions.SecurityAdmin),
                TestChangeApprovals.Caller("ada", isAdmin: isAdmin),
                Audit,
                new FakeTimeProvider(Now),
                NullLogger<UpdateMcpCallerGrantsHandler>.Instance);
        }

        public Task<ExternalAccessResult> ReconcileAsync(McpMembershipManagement mode, params string[] roles)
        {
            var users = new McpUserCallerOptions { Enabled = true, ManageMembership = mode };
            var configuration = new BeaconConfiguration();
            configuration.UserManagement.Enabled = true;
            var reconciler = new ExternalAccessReconciler(
                Factory(),
                Options.Create(new McpCallerOptions { Users = users }),
                new DatabaseProjectMembershipSource(configuration, Factory()),
                Audit,
                new FakeTimeProvider(Now),
                NullLogger<ExternalAccessReconciler>.Instance,
                Provider(users));

            return reconciler.ReconcileAsync(Ada, roles.ToHashSet(), new HashSet<string>(), true, Now, CancellationToken.None);
        }

        private IDbContextFactory<BeaconContext> Factory()
        {
            var sets = new Dictionary<Type, object>
            {
                [typeof(AppSetting)] = RecordingBeaconContext.MemorySet(Settings, Saved),
                [typeof(AppSettingHistory)] = RecordingBeaconContext.MemorySet(History, Saved),
                [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(_users, Saved),
                [typeof(BeaconRole)] = RecordingBeaconContext.MemorySet(_roles, Saved),
                [typeof(BeaconUserRole)] = RecordingBeaconContext.MemorySet(_userRoles, Saved),
                [typeof(ProjectMember)] = RecordingBeaconContext.MemorySet(_members, Saved),
                [typeof(Project)] = RecordingBeaconContext.MemorySet(_projects, Saved)
            };

            var factory = new Mock<IDbContextFactory<BeaconContext>>();
            factory
                .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    ContextsCreated++;

                    return new RecordingBeaconContext(sets, Saved, _offline, () => SaveCount++);
                });

            return factory.Object;
        }
    }
}
