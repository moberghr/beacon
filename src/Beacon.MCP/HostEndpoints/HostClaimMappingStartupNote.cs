using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;

namespace Beacon.MCP.HostEndpoints;

/// <summary>
/// Says at startup what <c>Beacon:Mcp:Callers:Users:HostClaimMappings</c> does for endpoint tools: each key with the
/// number of claims it grants (never a claim), and whether the map is in force at all. It is ignored while user callers
/// are off or the host replaced the configured caller mapper, and a host's own principal factory decides for itself
/// whether the mapped claims reach the principal.
/// </summary>
internal static class HostClaimMappingStartupNote
{
    public static void Log(IServiceProvider services)
    {
        var users = services.GetService<IOptions<McpCallerOptions>>()?.Value.Users;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger(typeof(HostClaimMappingStartupNote).FullName!);
        if (users == null || logger == null || users.HostClaimMappings.Count == 0)
        {
            return;
        }

        using var scope = services.CreateScope();
        var configuredMapper = scope.ServiceProvider.GetService<IMcpCallerMapper>() is ConfiguredMcpCallerMapper;
        if (!users.Enabled || !configuredMapper)
        {
            logger.LogWarning(
                "Beacon:Mcp:Callers:Users:HostClaimMappings is set but not in force: {Reason}.",
                users.Enabled ? "the host registered its own IMcpCallerMapper" : "Users:Enabled is off");
            return;
        }

        foreach (var mapping in users.HostClaimMappings.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            logger.LogInformation(
                "Endpoint tools: a user caller holding the Entra app role or group {MappingKey} gets {ClaimCount} host claim(s).",
                mapping.Key,
                mapping.Value?.Count ?? 0);
        }

        if (services.GetService<IMcpHostPrincipalFactory>() is not DefaultMcpHostPrincipalFactory)
        {
            logger.LogInformation(
                "The host registered its own IMcpHostPrincipalFactory: it decides whether the claims of Beacon:Mcp:Callers:Users:HostClaimMappings reach the principal an endpoint tool runs as.");
        }
    }
}
