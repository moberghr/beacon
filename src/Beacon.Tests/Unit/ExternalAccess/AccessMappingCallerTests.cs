using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;
using Beacon.Core.Worker;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.ExternalAccess;

/// <summary>
/// The MCP caller mapper and the access mappings: when it reconciles, what it does with the result, what the caller's
/// project list gets, and what the options validator refuses.
/// </summary>
[TestFixture]
public class AccessMappingCallerTests
{
    private const string TenantId = "11111111-1111-1111-1111-111111111111";
    private const string Audience = "api://beacon";
    private const string UserOid = "22222222-2222-2222-2222-222222222222";
    private const string SalesGroup = "33333333-3333-3333-3333-333333333333";
    private const int UserId = 17;
    private const long IssuedAt = 1_800_000_000;

    private static readonly McpCallerSubjectHasher Hasher = new(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    [Test]
    public async Task Off_NeverReconciles_AndAddsNoMappedProject()
    {
        var reconciler = Reconciler();
        var mapper = Mapper(McpMembershipManagement.Off, reconciler);

        var caller = await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);

        caller!.AllowedProjectIds.Should().Equal([5], "only the configured project: a mapping opens nothing while the mode is off");
        reconciler.VerifyNoOtherCalls();
    }

    [Test]
    public async Task On_ReconcilesBeforeTheCallerIsReturned_WithTheTokensRolesGroupsAndIssueTime()
    {
        var reconciler = Reconciler();
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);

        var caller = await mapper.MapAsync(Token(roles: ["Beacon.Editors"], groups: [SalesGroup]), CancellationToken.None);

        caller!.BeaconUserId.Should().Be(UserId);
        reconciler.Verify(
            x => x.ReconcileAsync(
                UserId,
                It.Is<IReadOnlySet<string>>(y => y.SetEquals(new[] { "Beacon.Editors" })),
                It.Is<IReadOnlySet<string>>(y => y.SetEquals(new[] { SalesGroup })),
                true,
                DateTimeOffset.FromUnixTimeSeconds(IssuedAt),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task TheMappedProjects_JoinTheCallersProjectList_OnlyWhereBeaconManagesMembership()
    {
        var managed = Mapper(McpMembershipManagement.Additive, Reconciler(managesMembership: true));
        var hostManaged = Mapper(McpMembershipManagement.Additive, Reconciler(managesMembership: false));
        var token = Token(roles: ["Beacon.Editors"], groups: [SalesGroup]);

        var caller = await managed.MapAsync(token, CancellationToken.None);
        var hostCaller = await hostManaged.MapAsync(token, CancellationToken.None);

        caller!.AllowedProjectIds.Should().Equal([5, 7, 8], "the configured project, the app role's and the group's");
        hostCaller!.AllowedProjectIds.Should().Equal([5], "no membership row is written there, so a mapping opens nothing");
    }

    [Test]
    public async Task AnUnchangedCaller_IsReconciledOnce_AndAChangedOneAgain()
    {
        var reconciler = Reconciler();
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);

        await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        await mapper.MapAsync(Token(roles: ["Beacon.Editors"], issuedAt: IssuedAt + 60), CancellationToken.None);
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(1);

        await mapper.MapAsync(Token(roles: [], issuedAt: IssuedAt + 120), CancellationToken.None);

        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(2, "the role was removed: the removal holds on this call");
    }

    [Test]
    public async Task AnOlderToken_ThanTheNewestSeen_IsServedButNeverReconciled()
    {
        var reconciler = Reconciler();
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);
        await mapper.MapAsync(Token(roles: [], issuedAt: IssuedAt + 600), CancellationToken.None);

        var caller = await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);

