using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Beacon.Core.Mcp;

namespace Beacon.MCP.HostEndpoints;

/// <summary>Options for <see cref="HostEndpointToolsServiceCollectionExtensions.AddHostEndpointTools"/>.</summary>
public sealed class HostEndpointToolOptions
{
    /// <summary>
    /// The Beacon project the tools belong to. Only callers authorized for this project see or call them; when the
    /// project does not exist yet, no tool is listed (fail closed). Required.
    /// </summary>
    public string ProjectName { get; set; } = string.Empty;

    /// <summary>The largest response body Beacon accepts from an endpoint; past it the call fails. Default 1 MiB.</summary>
    public int MaxResponseBytes { get; set; } = 1_048_576;

    /// <summary>
    /// Up to this many tools, each is its own MCP tool <c>api_&lt;name&gt;</c>. Above it, the tools are reached through
    /// <c>search_api</c> and <c>call_api</c> so a large host does not flood the agent's tool list. Default 20.
    /// </summary>
    public int NamedToolLimit { get; set; } = 20;

    /// <summary>How long one dispatched request may run. Default 30 seconds.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Authentication schemes an exposed endpoint's authorization policy may name. Beacon dispatches in-process as the
    /// principal <c>IMcpHostPrincipalFactory</c> builds for the MCP caller and never runs the named scheme's handler,
    /// so a policy that demands a specific scheme (a step-up or MFA scheme, a partner API scheme) would be satisfied
    /// without that scheme ever authenticating. An exposed endpoint whose combined policy names any scheme not listed
    /// here fails startup. List a scheme only when the MCP caller's principal is an acceptable stand-in for it.
    /// Default empty (matching is case-sensitive, as ASP.NET Core scheme names are).
    /// </summary>
    public List<string> TrustedAuthenticationSchemes { get; set; } = [];

    /// <summary>
    /// Expose endpoints declared <c>ReadOnly = false</c> as write tools. Off by default: such an endpoint then fails
    /// startup. When on, a write tool carries <c>readOnlyHint = false</c> (so MCP clients ask the user before calling
    /// it), runs only for a mapped Entra <b>user</b> caller (a system caller is refused and never sees it), and is
    /// audited as <c>api_&lt;name&gt;:write</c>. The endpoint keeps its own validation and authorization; Beacon adds
    /// none. Default false.
    /// </summary>
    public bool AllowWriteTools { get; set; }

    /// <summary>
    /// Expose endpoints declared <c>ReadOnly = true</c> whose HTTP method is not GET or HEAD — typically a grid or search
    /// read that sends its filter as a POST body. On by default (as before); each such endpoint is named in a startup
    /// Warning. Set false to expose read-only tools on GET and HEAD only: the others are then not exposed (still warned).
    /// Default true.
    /// </summary>
    public bool AllowReadOnlyPost { get; set; } = true;

    /// <summary>
    /// The most endpoint tool calls in flight at once, across all callers. A call counts until its endpoint has really
    /// ended — also after <see cref="RequestTimeout"/> or the caller's cancellation, while an endpoint that ignores its
    /// <c>RequestAborted</c> token is still running. A call past the limit waits up to <see cref="QueueWait"/> for a
    /// slot, then is refused and audited. The defaults are meant not to affect ordinary agents; lower them to protect a
    /// small host. Default 64.
    /// </summary>
    public int MaxConcurrentCalls { get; set; } = 64;

    /// <summary>
    /// The most endpoint tool calls one MCP caller has in flight at once, counted as <see cref="MaxConcurrentCalls"/> is.
    /// Default 16.
    /// </summary>
    public int MaxConcurrentCallsPerCaller { get; set; } = 16;

    /// <summary>
    /// How long a call waits for a free slot (<see cref="MaxConcurrentCalls"/>, <see cref="MaxConcurrentCallsPerCaller"/>)
    /// before it is refused. Zero refuses at once. Default 5 seconds.
    /// </summary>
    public TimeSpan QueueWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Run the host's <c>IExceptionHandler</c>s around a dispatched call, as <c>UseExceptionHandler()</c> runs them around
    /// a real request — the host's own pipeline does not run for endpoint tools, only the middleware registered here
    /// (<see cref="UseMiddleware{TMiddleware}"/>, <see cref="Use"/>), which the handlers also wrap. An endpoint's deliberate refusal (an exception
    /// the host maps to a 403, 404 or 400 problem) then reaches the agent as that status and body instead of "failed with
    /// an unexpected error". An exception no handler takes still fails the call generically. Default true.
    /// </summary>
    public bool UseHostExceptionHandlers { get; set; } = true;

