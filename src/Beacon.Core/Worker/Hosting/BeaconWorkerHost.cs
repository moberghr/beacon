using Beacon.Core.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Beacon.Core.Worker.Hosting;

/// <summary>
/// Whether a process was registered with <c>AddBeaconWorker</c>, and the refusals that keep it one: it runs Beacon's jobs
/// and serves none of Beacon's routes, so nothing that registers or maps them runs beside it.
/// </summary>
internal static class BeaconWorkerHost
{
    /// <summary>
    /// The web host runs without Beacon user management too (<c>Beacon:Worker:AllowWithoutUserManagement</c>). Without it a
    /// worker needs user management on: off, work whose owner is no stored user runs as the system instead of being skipped.
    /// </summary>
    public const string AllowWithoutUserManagementKey = "Beacon:Worker:AllowWithoutUserManagement";

    /// <summary>Marks <paramref name="services"/> as a worker's.</summary>
    public static void Mark(IServiceCollection services)
    {
        services.AddSingleton<BeaconWorkerMarker>();
    }

    /// <summary>Throws when <paramref name="services"/> already hold Beacon, or Beacon's web services.</summary>
    public static void RefuseBesideAnotherHost(IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(BeaconConfiguration)))
        {
            throw new InvalidOperationException(
                "Beacon is already registered in this process: call AddBeaconWorker once, and not beside AddBeacon or AddBeaconServices.");
        }

        if (services.Any(x => x.ServiceType == typeof(IBeaconRequestPrincipal) && x.ImplementationType != typeof(NoRequestPrincipal)))
        {
            throw new InvalidOperationException(
                "AddBeaconWorker registers a process that serves no request, but a request principal is registered: use AddBeacon in a process that serves Beacon.");
        }
    }

    /// <summary>Throws when <paramref name="services"/> are a worker's; <paramref name="entryPoint"/> belongs to a web host.</summary>
    public static void Refuse(IServiceCollection services, string entryPoint)
    {
        if (services.Any(x => x.ServiceType == typeof(BeaconWorkerMarker)))
        {
            throw Refusal(entryPoint);
        }
    }

    /// <inheritdoc cref="Refuse(IServiceCollection, string)"/>
    public static void Refuse(IServiceProvider services, string entryPoint)
    {
        if (services.GetService<BeaconWorkerMarker>() != null)
        {
            throw Refusal(entryPoint);
        }
    }

    private static InvalidOperationException Refusal(string entryPoint)
    {
        return new InvalidOperationException(
            $"{entryPoint} is not available in a process registered with AddBeaconWorker, which runs Beacon's jobs and serves none of its routes: use AddBeacon in a process that serves Beacon.");
    }
}

/// <summary>The service <see cref="BeaconWorkerHost.Mark"/> registers.</summary>
internal sealed class BeaconWorkerMarker;
