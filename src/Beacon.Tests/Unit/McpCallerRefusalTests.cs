using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Beacon.Core.Authentication;
using Beacon.Core.Configuration;
using Beacon.Core.Handlers.McpSettings;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// A validated token that is mapped to no caller says why: a reason code in the log (event 9129) and in the
/// <c>auth.mcp_caller_refused</c> security event, the caller only as its keyed hash. And the read-only view of the
/// deployment's caller configuration shows what decides it, without a host claim's value.
/// </summary>
[TestFixture]
public class McpCallerRefusalTests
{
    private const string TenantId = "11111111-1111-1111-1111-111111111111";
    private const string OtherTenantId = "99999999-9999-9999-9999-999999999999";
    private const string UserOid = "22222222-2222-2222-2222-222222222222";
    private const string ClientId = "44444444-4444-4444-4444-444444444444";
    private const string Audience = "api://beacon";

    [Test]
    public async Task ATokenOfATenantThatIsNotListed_IsRefusedAsTenantNotAllowed_InTheLogAndTheAuditTrail()
    {
        var host = new Host(UsersOn());

        var caller = await host.Mapper.MapAsync(UserToken(tenantId: OtherTenantId), CancellationToken.None);

        caller.Should().BeNull();
        var log = host.Logs.Entries.Should().ContainSingle(x => x.EventId == ConfiguredMcpCallerMapper.RefusedEvent).Which;
        log.Level.Should().Be(LogLevel.Warning);
        log.Message.Should().Contain(McpCallerRefusalCodes.TenantNotAllowed).And.Contain(OtherTenantId);
        var auditEvent = host.Audit.Of(SecurityAuditActions.McpCallerRefused).Should().ContainSingle().Which;
        auditEvent.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
        auditEvent.DetailsJson.Should().Be("{\"reason\":\"tenant_not_allowed\"}");
        auditEvent.ActorKind.Should().Be(SecurityAuditActorKinds.Anonymous);
        auditEvent.CallerHash.Should().BeNull("the refusal comes before the caller is named");
    }

    [Test]
    public async Task ATenantClaimThatIsNotAGuid_IsNeverWrittenToTheLog()
    {
        var host = new Host(UsersOn());

        await host.Mapper.MapAsync(UserToken(tenantId: "ana@contoso.example"), CancellationToken.None);

        host.Logs.Contains("ana@contoso.example").Should().BeFalse();
        host.Logs.Entries.Should().ContainSingle(x => x.EventId == ConfiguredMcpCallerMapper.RefusedEvent)
            .Which.Message.Should().Contain("tenant -");
    }

    [TestCase("audience", McpCallerRefusalCodes.AudienceNotAllowed)]
    [TestCase("id_token", McpCallerRefusalCodes.NotAccessToken)]
    [TestCase("unknown_app", McpCallerRefusalCodes.SystemNotConfigured)]
    [TestCase("users_off", McpCallerRefusalCodes.UserCallersOff)]
    [TestCase("no_role", McpCallerRefusalCodes.RoleOrGroupMissing)]
    public async Task EachRefusal_CarriesItsOwnCode(string scenario, string expectedCode)
    {
        var options = scenario switch
        {
            "users_off" => new McpCallerOptions(),
            "no_role" => UsersOn(x => x.RequiredRoles.Add("Mcp.Analyst")),
            _ => UsersOn()
        };
        var token = scenario switch
        {
            "audience" => UserToken(audience: "api://another"),
            "id_token" => Token(("tid", TenantId), ("aud", Audience), ("oid", UserOid), ("sub", "pairwise"), ("azp", ClientId)),
            "unknown_app" => Token(("tid", TenantId), ("aud", Audience), ("oid", ClientId), ("sub", ClientId), ("azp", ClientId), ("idtyp", "app"), ("roles", "Mcp.System")),
            _ => UserToken()
        };
        var host = new Host(options);

        var caller = await host.Mapper.MapAsync(token, CancellationToken.None);

        caller.Should().BeNull();
        host.Audit.Of(SecurityAuditActions.McpCallerRefused).Should().ContainSingle()
            .Which.DetailsJson.Should().Be($"{{\"reason\":\"{expectedCode}\"}}");
        host.Logs.Entries.Should().ContainSingle(x => x.EventId == ConfiguredMcpCallerMapper.RefusedEvent)
            .Which.Message.Should().Contain(expectedCode);
    }

