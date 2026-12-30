using Beacon.Core.Authorization;
using Beacon.Core.HostEndpoints;
using Warp.Core.Handlers;

namespace Beacon.Core.Handlers.HostTools;

internal sealed class GetHostToolsHandler(IHostEndpointToolInventory? inventory = null)
    : IRequestHandler<GetHostToolsQuery, GetHostToolsResult>
{
    public Task<GetHostToolsResult> HandleAsync(GetHostToolsQuery request, CancellationToken cancellationToken)
    {
        // No inventory: the host did not call AddHostEndpointTools, or serves the API without the MCP server.
        var result = inventory == null
            ? new GetHostToolsResult(false, null)
            : new GetHostToolsResult(true, inventory.Get());

        return Task.FromResult(result);
    }
}

[ProjectScopeExempt("the host's exposed endpoints, deployment configuration read by a SecurityAdmin", Policy = BeaconPermissions.SecurityAdminPolicy)]
public record GetHostToolsQuery : IRequest<GetHostToolsResult>;

/// <param name="Enabled">False when the host exposes no endpoint tools through this process.</param>
public record GetHostToolsResult(bool Enabled, HostEndpointToolInventory? Inventory);
