using Microsoft.Extensions.DependencyInjection;
using Beacon.Core.Authentication;
using Beacon.Core.Worker.Hosting;

namespace Beacon.Core;

public static class HostUserResolverRegistrationExtensions
{
    /// <summary>
    /// Lets the host decide who may use Beacon and with which roles, for the sessions it signs in
    /// (<see cref="IBeaconHostUserResolver"/>). Needs user management with
    /// <see cref="UserManagementOptions.HostOwnsSignIn"/> and <c>UseBeaconAuthentication</c> (or <c>UseBeaconPipeline</c>);
    /// startup fails without them. Call it once, in the process that serves Beacon: one registered with
    /// <c>AddBeaconWorker</c> serves no session, so it throws there.
    /// </summary>
    public static BeaconBuilder AddHostUserResolver<TResolver>(this BeaconBuilder builder, Action<HostUserResolverOptions>? configure = null)
        where TResolver : class, IBeaconHostUserResolver
    {
        ArgumentNullException.ThrowIfNull(builder);
        BeaconWorkerHost.Refuse(builder.Services, nameof(AddHostUserResolver));

        if (builder.Services.Any(x => x.ServiceType == typeof(HostUserResolverRegistration)))
        {
            throw new InvalidOperationException("A host user resolver is already registered: call AddHostUserResolver once.");
        }

        var options = new HostUserResolverOptions();
        configure?.Invoke(options);
        options.Validate();

        builder.Services.AddSingleton(new HostUserResolverRegistration(options));
        builder.Services.AddScoped<IBeaconHostUserResolver, TResolver>();
        builder.Services.AddScoped<HostUserSynchronizer>();
        builder.Services.AddSingleton<HostUserSessions>();

        return builder;
    }
}
