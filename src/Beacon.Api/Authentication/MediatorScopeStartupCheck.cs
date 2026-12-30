using Warp.Core.Handlers;

namespace Beacon.Api.Authentication;

/// <summary>
/// Fails startup when Beacon's endpoints are served over a mediator that gives every send a scope of its own
/// (<see cref="WarpMediatorOptions.ScopePerSend"/>). The host's Warp and Beacon share one mediator, and Beacon's handlers
/// belong to the request's scope: the security stamp a password change leaves there for the session that goes on would be
/// lost, and the session would adopt whatever stamp is stored.
/// </summary>
internal sealed class MediatorScopeStartupCheck(IEnumerable<WarpMediatorOptions> options) : IStartupFilter
{
    internal const string Message =
        "Beacon's endpoints are mapped, but the mediator runs every send in a scope of its own (WarpMediatorOptions.ScopePerSend): " +
        "Beacon's handlers run in the request's scope. Turn ScopePerSend off in the process that serves Beacon.";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        if (options.Any(x => x.ScopePerSend))
        {
            throw new InvalidOperationException(Message);
        }

        return next;
    }
}
