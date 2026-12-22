using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Beacon.Tests.Integration.Api;

/// <summary>
/// Stops a hosted service once, however often its host is stopped. Disposing a <c>WebApplicationFactory</c> stops the
/// host, which also ends the <c>app.Run()</c> of the sample's Program, and that stops the same host a second time. Warp's
/// server registration deletes its row on stop: two stops at once both find the row, and the slower delete fails the
/// fixture's teardown. Every caller waits for the one stop and sees its failure.
/// </summary>
internal sealed class StopOnceHostedService(IHostedService inner) : IHostedService
{
    private readonly Lock _gate = new();
    private Task? _stop;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return inner.StartAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return _stop ??= inner.StopAsync(cancellationToken);
        }
    }

    /// <summary>Wraps the registered hosted service of type <typeparamref name="TService"/>, keeping its start order.</summary>
    public static void Wrap<TService>(IServiceCollection services)
        where TService : class, IHostedService
    {
        for (var i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(IHostedService) && services[i].ImplementationType == typeof(TService))
            {
                services[i] = ServiceDescriptor.Singleton<IHostedService>(
                    x => new StopOnceHostedService(ActivatorUtilities.CreateInstance<TService>(x)));

                return;
            }
        }

        throw new InvalidOperationException($"{typeof(TService).Name} is not registered as a hosted service.");
    }
}
