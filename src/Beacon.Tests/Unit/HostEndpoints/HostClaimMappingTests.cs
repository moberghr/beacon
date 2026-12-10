using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Beacon.Core.Authentication;
using Beacon.Core.Configuration;
using Beacon.Core.HostEndpoints;
using Beacon.Core.Mcp;
using static Beacon.Tests.Unit.HostEndpoints.HostEndpointDispatchTests;

namespace Beacon.Tests.Unit.HostEndpoints;

/// <summary>
/// <c>Beacon:Mcp:Callers:Users:HostClaimMappings</c> end to end, with the configured caller mapper and the default
/// principal factory (no host code): an Entra app role mapped to a host role claim opens a <c>[Authorize(Roles)]</c>
/// endpoint tool, read or write, and a caller without it is forbidden.
/// </summary>
[TestFixture]
public class HostClaimMappingTests
{
    private const string TenantId = "11111111-1111-1111-1111-111111111111";
    private const string Audience = "api://beacon";

    private HostEndpointTestHost _host = null!;

    [OneTimeSetUp]
    public async Task StartHost()
    {
        _host = await HostEndpointTestHost.StartAsync(
            [typeof(ServiceDeskController)],
            configure: x => x.AllowWriteTools = true);
    }

    [OneTimeTearDown]
    public async Task StopHost()
    {
        await _host.DisposeAsync();
    }

    [Test]
    public async Task AMappedAppRole_OpensARoleGuardedTool_ReadAndWrite()
    {
        var service = _host.CreateService(HostEndpointTestHost.OuterRequest(await MappedCallerAsync("ServiceDesk.Agent")));

        var read = await service.CallAsync("api_desk_queue", Args(new { }), CancellationToken.None);
        var write = await service.CallAsync("api_desk_close", Args(new { id = 4 }), CancellationToken.None);

        read.IsError.Should().NotBe(true, Text(read));
        read.StructuredContent!.Value.GetProperty("isAgent").GetBoolean().Should().BeTrue();
        write.IsError.Should().NotBe(true, Text(write));
        write.StructuredContent!.Value.GetProperty("closed").GetInt32().Should().Be(4);
    }

    [Test]
    public async Task ACallerWithoutTheMappedRole_IsForbidden_ReadAndWrite()
    {
        var service = _host.CreateService(HostEndpointTestHost.OuterRequest(await MappedCallerAsync("ServiceDesk.Viewer")));

        var read = await service.CallAsync("api_desk_queue", Args(new { }), CancellationToken.None);
        var write = await service.CallAsync("api_desk_close", Args(new { id = 4 }), CancellationToken.None);

        Text(read).Should().Be("Forbidden.");
        Text(write).Should().Be("Forbidden.");
    }

    // The real mapper decides the host claims from the token's app roles; the test host's project and user are kept.
    private static async Task<McpCaller> MappedCallerAsync(string appRole)
    {
        var options = new McpCallerOptions
        {
            AllowedTenants = [TenantId],
            Users = new McpUserCallerOptions
            {
                Enabled = true,
                AutoProvision = false,
                AllowAnyTenantUser = true,
                HostClaimMappings = new Dictionary<string, List<McpHostClaimOptions>>
                {
                    ["ServiceDesk.Agent"] = [new McpHostClaimOptions { Type = ClaimTypes.Role, Value = "Agent" }]
                }
            }
        };
        var mapper = new ConfiguredMcpCallerMapper(
            Options.Create(options),
            new MemoryCache(new MemoryCacheOptions()),
            new McpCallerSubjectHasher(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            NullLogger<ConfiguredMcpCallerMapper>.Instance,
            null,
            new JwtAuthenticationOptions
            {
                EnableBearerAuthentication = true,
                Validation = new JwtValidationOptions { ValidAudience = Audience }
            });
        var token = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("tid", TenantId),
                new Claim("aud", Audience),
                new Claim("oid", "22222222-2222-2222-2222-222222222222"),
                new Claim("scp", "Mcp.Access"),
                new Claim("roles", appRole)
            ],
            "Bearer"));

        var mapped = await mapper.MapAsync(token, CancellationToken.None);

        return HostEndpointTestHost.UserCaller(hostClaims: [.. mapped!.HostClaims]);
    }
}

[ApiController]
[Route("desk")]
public sealed class ServiceDeskController : ControllerBase
{
    [HttpGet("queue")]
    [Authorize(Roles = "Agent")]
    [BeaconTool("desk_queue", Description = "The service desk queue.", ReadOnly = true)]
    public IActionResult Queue() => Ok(new { isAgent = User.IsInRole("Agent") });

    [HttpPost("close")]
    [Authorize(Roles = "Agent")]
    [BeaconTool("desk_close", Description = "Close a ticket.", ReadOnly = false)]
    public IActionResult Close([FromForm] int id) => Ok(new { closed = id });
}
