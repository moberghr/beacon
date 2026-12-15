using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;

namespace Beacon.Api;

/// <summary>
/// Notes once at startup what stands between <c>Beacon:Mcp:Callers:Users:ManageMembership</c> and its effect: a
/// caller mapper other than the configured one (the mappings are not read), a host that manages project membership
/// itself (the <c>Projects</c> part writes nothing), and Managed mode with more than one accepted audience (app roles
/// are per resource app, so tokens for different audiences can make rows come and go). Nothing is logged while the
/// mode is off. Configuration names only (§1.11).
/// </summary>
internal sealed class ExternalAccessStartupNote(
    IOptions<McpCallerOptions> options,
    IServiceProvider services,
    ILogger<ExternalAccessStartupNote> logger) : IStartupFilter
{
    internal static readonly EventId MappingsIgnoredEvent = new(9126, "AccessMappingsIgnored");
    internal static readonly EventId MembershipNotManagedEvent = new(9127, "AccessMappingsMembershipNotManaged");
    internal static readonly EventId SeveralAudiencesEvent = new(9128, "AccessMappingsSeveralAudiences");

    private const string ModeKey = $"{McpCallerOptions.SectionName}:Users:{nameof(McpUserCallerOptions.ManageMembership)}";
    private const string MappingsKey = $"{McpCallerOptions.SectionName}:Users:{nameof(McpUserCallerOptions.AccessMappings)}";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        Note();

        return next;
    }

    internal void Note()
    {
        var users = options.Value.Users;
        if (users.ManageMembership == McpMembershipManagement.Off)
        {
            return;
        }

        using var scope = services.CreateScope();
        if (!users.Enabled || scope.ServiceProvider.GetService<IMcpCallerMapper>() is not ConfiguredMcpCallerMapper)
        {
            logger.LogWarning(
                MappingsIgnoredEvent,
                "{ModeKey} is {Mode}, but user callers are off or the host registered its own MCP caller mapper: {MappingsKey} are not applied",
                ModeKey,
                users.ManageMembership,
                MappingsKey);

            return;
        }

        if (scope.ServiceProvider.GetService<IExternalAccessReconciler>()?.ManagesMembership != true)
        {
            logger.LogWarning(
                MembershipNotManagedEvent,
                "{ModeKey} is {Mode}, but Beacon does not manage project membership here (the host supplies it, or user management is off): the Projects part of {MappingsKey} writes nothing; only GlobalRole is applied",
                ModeKey,
                users.ManageMembership,
                MappingsKey);
        }

        var audiences = services.GetService<JwtAuthenticationOptions>()?.Validation.EffectiveAudiences().Count ?? 0;
        if (users.ManageMembership == McpMembershipManagement.Managed && audiences > 1)
        {
            logger.LogWarning(
                SeveralAudiencesEvent,
                "{ModeKey} is Managed and {AudienceCount} bearer audiences are accepted: app roles are per resource app, so tokens for different audiences can carry different roles and make managed roles and memberships come and go. Accept one resource app's audiences, or map groups",
                ModeKey,
                audiences);
        }
    }
}