    [Test]
    public async Task ARefusedCallerThatIsKnown_IsNamedByItsKeyedHashOnly()
    {
        var host = new Host(UsersOn(x => x.RequiredRoles.Add("Mcp.Analyst")));

        await host.Mapper.MapAsync(UserToken(), CancellationToken.None);

        var expectedHash = SecurityAuditTestKit.CallerHasher.Hash(TenantId, UserOid);
        var auditEvent = host.Audit.Of(SecurityAuditActions.McpCallerRefused).Should().ContainSingle().Which;
        auditEvent.CallerHash.Should().Be(expectedHash);
        SecurityAuditTestKit.AssertNoPii(auditEvent, UserOid, "ana@contoso.example", "Ana Analyst", TenantId);
        host.Logs.Contains(UserOid).Should().BeFalse();
        host.Logs.Contains("ana@contoso.example").Should().BeFalse();
    }

    [Test]
    public async Task RepeatedRefusalsForOneReason_WarnOnce_AndTheAuditTrailTakesAtMostItsCapAMinute()
    {
        var host = new Host(UsersOn());
        var attempts = ConfiguredMcpCallerMapper.MaxRefusalEventsPerMinute + 5;

        for (var i = 0; i < attempts; i++)
        {
            await host.Mapper.MapAsync(UserToken(tenantId: OtherTenantId), CancellationToken.None);
        }

        var logs = host.Logs.Entries.Where(x => x.EventId == ConfiguredMcpCallerMapper.RefusedEvent).ToList();
        logs.Should().HaveCount(attempts, "every refusal is logged");
        logs.Count(x => x.Level == LogLevel.Warning).Should().Be(1);
        logs.Count(x => x.Level == LogLevel.Information).Should().Be(attempts - 1);
        host.Audit.Of(SecurityAuditActions.McpCallerRefused).Should().HaveCount(ConfiguredMcpCallerMapper.MaxRefusalEventsPerMinute);
    }

    [Test]
    public async Task AnAdmittedCaller_RecordsNoRefusal()
    {
        var host = new Host(UsersOn());

        var caller = await host.Mapper.MapAsync(UserToken(), CancellationToken.None);

        caller.Should().NotBeNull();
        host.Audit.Events.Should().BeEmpty();
        host.Logs.Entries.Should().NotContain(x => x.EventId == ConfiguredMcpCallerMapper.RefusedEvent);
    }

    [Test]
    public async Task TheCallerConfigurationView_ShowsWhatDecidesACaller_AndNoHostClaimValue()
    {
        var options = new McpCallerOptions
        {
            AllowedTenants = [TenantId],
            Users = new McpUserCallerOptions
            {
                Enabled = true,
                RequiredRoles = ["Mcp.Analyst"],
                ProjectIds = [7, 3, 7],
                GroupProjects = { ["Mcp.Finance"] = [12] },
                ManageMembership = McpMembershipManagement.Additive,
                AccessMappings =
                {
                    ["Mcp.Finance"] = new McpAccessMappingOptions { GlobalRole = "Viewer", Projects = { ["12"] = "Editor" } }
                },
                HostClaimMappings =
                {
                    ["Mcp.Finance"] = [new McpHostClaimOptions { Type = "permission", Value = "invoices.read" }]
                }
            },
            Systems =
            [
                new McpSystemCallerOptions
                {
                    Name = "aiproxy",
                    ClientId = ClientId,
                    ProjectIds = [3],
                    Scope = McpCallerScope.Read,
                    HostClaims = [new McpHostClaimOptions { Type = "role", Value = "service-desk-agent" }]
                }
            ]
        };
        var host = new Host(options);
        var handler = new GetMcpCallerConfigurationHandler(Options.Create(options), host.Mapper, BearerOptions());

        var result = await handler.HandleAsync(new GetMcpCallerConfigurationQuery(), CancellationToken.None);

        result.InEffect.Should().BeTrue();
        result.BearerEnabled.Should().BeTrue();
        result.Audiences.Should().Equal(Audience);
        result.Issuers.Should().ContainSingle().Which.Should().Contain(TenantId);
        result.AllowedTenants.Should().Equal(TenantId);
        result.Users.Enabled.Should().BeTrue();
        result.Users.RequiredRoles.Should().Equal("Mcp.Analyst");
        result.Users.ProjectIds.Should().Equal(3, 7);
        result.Users.GroupProjects.Should().ContainSingle().Which.Should().BeEquivalentTo(new McpGroupProjectsConfiguration("Mcp.Finance", [12]));
        result.Users.ManageMembership.Should().Be("Additive");
        result.Users.Scope.Should().Be("Execute");
        var mapping = result.Users.AccessMappings.Should().ContainSingle().Which;
        mapping.Key.Should().Be("Mcp.Finance");
        mapping.GlobalRole.Should().Be("Viewer");
        mapping.Projects.Should().Equal(new McpAccessMappingProject("12", "Editor"));
        result.Users.HostClaimMappings.Should().ContainSingle().Which.ClaimTypes.Should().Equal("permission");
        var system = result.Systems.Should().ContainSingle().Which;
        system.Name.Should().Be("aiproxy");
        system.ClientId.Should().Be(ClientId);
        system.Scope.Should().Be("Read");
        system.HostClaimTypes.Should().Equal("role");
        var json = System.Text.Json.JsonSerializer.Serialize(result);
        json.Should().NotContain("invoices.read").And.NotContain("service-desk-agent");
    }

