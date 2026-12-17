using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Beacon.MCP.HostEndpoints;

/// <summary>
/// The host middleware a dispatched call runs through (<see cref="HostEndpointToolOptions.UseMiddleware{TMiddleware}"/>,
/// <see cref="HostEndpointToolOptions.Use"/>), built once over the root provider as the host's own pipeline is. Its
/// terminal runs the call's continuation (the dispatch middlewares and the endpoint) only while the request is still
/// the one Beacon authorized: the same <see cref="HttpContext"/>, principal, identities, claims, request services,
/// endpoint and route values (<see cref="HostEndpointPipelineCall"/>, which checks again right before the endpoint).
/// Anything else refuses the call before the endpoint runs.
/// </summary>
internal static class HostEndpointMiddlewarePipeline
{
    /// <summary>
    /// Checks the dispatch headers against the host's antiforgery header and the tools' own header arguments, then
    /// builds the pipeline; null when the host registered no middleware. Throws on a registration that cannot work,
    /// which fails startup (or, on a host whose startup filter did not run, every call).
    /// </summary>
    public static RequestDelegate? Build(IServiceProvider services, HostEndpointToolOptions options, IReadOnlyList<HostEndpointToolDescriptor> tools)
    {
        EnsureRequestHeadersAllowed(services, options, tools);

        if (options.Middleware.Count == 0)
        {
            return null;
        }

        var app = new ApplicationBuilder(services);
        foreach (var middleware in options.Middleware)
        {
            middleware(app);
        }

        app.Run(RunCallAsync);

        return app.Build();
    }

    private static void EnsureRequestHeadersAllowed(IServiceProvider services, HostEndpointToolOptions options, IReadOnlyList<HostEndpointToolDescriptor> tools)
    {
        if (options.RequestHeaders.Count == 0)
        {
            return;
        }

        var antiforgeryHeader = services.GetService<IAntiforgery>() == null
            ? null
            : services.GetService<IOptions<AntiforgeryOptions>>()?.Value.HeaderName;
        if (antiforgeryHeader != null && options.RequestHeaders.ContainsKey(antiforgeryHeader))
        {
            throw new InvalidOperationException(
                $"AddHostEndpointTools: the request header '{antiforgeryHeader}' is the host's antiforgery header and cannot be set on a dispatched call.");
        }

        foreach (var tool in tools)
        {
            var taken = tool.Parameters
                .Concat(tool.CallerBindings
                    .Where(x => x.Parameter != null)
                    .Select(x => x.Parameter!))
                .Where(x => x.Source == HostEndpointParameterSource.Header)
                .Where(x => options.RequestHeaders.ContainsKey(x.HttpName))
                .Select(x => x.HttpName)
                .FirstOrDefault();
            if (taken != null)
            {
                throw new InvalidOperationException(
                    $"AddHostEndpointTools: the request header '{taken}' is a header argument of the tool '{tool.Name}'. Set it one way only.");
            }
        }
    }

    private static Task RunCallAsync(HttpContext httpContext)
    {
        // A middleware that passed another HttpContext on reaches here without the call: nothing runs, and the
        // dispatcher reports the call refused because its endpoint never ran.
        var call = httpContext.Features.Get<HostEndpointPipelineCall>();

        return call == null ? Task.CompletedTask : call.RunAsync(httpContext);
    }
}

/// <summary>
/// One dispatched call on its way to its endpoint: who it was authorized as, and what runs after. The request is
/// compared with the one authorized at the host middleware's terminal and again right before the endpoint, after the
/// <see cref="Beacon.Core.HostEndpoints.IHostEndpointDispatchMiddleware"/> chain: the same <see cref="HttpContext"/>, request services,
/// endpoint and route values, and the same principal, identities (each with its name and role claim types and label)
/// and claims (type, value, value type and issuer, in order).
/// </summary>
internal sealed class HostEndpointPipelineCall
{
    public const string ContextChanged = "context_changed";
    public const string PrincipalChanged = "principal_changed";
    public const string ServicesChanged = "services_changed";
    public const string EndpointChanged = "endpoint_changed";
    public const string RouteValuesChanged = "route_values_changed";

    private readonly HttpContext _httpContext;
    private readonly ClaimsPrincipal _principal;
    private readonly IReadOnlyList<IdentitySnapshot> _identities;
    private readonly IServiceProvider _requestServices;
    private readonly Endpoint _endpoint;
    private readonly IReadOnlyList<KeyValuePair<string, object?>> _routeValues;
    private readonly Func<Task> _continuation;
    private int _entries;