    /// <summary>
    /// The note each tool's description ends with, after the endpoint's summary. Unset, it is Beacon's
    /// (<see cref="HostEndpointToolNote.DefaultNote"/>): the method and route, run with the caller's host permissions, and
    /// for a write tool that it changes data and is to be called only when the user asked. Set it when the endpoints run
    /// with less than the caller's own permissions (a self-service API, say) or the host words it otherwise; returning
    /// null or an empty string ends the description at the summary. Default null.
    /// </summary>
    public Func<HostEndpointToolNote, string?>? DescriptionNote { get; set; }

    /// <summary>
    /// Give each tool an MCP <c>outputSchema</c>: the JSON schema of what a successful call returns, taken from the
    /// endpoint's declared 2xx response type (<c>ActionResult&lt;T&gt;</c>, <c>[ProducesResponseType]</c>,
    /// <c>.Produces&lt;T&gt;()</c>, a typed minimal API or handler result) and exported with the host's own JSON options,
    /// so property names and enums read as the endpoint writes them. A top-level array is described as
    /// <c>{ "items": [...] }</c>, the shape its structured content has. An endpoint that declares no type, or one that is
    /// neither an object nor an array, gets no schema. Off by default, because a client may refuse a result that does not
    /// match the schema: turn it on only when the declared types are what the endpoints really return — a 204, a
    /// <c>null</c> body or a property that is null despite a non-nullable declaration would then fail the call on a
    /// strict client. Schemas are sent with every tool listing, so they also cost the agent context. Default false.
    /// </summary>
    public bool DescribeResults { get; set; }

    private readonly Dictionary<string, Func<ClaimsPrincipal, string?>> _callerBindings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The arguments filled from the caller (<see cref="BindFromCaller(string, string)"/>), by name.</summary>
    internal IReadOnlyDictionary<string, Func<ClaimsPrincipal, string?>> CallerBindings => _callerBindings;

    /// <summary>
    /// Fills the endpoint argument named <paramref name="argument"/> (compared ignoring case) from the claim
    /// <paramref name="claimType"/> of the host principal the call runs as, instead of asking the agent for it. See
    /// <see cref="BindFromCaller(string, Func{ClaimsPrincipal, string})"/>.
    /// </summary>
    public HostEndpointToolOptions BindFromCaller(string argument, string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);