    [Test]
    public async Task TheCallerConfigurationView_SaysWhenTheHostsOwnMapperDecides_AndWhenBearerIsOff()
    {
        var handler = new GetMcpCallerConfigurationHandler(Options.Create(new McpCallerOptions()), new HostMapper());

        var result = await handler.HandleAsync(new GetMcpCallerConfigurationQuery(), CancellationToken.None);

        result.InEffect.Should().BeFalse();
        result.BearerEnabled.Should().BeFalse();
        result.Issuers.Should().BeEmpty();
        result.Audiences.Should().BeEmpty();
        result.Users.Enabled.Should().BeFalse();
        result.Systems.Should().BeEmpty();
    }

    private static McpCallerOptions UsersOn(Action<McpUserCallerOptions>? configure = null)
    {
        var users = new McpUserCallerOptions { Enabled = true, AutoProvision = false, AllowAnyTenantUser = true };
        configure?.Invoke(users);

        return new McpCallerOptions { Users = users };
    }

    private static ClaimsPrincipal UserToken(string tenantId = TenantId, string audience = Audience)
    {
        return Token(
            ("tid", tenantId),
            ("aud", audience),
            ("oid", UserOid),
            ("sub", "pairwise-subject"),
            ("azp", ClientId),
            ("scp", "Mcp.Access"),
            ("preferred_username", "ana@contoso.example"),
            ("name", "Ana Analyst"));
    }

    private static ClaimsPrincipal Token(params (string Type, string Value)[] claims)
    {
        return new ClaimsPrincipal(new ClaimsIdentity(claims.Select(x => new Claim(x.Type, x.Value)), "Bearer"));
    }

    private static JwtAuthenticationOptions BearerOptions()
    {
        return new JwtAuthenticationOptions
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
        };
    }

    private sealed class Host
    {
        public Host(McpCallerOptions options)
        {
            if (options.AllowedTenants.Count == 0)
            {
                options.AllowedTenants.Add(TenantId);
            }

            Mapper = new ConfiguredMcpCallerMapper(
                Options.Create(options),
                new MemoryCache(new MemoryCacheOptions()),
                SecurityAuditTestKit.CallerHasher,
                Logs.For<ConfiguredMcpCallerMapper>(),
                registeredUserManagementService: null,
                BearerOptions(),
                accessReconciler: null,
                Audit);
        }

        public LogRecorder Logs { get; } = new();

        public RecordingSecurityAudit Audit { get; } = new();

        public ConfiguredMcpCallerMapper Mapper { get; }
    }

    private sealed class HostMapper : IMcpCallerMapper
    {
        public Task<McpCaller?> MapAsync(ClaimsPrincipal jwtPrincipal, CancellationToken cancellationToken)
        {
            return Task.FromResult<McpCaller?>(null);
        }
    }
}
