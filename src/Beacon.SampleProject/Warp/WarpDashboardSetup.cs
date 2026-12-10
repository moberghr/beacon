using Beacon.Api.Endpoints;
using Warp.Dashboard;

namespace Beacon.SampleProject.Warp;

public static class WarpDashboardSetup
{
    /// <summary>
    /// Maps the Warp dashboard and puts Beacon's Admin policy on every endpoint it maps: the page, its assets, its API
    /// and its realtime hub. Warp's own default (no convention on the returned builder) admits every request, so the
    /// sample maps the dashboard only through this method. A signed-out caller is challenged (Beacon's login page), a
    /// signed-in caller who is not an Admin gets a 403.
    /// </summary>
    public static IEndpointConventionBuilder MapGuardedWarpDashboard(this WebApplication app, string routePrefix)
    {
        return app.MapWarpDashboard(routePrefix)
            .RequireAuthorization(BeaconApiEndpoints.AdminPolicyName);
    }
}