        caller.Should().NotBeNull();
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(1, "an older token cannot grant back what a newer one removed");
    }

    [Test]
    public async Task AFailedReconciliation_RefusesTheCall_AndIsTriedAgainOnTheNext()
    {
        var reconciler = Reconciler();
        reconciler
            .SetupSequence(x => x.ReconcileAsync(It.IsAny<int>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<bool>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database down"))
            .ReturnsAsync(ExternalAccessResult.Reconciled);
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);

        var refused = await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        var served = await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);

        refused.Should().BeNull("access that could not be brought up to date is never served");
        served.Should().NotBeNull();
    }

    [Test]
    public async Task ATokenWithoutItsGroups_IsReconciledAsNotKnowingThem()
    {
        var reconciler = Reconciler();
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);

        await mapper.MapAsync(Token(roles: ["Beacon.Editors"], extra: [new Claim("hasgroups", "true")]), CancellationToken.None);

        reconciler.Verify(
            x => x.ReconcileAsync(UserId, It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), false, It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task ATokenWithAnOverageMarker_IsReconciledAsNotKnowingItsGroups()
    {
        var reconciler = Reconciler();
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);

        await mapper.MapAsync(Token(roles: ["Beacon.Editors"], extra: [new Claim("_claim_names", "{\"groups\":\"src1\"}")]), CancellationToken.None);

        reconciler.Verify(
            x => x.ReconcileAsync(UserId, It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), false, It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task WithTheModeOn_AndNoReconciler_TheCallIsRefused()
    {
        var refused = await Mapper(McpMembershipManagement.Managed, null).MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        var served = await Mapper(McpMembershipManagement.Off, null).MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);

        refused.Should().BeNull("nothing could remove what the token no longer carries");
        served.Should().NotBeNull();
    }

    [Test]
    public async Task ANewerTokenThatFailed_DoesNotKeepAnOlderOneFromBeingReconciled()
    {
        var reconciler = Reconciler();
        reconciler
            .SetupSequence(x => x.ReconcileAsync(It.IsAny<int>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<bool>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ExternalAccessResult.Reconciled)
            .ThrowsAsync(new InvalidOperationException("database down"))
            .ReturnsAsync(ExternalAccessResult.Reconciled);
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);
        await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        var failed = await mapper.MapAsync(Token(roles: [], issuedAt: IssuedAt + 600), CancellationToken.None);

        var older = await mapper.MapAsync(Token(roles: ["Beacon.Editors"], groups: [SalesGroup], issuedAt: IssuedAt + 60), CancellationToken.None);

        failed.Should().BeNull();
        older.Should().NotBeNull();
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(3, "the failed token was never applied, so it is not the newest one applied");
    }

    [Test]
    public async Task ACancelledReconciliation_IsNotARefusal()
    {
        var reconciler = Reconciler();
        reconciler
            .Setup(x => x.ReconcileAsync(It.IsAny<int>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<bool>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var act = () => Mapper(McpMembershipManagement.Managed, reconciler).MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task ParallelCallsOfOneUser_EachOnItsOwnMapper_ReconcileOnce_AndAreAllServed()
    {
        var calls = 0;
        var reconciler = Reconciler();
        reconciler
            .Setup(x => x.ReconcileAsync(It.IsAny<int>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<bool>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                Interlocked.Increment(ref calls);
                await Task.Delay(TimeSpan.FromMilliseconds(200));

                return ExternalAccessResult.Reconciled;
            });
        var cache = new MemoryCache(new MemoryCacheOptions());
        var gate = new McpAccessReconcileGate();

        // The mapper is scoped: each request has its own, sharing only the singleton gate and the cache.
        var callers = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => Mapper(McpMembershipManagement.Managed, reconciler, cache, gate)
                .MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None))));

        callers.Should().OnlyContain(x => x != null, "the calls that waited reuse the first call's reconciliation instead of conflicting with it");
        calls.Should().Be(1);
        gate.Count.Should().Be(0, "no entry is left once nobody holds or waits for the user's lock");
    }

    [Test]
    public async Task ACallCancelledWhileWaiting_LeavesNoEntry_AndDoesNotBlockTheNextCall()
    {
        var reconciler = Reconciler();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var gate = new McpAccessReconcileGate();
        var held = await gate.WaitAsync(UserId, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var waiting = Mapper(McpMembershipManagement.Managed, reconciler, cache, gate)
            .MapAsync(Token(roles: ["Beacon.Editors"]), cancellation.Token);

        await cancellation.CancelAsync();
        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>("a cancelled call is not a refusal");
        held.Dispose();
        gate.Count.Should().Be(0, "neither the cancelled waiter nor the released holder keeps the user's entry");

        var next = await Mapper(McpMembershipManagement.Managed, reconciler, cache, gate)
            .MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        next.Should().NotBeNull();
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(1, "only the call that got its turn reconciled");
        gate.Count.Should().Be(0);
    }

    [Test]
    public async Task CoresRegistration_GivesTheMapperOfEveryScope_TheOneGate()
    {
        var reconciler = Reconciler();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Beacon:EncryptionKey"] = TestEncryptionKey.Value })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>());
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(Options(McpMembershipManagement.Managed)));
        services.AddSingleton(UserService().Object);
        services.AddSingleton(reconciler.Object);
        services.AddSingleton(JwtOptions());
        services.AddSingleton(new Mock<Beacon.Core.SecurityAudit.ISecurityAuditRecorder>().Object);
        var grants = new Mock<IMcpCallerGrantsProvider>();
        grants
            .Setup(x => x.GetEffectiveUsersAsync(It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<McpUserCallerOptions>(Options(McpMembershipManagement.Managed).Users));
        services.AddSingleton(grants.Object);
        await using var provider = services.BuildServiceProvider();
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var gate = first.ServiceProvider.GetRequiredService<McpAccessReconcileGate>();

        // The user's turn held on the first scope's gate holds the second scope's mapper: it waits on that same gate.
        var held = await gate.WaitAsync(UserId, CancellationToken.None);
        var waiting = second.ServiceProvider.GetRequiredService<IMcpCallerMapper>()
            .MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        var completedWhileHeld = waiting.IsCompleted;
        held.Dispose();
        var caller = await waiting.WaitAsync(TimeSpan.FromSeconds(10));

        second.ServiceProvider.GetRequiredService<McpAccessReconcileGate>().Should().BeSameAs(gate, "one gate for the process, not one per scope");
        second.ServiceProvider.GetRequiredService<IMcpCallerMapper>().Should().BeOfType<ConfiguredMcpCallerMapper>();
        completedWhileHeld.Should().BeFalse("the scope's mapper took the container's gate and waited for the user's turn");
        caller.Should().NotBeNull();
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(1);
    }

    [Test]
    public async Task ATokenTheReconcilerFoundOlder_IsNotReconciledAgain_ButANewerOneIs()
    {
        var reconciler = Reconciler();
        reconciler
            .SetupSequence(x => x.ReconcileAsync(It.IsAny<int>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<bool>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ExternalAccessResult.OlderToken)
            .ReturnsAsync(ExternalAccessResult.Reconciled);
        var mapper = Mapper(McpMembershipManagement.Managed, reconciler);

        var older = await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        var sameToken = await mapper.MapAsync(Token(roles: ["Beacon.Editors"]), CancellationToken.None);
        var evenOlder = await mapper.MapAsync(Token(roles: [], issuedAt: IssuedAt - 60), CancellationToken.None);
        var afterOlderTokens = reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync));
        var newer = await mapper.MapAsync(Token(roles: ["Beacon.Editors"], issuedAt: IssuedAt + 60), CancellationToken.None);

        new[] { older, sameToken, evenOlder, newer }.Should().OnlyContain(x => x != null, "an older token is served, as before");
        afterOlderTokens.Should().Be(1, "a token no newer than one found older changes nothing either, so it costs no transaction");
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(2, "a newer token may be the newest one: it is reconciled");
    }

    [Test]
    public async Task ATokenWithoutAnIssueTime_IsRefusedWhileTheModeIsOn()
    {
        var reconciler = Reconciler();
        var log = new LogRecorder();

        var refused = await Mapper(McpMembershipManagement.Managed, reconciler, logger: log.For<ConfiguredMcpCallerMapper>())
            .MapAsync(Token(roles: ["Beacon.Editors"], issuedAt: null), CancellationToken.None);
        var served = await Mapper(McpMembershipManagement.Off, reconciler)
            .MapAsync(Token(roles: ["Beacon.Editors"], issuedAt: null), CancellationToken.None);

        refused.Should().BeNull("a token without iat cannot be ordered, so its roles and memberships are never brought up to date");
        served.Should().NotBeNull("with the mode off nothing is reconciled");
        reconciler.Invocations.Count(x => x.Method.Name == nameof(IExternalAccessReconciler.ReconcileAsync)).Should().Be(0);
        log.Entries.Where(x => x.EventId != ConfiguredMcpCallerMapper.RefusedEvent.Id).Should().ContainSingle()
            .Which.Should().Match<RecordedLog>(x => x.Level == LogLevel.Information && x.Message.Contains(Hasher.Hash(TenantId, UserOid)));
    }

    [Test]
    public void TheMode_NeedsAutoProvision()
    {
        var options = Options(McpMembershipManagement.Additive);
        options.Users.AutoProvision = false;

        var result = new McpCallerOptionsValidator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("ManageMembership needs AutoProvision");
    }

    [TestCase("Admin", "7", "Viewer", "GlobalRole must be Viewer or Editor")]
    [TestCase("Approver", "7", "Viewer", "GlobalRole must be Viewer or Editor")]
    [TestCase("Viewer", "7", "ProjectAdmin", "Projects roles must be Viewer or Editor")]
    [TestCase("Viewer", "0", "Viewer", "not a positive project id")]
    [TestCase("Viewer", "sales", "Viewer", "not a positive project id")]
    public void AMappingThatGrantsMoreThanViewerOrEditor_OrNamesNoProject_FailsValidation(string globalRole, string projectKey, string projectRole, string expected)
    {
        var options = Options(McpMembershipManagement.Off);
        options.Users.AccessMappings = new Dictionary<string, McpAccessMappingOptions>
        {
            ["secret-group"] = new() { GlobalRole = globalRole, Projects = new Dictionary<string, string> { [projectKey] = projectRole } }
        };

        var result = new McpCallerOptionsValidator().Validate(null, options);

        result.Failed.Should().BeTrue("mappings are checked whatever the mode, so turning it on cannot surprise");
        result.FailureMessage.Should().Contain(expected);
    }

    [Test]
    public void AMappingThatGrantsNothing_OrRepeatsAKeyInAnotherCase_FailsValidation()
    {
        var options = Options(McpMembershipManagement.Additive);
        options.Users.AccessMappings = new Dictionary<string, McpAccessMappingOptions>
        {
            ["empty"] = new(),
            ["Readers"] = new() { GlobalRole = "Viewer" },
            ["readers"] = new() { GlobalRole = "Viewer" }
        };

        var result = new McpCallerOptionsValidator().Validate(null, options);

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("grants nothing").And.Contain("differ only in case");
    }

    [Test]
    public void ValidMappings_RaiseNoMappingFailure()
    {
        var result = new McpCallerOptionsValidator().Validate(null, Options(McpMembershipManagement.Managed));

        (result.FailureMessage ?? string.Empty).Should().NotContain("AccessMappings").And.NotContain("ManageMembership");
    }

    private static Mock<IExternalAccessReconciler> Reconciler(bool managesMembership = true)
    {
        var reconciler = new Mock<IExternalAccessReconciler>();
        reconciler.SetupGet(x => x.ManagesMembership).Returns(managesMembership);
        reconciler
            .Setup(x => x.ReconcileAsync(It.IsAny<int>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<bool>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ExternalAccessResult.Reconciled);

        return reconciler;
    }

    internal static McpCallerOptions Options(McpMembershipManagement mode)
    {
        return new McpCallerOptions
        {
            AllowedTenants = { TenantId },
            Users = new McpUserCallerOptions
            {
                Enabled = true,
                AutoProvision = true,
                AllowAnyTenantUser = true,
                ProjectIds = { 5 },
                ManageMembership = mode,
                AccessMappings = new Dictionary<string, McpAccessMappingOptions>
                {
                    ["Beacon.Editors"] = new() { GlobalRole = "Editor", Projects = new Dictionary<string, string> { ["7"] = "Editor" } },
                    [SalesGroup] = new() { Projects = new Dictionary<string, string> { ["8"] = "Viewer" } }
                }
            }
        };
    }

    internal static ConfiguredMcpCallerMapper Mapper(
        McpMembershipManagement mode,
        Mock<IExternalAccessReconciler>? reconciler,
        IMemoryCache? cache = null,
        McpAccessReconcileGate? gate = null,
        ILogger<ConfiguredMcpCallerMapper>? logger = null)
    {
        return new ConfiguredMcpCallerMapper(
            Microsoft.Extensions.Options.Options.Create(Options(mode)),
            cache ?? new MemoryCache(new MemoryCacheOptions()),
            Hasher,
            logger ?? NullLogger<ConfiguredMcpCallerMapper>.Instance,
            UserService().Object,
            JwtOptions(),
            reconciler?.Object,
            accessGate: gate);
    }

    private static Mock<IUserManagementService> UserService()
    {
        var userService = new Mock<IUserManagementService>();
        userService
            .Setup(x => x.GetOrCreateExternalUserAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BeaconUserData { Id = UserId, ExternalId = UserOid, UserName = "ana" });

        return userService;
    }

    private static JwtAuthenticationOptions JwtOptions()
    {
        return new JwtAuthenticationOptions
        {
            EnableBearerAuthentication = true,
            Validation = new JwtValidationOptions
            {
                JwksEndpoint = "https://login.microsoftonline.com/common/discovery/v2.0/keys",
                ValidIssuer = $"https://login.microsoftonline.com/{TenantId}/v2.0",
                ValidAudience = Audience
            }
        };
    }

    private static ClaimsPrincipal Token(string[] roles, string[]? groups = null, long? issuedAt = IssuedAt, Claim[]? extra = null)
    {
        var claims = new List<Claim>
        {
            new("tid", TenantId),
            new("aud", Audience),
            new("oid", UserOid),
            new("sub", "pairwise-subject"),
            new("azp", "44444444-4444-4444-4444-444444444444"),
            new("scp", "Mcp.Access"),
            new("preferred_username", "ana@contoso.example"),
            new("name", "Ana Analyst")
        };
        if (issuedAt != null)
        {
            claims.Add(new Claim("iat", issuedAt.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        claims.AddRange(roles.Select(x => new Claim("roles", x)));
        claims.AddRange((groups ?? []).Select(x => new Claim("groups", x)));
        claims.AddRange(extra ?? []);

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}