        return BindFromCaller(argument, x => x.FindFirst(claimType)?.Value);
    }

    /// <summary>
    /// Fills the endpoint argument named <paramref name="argument"/> (compared ignoring case) from the host principal the
    /// call runs as — the person's own id in the host, which an agent cannot know. On every tool that binds such a route,
    /// query, header or form value, or a top-level property of its JSON body, the argument is left out of the tool's
    /// input schema, and the call carries the caller's value. An agent that sends a bound name anyway — as an argument, a
    /// raw field or a body property in any casing — is refused on every tool. A principal without a value refuses the call,
    /// and a name no tool takes is warned at startup.
    /// </summary>
    public HostEndpointToolOptions BindFromCaller(string argument, Func<ClaimsPrincipal, string?> value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument);
        ArgumentNullException.ThrowIfNull(value);

        if (!_callerBindings.TryAdd(argument.Trim(), value))
        {
            throw new InvalidOperationException($"AddHostEndpointTools: '{argument}' is already bound from the caller.");
        }

        return this;
    }

    private readonly List<Action<IApplicationBuilder>> _middleware = [];

    /// <summary>The host middleware a dispatched call runs through, in registration order.</summary>
    internal IReadOnlyList<Action<IApplicationBuilder>> Middleware => _middleware;

    private readonly Dictionary<string, Func<HostEndpointRequestHeaderContext, string?>> _requestHeaders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The headers the host sets on every dispatched request (<see cref="AddRequestHeader"/>), by name.</summary>
    internal IReadOnlyDictionary<string, Func<HostEndpointRequestHeaderContext, string?>> RequestHeaders => _requestHeaders;

    /// <summary>
    /// Runs the host's own middleware <typeparamref name="TMiddleware"/> around every dispatched call, as
    /// <c>app.UseMiddleware&lt;TMiddleware&gt;()</c> runs it around a real request: a convention-based middleware is
    /// built once at startup (with <paramref name="args"/>), an <see cref="IMiddleware"/> is resolved from the call's
    /// scope. Middleware runs in registration order, AFTER Beacon authorized the call against the host principal and
    /// outside any <c>IHostEndpointDispatchMiddleware</c>, on the synthetic request: it carries nothing of the MCP
    /// request, and <c>Response.OnStarting</c> / <c>OnCompleted</c> callbacks do not fire on it. A middleware cannot
    /// change who the call runs as: the authentication and authorization middleware are refused here, and a call
    /// whose principal, claims, request services or endpoint differ when the endpoint is about to run is refused. A
    /// middleware that does not call <c>next</c> refuses the call; one that throws fails it.
    /// </summary>
    public HostEndpointToolOptions UseMiddleware<TMiddleware>(params object[] args)
    {
        var type = typeof(TMiddleware);
        if (typeof(AuthenticationMiddleware).IsAssignableFrom(type) || typeof(AuthorizationMiddleware).IsAssignableFrom(type))
        {
            throw new InvalidOperationException(
                $"AddHostEndpointTools: {type.Name} cannot run on a dispatched call. Beacon decides who the call runs as (IMcpHostPrincipalFactory) and authorizes it before any host middleware.");
        }

        _middleware.Add(x => x.UseMiddleware(type, args));

        return this;
    }

    /// <summary>
    /// Runs an inline middleware around every dispatched call, as <c>app.Use(...)</c> does; see
    /// <see cref="UseMiddleware{TMiddleware}"/> for the order and the limits. Beacon cannot inspect a delegate at
    /// startup, so here only the check right before the endpoint keeps the principal as authorized.
    /// </summary>
    public HostEndpointToolOptions Use(Func<HttpContext, RequestDelegate, Task> middleware)
    {
        ArgumentNullException.ThrowIfNull(middleware);

        _middleware.Add(x => x.Use(middleware));

        return this;
    }

    /// <summary>
    /// Sets the header <paramref name="name"/> on every dispatched request from <paramref name="value"/>, computed per
    /// call, before the authorization check — for what the host's middleware or filters read from a real request (an
    /// access reason, a tenant). Nothing of the MCP request is forwarded. A null value leaves the header out; a value
    /// with control characters, or a function that throws, fails the call before the endpoint runs. Credential,
    /// framing, forwarding (<c>Forwarded</c>, <c>X-Forwarded-*</c>) and method-override headers are refused here; the
    /// host's antiforgery header and a name an exposed tool takes as a header argument fail startup.
    /// </summary>
    public HostEndpointToolOptions AddRequestHeader(string name, Func<HostEndpointRequestHeaderContext, string?> value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        var header = name.Trim();
        if (header.Any(x => char.IsControl(x) || char.IsWhiteSpace(x) || x == ':'))
        {
            throw new InvalidOperationException("AddHostEndpointTools: a request header name cannot contain whitespace, control characters or ':'.");
        }

        if (HostEndpointToolDiscovery.IsForbiddenHeader(header))
        {
            throw new InvalidOperationException($"AddHostEndpointTools: the request header '{header}' cannot be set on a dispatched call.");
        }

        if (!_requestHeaders.TryAdd(header, value))
        {
            throw new InvalidOperationException($"AddHostEndpointTools: the request header '{header}' is already set.");
        }

        return this;
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ProjectName))
        {
            throw new InvalidOperationException("AddHostEndpointTools: ProjectName is required.");
        }

        if (MaxResponseBytes <= 0)
        {
            throw new InvalidOperationException("AddHostEndpointTools: MaxResponseBytes must be positive.");
        }

        if (NamedToolLimit < 0)
        {
            throw new InvalidOperationException("AddHostEndpointTools: NamedToolLimit must not be negative.");
        }

        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("AddHostEndpointTools: RequestTimeout must be positive.");
        }

        if (QueueWait < TimeSpan.Zero)
        {
            throw new InvalidOperationException("AddHostEndpointTools: QueueWait must not be negative.");
        }

        if (MaxConcurrentCalls < 1 || MaxConcurrentCallsPerCaller < 1)
        {
            throw new InvalidOperationException("AddHostEndpointTools: MaxConcurrentCalls and MaxConcurrentCallsPerCaller must be at least 1.");
        }
    }
}

/// <summary>What a dispatch header's value is computed from (<see cref="HostEndpointToolOptions.AddRequestHeader"/>).</summary>
/// <param name="Caller">The MCP caller, as Beacon mapped it.</param>
/// <param name="Principal">The host principal the call runs as (<c>IMcpHostPrincipalFactory</c>).</param>
/// <param name="Tool">The tool being called.</param>
public sealed record HostEndpointRequestHeaderContext(McpCaller Caller, ClaimsPrincipal Principal, HostEndpointToolNote Tool);

/// <summary>One exposed endpoint, as <see cref="HostEndpointToolOptions.DescriptionNote"/> sees it.</summary>
/// <param name="Name">The declared tool name, without the <c>api_</c> prefix.</param>
/// <param name="HttpMethod">The HTTP method the tool calls.</param>
/// <param name="Route">The endpoint's route pattern, starting with <c>/</c>.</param>
/// <param name="ReadOnly">False for a write tool.</param>
public sealed record HostEndpointToolNote(string Name, string HttpMethod, string Route, bool ReadOnly)
{
    /// <summary>Beacon's note, used unless <see cref="HostEndpointToolOptions.DescriptionNote"/> is set.</summary>
    public string DefaultNote => ReadOnly
        ? $"Read-only host endpoint {HttpMethod} {Route}, run with your host permissions."
        : $"Write host endpoint {HttpMethod} {Route}: it changes data in the host application, as you, with your host permissions. Call it only when the user asked for this change.";
}
