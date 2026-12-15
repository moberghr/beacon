using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.Services;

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

    internal static ConfiguredMcpCallerMapper Mapper(McpMembershipManagement mode, Mock<IExternalAccessReconciler>? reconciler)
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
        var jwtOptions = new JwtAuthenticationOptions
        {
            EnableBearerAuthentication = true,
            Validation = new JwtValidationOptions
            {
                JwksEndpoint = "https://login.microsoftonline.com/common/discovery/v2.0/keys",
                ValidIssuer = $"https://login.microsoftonline.com/{TenantId}/v2.0",
                ValidAudience = Audience
            }
        };

        return new ConfiguredMcpCallerMapper(
            Microsoft.Extensions.Options.Options.Create(Options(mode)),
            new MemoryCache(new MemoryCacheOptions()),
            Hasher,
            NullLogger<ConfiguredMcpCallerMapper>.Instance,
            userService.Object,
            jwtOptions,
            reconciler?.Object);
    }

    private static ClaimsPrincipal Token(string[] roles, string[]? groups = null, long issuedAt = IssuedAt, Claim[]? extra = null)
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
            new("name", "Ana Analyst"),
            new("iat", issuedAt.ToString(System.Globalization.CultureInfo.InvariantCulture))
        };
        claims.AddRange(roles.Select(x => new Claim("roles", x)));
        claims.AddRange((groups ?? []).Select(x => new Claim("groups", x)));
        claims.AddRange(extra ?? []);

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }
}