    public HostEndpointPipelineCall(HttpContext httpContext, Endpoint endpoint, Func<Task> continuation)
    {
        _httpContext = httpContext;
        _principal = httpContext.User;
        _identities = Snapshot(httpContext.User);
        _requestServices = httpContext.RequestServices;
        _endpoint = endpoint;
        _routeValues = RouteValuesOf(httpContext);
        _continuation = continuation;
    }

    /// <summary>Why the call was refused before its endpoint ran (a code, never a value); null when it was not.</summary>
    public string? Refusal { get; private set; }

    /// <summary>A middleware called <c>next</c> more than once; the endpoint ran only the first time.</summary>
    public bool EnteredAgain { get; private set; }

    /// <summary>The host middleware's terminal: runs the continuation (the dispatch middlewares and the endpoint) once.</summary>
    public Task RunAsync(HttpContext httpContext)
    {
        if (Interlocked.Increment(ref _entries) > 1)
        {
            EnteredAgain = true;

            return Task.CompletedTask;
        }

        return ProceedAsync(httpContext, _continuation);
    }

    /// <summary>
    /// The dispatch middlewares' terminal: runs <paramref name="endpoint"/> only while the request is still the one
    /// authorized, since a dispatch middleware ran after the host middleware's check.
    /// </summary>
    public Task RunEndpointAsync(Func<Task> endpoint) => ProceedAsync(_httpContext, endpoint);

    private Task ProceedAsync(HttpContext httpContext, Func<Task> next)
    {
        Refusal = Verify(httpContext);
        if (Refusal == null)
        {
            return next();
        }

        // What the middleware's second half sees for an endpoint that did not run; the dispatcher discards the response.
        if (!_httpContext.Response.HasStarted)
        {
            _httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
        }

        return Task.CompletedTask;
    }

    private string? Verify(HttpContext httpContext)
    {
        if (!ReferenceEquals(httpContext, _httpContext))
        {
            return ContextChanged;
        }

        if (!ReferenceEquals(httpContext.RequestServices, _requestServices))
        {
            return ServicesChanged;
        }

        if (!ReferenceEquals(httpContext.GetEndpoint(), _endpoint))
        {
            return EndpointChanged;
        }

        if (!SameRouteValues(RouteValuesOf(httpContext), _routeValues))
        {
            return RouteValuesChanged;
        }

        if (!ReferenceEquals(httpContext.User, _principal))
        {
            return PrincipalChanged;
        }

        var identities = Snapshot(httpContext.User);
        if (identities.Count != _identities.Count)
        {
            return PrincipalChanged;
        }

        for (var i = 0; i < identities.Count; i++)
        {
            if (!ReferenceEquals(identities[i].Identity, _identities[i].Identity)
                || identities[i].NameClaimType != _identities[i].NameClaimType
                || identities[i].RoleClaimType != _identities[i].RoleClaimType
                || identities[i].Label != _identities[i].Label
                || !identities[i].Claims.SequenceEqual(_identities[i].Claims))
            {
                return PrincipalChanged;
            }
        }

        return null;
    }

    private static IReadOnlyList<IdentitySnapshot> Snapshot(ClaimsPrincipal principal) =>
        principal.Identities
            .Select(x =>
                new IdentitySnapshot(
                    x,
                    x.NameClaimType,
                    x.RoleClaimType,
                    x.Label,
                    x.Claims
                        .Select(y => (y.Type, y.Value, y.ValueType, y.Issuer))
                        .ToList()))
            .ToList();

    // Compared as a set of keys and values: the order a middleware rebuilds the dictionary in changes nothing.
    private static IReadOnlyList<KeyValuePair<string, object?>> RouteValuesOf(HttpContext httpContext) =>
        httpContext.Request.RouteValues
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool SameRouteValues(IReadOnlyList<KeyValuePair<string, object?>> current, IReadOnlyList<KeyValuePair<string, object?>> authorized)
    {
        if (current.Count != authorized.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            if (!string.Equals(current[i].Key, authorized[i].Key, StringComparison.OrdinalIgnoreCase)
                || !Equals(current[i].Value, authorized[i].Value))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record IdentitySnapshot(
        ClaimsIdentity Identity,
        string NameClaimType,
        string RoleClaimType,
        string? Label,
        IReadOnlyList<(string Type, string Value, string ValueType, string Issuer)> Claims);
}
