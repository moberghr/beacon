using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Handlers.Projects;
using Beacon.Core.Worker;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Warp.Core.Handlers;

namespace Beacon.Tests.Unit.Hosting;

/// <summary>
/// Beacon's requests run on the one mediator a host's own Warp uses too: whichever of the two registers first, a request
/// has one handler and one project authorization check, and Beacon's endpoints refuse a mediator that leaves the request's
/// scope.
/// </summary>
[TestFixture]
public class MediatorRegistrationTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void BesideAHostsOwnRegistration_EachRequestHasOneHandler_AndOneAuthorizationCheck(bool hostFirst)
    {
        var services = new ServiceCollection();
        if (hostFirst)
        {
            services.AddWarpMediator();
        }

        AddCore(services);
        if (!hostFirst)
        {
            services.AddWarpMediator();
        }

        services.Should().ContainSingle(x => x.ServiceType == typeof(IMediator));
        services.Should().ContainSingle(x => x.ServiceType == typeof(IRequestHandler<GetProjectDetailQuery, GetProjectDetailResult>));
        services.Should().ContainSingle(x => x.ServiceType == typeof(IPipelineBehavior<,>) && x.ImplementationType == typeof(ProjectAuthorizationBehavior<,>));
    }

    [Test]
    public void EveryRequestOfBeacon_HasExactlyOneHandler()
    {
        var services = new ServiceCollection();
        AddCore(services);
        services.AddWarpMediator(null, typeof(Beacon.AI.ServiceConfiguration).Assembly);
        var handled = services
            .Where(x => x.ServiceType.IsGenericType && x.ServiceType.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
            .Select(x => x.ServiceType.GetGenericArguments()[0])
            .Where(x => x.Assembly != typeof(MediatorRegistrationTests).Assembly)
            .ToList();

        handled.Should().OnlyHaveUniqueItems();
        handled.Should().HaveCountGreaterThan(200).And.BeEquivalentTo(BeaconApiRoutes.RequestTypes());
    }

    [TestCase(true)]
    [TestCase(false)]
    public void BeaconsEndpoints_RefuseAMediatorWithAScopePerSend(bool scopePerSend)
    {
        var services = new ServiceCollection();
        services.AddWarpMediator(x => x.ScopePerSend = scopePerSend);
        services.AddBeaconApiAuthorization();
        var registered = services.Single(x => x.ServiceType == typeof(IStartupFilter) && x.ImplementationType == typeof(MediatorScopeStartupCheck));
        using var provider = services.BuildServiceProvider();
        var check = (IStartupFilter)ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!);
        Action<IApplicationBuilder> next = _ => { };

        var act = () => check.Configure(next);

        if (scopePerSend)
        {
            act.Should().Throw<InvalidOperationException>().WithMessage(MediatorScopeStartupCheck.Message);

            return;
        }

        act.Should().NotThrow().Which.Should().BeSameAs(next);
    }

    private static void AddCore(IServiceCollection services)
    {
        // A throwaway key: AddBeaconServices refuses to start without one (§1.1). Never a real secret (§1.2).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Beacon:EncryptionKey"] = TestEncryptionKey.Value
            })
            .Build();
        services.AddLogging();
        services.AddBeaconServices(configuration, x => x.AddBeaconScheduler<NoOpScheduler>());
    }

    private sealed class NoOpScheduler : IBeaconScheduler
    {
        public Task AddOrUpdate(int subscriptionId, string subscriptionName, string cron) => Task.CompletedTask;

        public Task Remove(int subscriptionId, string subscriptionName) => Task.CompletedTask;
    }
}
