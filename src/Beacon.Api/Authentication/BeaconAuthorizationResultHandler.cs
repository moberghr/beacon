using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beacon.Api.Authentication;

/// <summary>
/// Answers a refused API request on Beacon's routes with Beacon's 401 or 403 problem, whatever the host's default challenge
/// and forbid schemes are, while the host names schemes of its own (<c>Authentication.HostSchemes</c>). Everything else goes to
/// the handler registered before it: a host route, a page, a policy that names its schemes, and every request of a host
/// that names none.
/// </summary>
internal sealed class BeaconAuthorizationResultHandler(IAuthorizationMiddlewareResultHandler inner) : IAuthorizationMiddlewareResultHandler
{
    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Succeeded
            || policy.AuthenticationSchemes.Count > 0
            || BeaconSessionAuthenticator.HostSchemesOf(context.RequestServices).Count == 0
            || !BeaconRequestPaths.IsBeaconRequest(context)
            || !BeaconApiRequest.Is(context))
        {
            return inner.HandleAsync(next, context, policy, authorizeResult);
        }

        return authorizeResult.Forbidden
            ? BeaconAuthenticationResponses.WriteProblemAsync(context, StatusCodes.Status403Forbidden, AuthServiceExtensions.ApiKeyRefusalDetail(context))
            : BeaconAuthenticationResponses.WriteProblemAsync(context, StatusCodes.Status401Unauthorized);
    }

    /// <summary>
    /// Puts this handler around the one registered so far (the framework's, or the host's). A host that registers its own
    /// afterwards replaces both, and then decides these answers itself.
    /// </summary>
    public static void AddTo(IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(Marker)))
        {
            return;
        }

        var current = services.LastOrDefault(x => x.ServiceType == typeof(IAuthorizationMiddlewareResultHandler) && !x.IsKeyedService);
        services.AddSingleton<Marker>();
        services.Replace(ServiceDescriptor.Describe(
            typeof(IAuthorizationMiddlewareResultHandler),
            x => new BeaconAuthorizationResultHandler(Create(current, x)),
            current?.Lifetime ?? ServiceLifetime.Transient));
    }

    private static IAuthorizationMiddlewareResultHandler Create(ServiceDescriptor? descriptor, IServiceProvider services)
    {
        if (descriptor?.ImplementationInstance is IAuthorizationMiddlewareResultHandler instance)
        {
            return instance;
        }

        if (descriptor?.ImplementationFactory != null)
        {
            return (IAuthorizationMiddlewareResultHandler)descriptor.ImplementationFactory(services);
        }

        return descriptor?.ImplementationType == null
            ? new AuthorizationMiddlewareResultHandler()
            : (IAuthorizationMiddlewareResultHandler)ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType);
    }

    private sealed class Marker;
}
