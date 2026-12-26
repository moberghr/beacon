using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;

namespace Beacon.Api.Authentication;

/// <summary>
/// Fails startup when a host user resolver is registered but would not decide who uses Beacon: not through
/// <c>AddHostUserResolver</c>, without user management or <see cref="UserManagementOptions.HostOwnsSignIn"/> (Beacon would
/// then sign people in too), in the MCP gateway (whose own policy decides), or without <c>UseBeaconAuthentication</c> in the
/// pipeline. Warns when the resolver may give the Admin role but the approval workflow reviews its grants, so it gives it
/// to nobody new. Does nothing without a resolver.
/// </summary>
internal sealed class HostUserResolverStartupCheck(
    IServiceProvider services,
    ILogger<HostUserResolverStartupCheck> logger) : IStartupFilter
{
    internal static readonly EventId AdminGrantsReviewedEvent = new(9138, "HostUserResolverAdminGrantsReviewed");

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        var registration = services.GetService<HostUserResolverRegistration>();
        if (registration == null)
        {
            if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(IBeaconHostUserResolver)) == true)
            {
                throw new InvalidOperationException(
                    $"An {nameof(IBeaconHostUserResolver)} is registered but not used: register it with AddHostUserResolver.");
            }

            return next;
        }

        if (services.GetService<McpGatewayDeployment>() != null)
        {
            throw new InvalidOperationException(
                "AddHostUserResolver has no effect in the MCP gateway, whose own admin policy decides who administers Beacon.");
        }

        var configuration = services.GetRequiredService<BeaconConfiguration>();
        if (!configuration.UserManagement.Enabled || !configuration.UserManagement.HostOwnsSignIn)
        {
            throw new InvalidOperationException(
                $"AddHostUserResolver needs user management with {nameof(UserManagementOptions.HostOwnsSignIn)} on.");
        }

        if (registration.Options.AllowAdminRole && configuration.ApprovalWorkflow.Covers(ChangeApprovalKind.AdminRoleGrant))
        {
            logger.LogWarning(
                AdminGrantsReviewedEvent,
                "The host user resolver may give the Admin role, but the approval workflow reviews its grants ({Option}): the resolver gives it to nobody who does not hold it already",
                nameof(ApprovalWorkflowOptions.CoversAdminRoleGrants));
        }

        return builder =>
        {
            next(builder);
            if (!registration.InPipeline)
            {
                throw new InvalidOperationException(
                    "AddHostUserResolver needs UseBeaconAuthentication (or UseBeaconPipeline) in the request pipeline: without it no session is resolved.");
            }
        };
    }
}
