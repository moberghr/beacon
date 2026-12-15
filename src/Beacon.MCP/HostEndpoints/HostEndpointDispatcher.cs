using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.HostEndpoints;
using Beacon.Core.Mcp;

namespace Beacon.MCP.HostEndpoints;

internal enum HostEndpointDispatchOutcome
{
    Completed,
    Forbidden,

    /// <summary>A host dispatch middleware did not call <c>next</c>.</summary>
    Refused,
    TimedOut,
    ResponseTooLarge,
    Failed
}

internal sealed record HostEndpointDispatchResult(
    HostEndpointDispatchOutcome Outcome,
    int StatusCode,
    string? ContentType,
    byte[] Body)
{
    public static HostEndpointDispatchResult Of(HostEndpointDispatchOutcome outcome) => new(outcome, 0, null, []);
}

/// <summary>
/// Runs one host endpoint in-process as the host principal. The request is synthetic: a fresh DI scope, a new
/// <see cref="DefaultHttpContext"/> that carries nothing of the MCP request (no Authorization header, no cookies, no
/// connection info), the endpoint and route values set as routing would, the endpoint's authorization metadata (or
/// the host's fallback policy) evaluated against the host principal BEFORE the endpoint runs, antiforgery tokens
/// minted server-side for that principal, the middleware the host registered for dispatched calls
/// (<see cref="HostEndpointMiddlewarePipeline"/>, then the <see cref="IHostEndpointDispatchMiddleware"/> chain), a capped
/// response buffer and a timeout. The call's <see cref="HostEndpointCallLimiter"/> slot is freed with the scope, when
/// the endpoint has ended. The endpoint's <see cref="Endpoint.RequestDelegate"/> then runs its own model binding and
/// filter pipeline. The host's own request pipeline does not run: only what the host registered for dispatch, after
/// the authorization check, and never as another principal than the one authorized.
/// </summary>
internal sealed class HostEndpointDispatcher(
    IServiceProvider services,
    IServiceScopeFactory scopeFactory,
    HostEndpointToolOptions options,
    ILogger<HostEndpointDispatcher> logger)
{
    // A failed build is cached: every later call fails the same way, never a call without the host's middleware.
    private readonly Lazy<RequestDelegate?> _hostPipeline = new(
        () => HostEndpointMiddlewarePipeline.Build(services, options, services.GetRequiredService<HostEndpointToolRegistry>().Tools),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Builds the host middleware pipeline now, so a registration that cannot work fails startup.</summary>
    public void EnsureHostPipelineBuilt() => _ = _hostPipeline.Value;

    public const string SyntheticHost = "localhost";

    private const string JsonContentType = "application/json; charset=utf-8";
    private const string FormContentType = "application/x-www-form-urlencoded";

    public async Task<HostEndpointDispatchResult> DispatchAsync(
        HostEndpointToolDescriptor tool,
        HostEndpointRequestParts parts,
        ClaimsPrincipal principal,
        McpCaller caller,
        IDisposable slot,
        CancellationToken cancellationToken)
    {
        // Captured before SuppressFlow: Activity.Current is itself AsyncLocal-backed, so it reads back null from
        // inside the suppressed-flow Task.Run below — the MCP SDK's tools/call activity has to be read here, on the
        // still-flowing caller side, and carried in explicitly (§ trace continuity).
        var traceId = Activity.Current?.Id;

        // A fresh execution context: IHttpContextAccessor is AsyncLocal-backed and clears the CURRENT holder when it
        // is reassigned, so pointing it at the synthetic request inside the MCP request's flow would wipe the MCP
        // request's HttpContext (and with it the caller the audit row records). Host code that reads the accessor
        // sees the synthetic request, as it would for a real one.
        Task<HostEndpointDispatchResult> dispatch;
        using (ExecutionContext.SuppressFlow())
        {
            dispatch = Task.Run(() => DispatchIsolatedAsync(tool, parts, principal, caller, slot, traceId, cancellationToken), CancellationToken.None);
        }

        return await dispatch;
    }

    private async Task<HostEndpointDispatchResult> DispatchIsolatedAsync(
        HostEndpointToolDescriptor tool,
        HostEndpointRequestParts parts,
        ClaimsPrincipal principal,
        McpCaller caller,
        IDisposable slot,
        string? traceId,
        CancellationToken cancellationToken)
    {
        AsyncServiceScope? scope = null;
        CancellationTokenSource? timeout = null;
        CancellationTokenSource? linked = null;
        CappedResponseStream? responseBody = null;
        IHttpContextAccessor? accessor = null;
        Task? invocation = null;

        try
        {
            var hostPipeline = _hostPipeline.Value;
            scope = scopeFactory.CreateAsyncScope();
            timeout = new CancellationTokenSource(options.RequestTimeout);
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            responseBody = new CappedResponseStream(options.MaxResponseBytes);
            accessor = scope.Value.ServiceProvider.GetService<IHttpContextAccessor>();

            var httpContext = CreateHttpContext(tool, parts, principal, caller, options, scope.Value.ServiceProvider, responseBody, traceId, linked.Token);
            if (accessor != null)
            {
                accessor.HttpContext = httpContext;
            }

            if (!await AuthorizeAsync(tool.Endpoint, httpContext, principal, scope.Value.ServiceProvider))
            {
                return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.Forbidden);
            }

            await ValidateMinimalApiAntiforgeryAsync(tool.Endpoint, httpContext, scope.Value.ServiceProvider);

            // The host's dispatch middleware, chained in registration order around the endpoint, so ambient state
            // one sets before `await next()` (Thread.CurrentPrincipal) is visible to the endpoint's filters.
            var endpointInvoked = false;
            Func<Task> pipeline = () =>
            {
                endpointInvoked = true;

                return tool.Endpoint.RequestDelegate!(httpContext);
            };

            var middlewares = scope.Value.ServiceProvider.GetServices<IHostEndpointDispatchMiddleware>().ToList();
            for (var i = middlewares.Count - 1; i >= 0; i--)
            {
                var middleware = middlewares[i];
                var next = pipeline;
                pipeline = () => middleware.InvokeAsync(httpContext, caller, next, linked.Token);
            }

            // The host's own middleware, outside the dispatch middlewares. Its terminal runs them and the endpoint
            // only while the request is still the one authorized above.
            HostEndpointPipelineCall? hostCall = null;
            if (hostPipeline != null)
            {
                hostCall = new HostEndpointPipelineCall(httpContext, tool.Endpoint, pipeline);
                httpContext.Features.Set(hostCall);
                pipeline = () => hostPipeline(httpContext);
            }

            // Outermost, where the host's UseExceptionHandler() would sit around its own pipeline.
            var exceptionHandled = false;
            if (options.UseHostExceptionHandlers)
            {
                var guarded = pipeline;
                pipeline = () => HandleWithHostExceptionHandlersAsync(httpContext, responseBody, guarded, scope.Value.ServiceProvider, () => exceptionHandled = true, linked.Token);
            }

            invocation = pipeline();
            await invocation.WaitAsync(linked.Token);

            if (hostCall?.EnteredAgain == true)
            {
                logger.LogWarning("Host endpoint tool {Tool}: a host middleware called next more than once; the endpoint ran once", tool.ToolName);
            }

            if (hostCall?.Refusal != null)
            {
                logger.LogWarning("Host endpoint tool {Tool} refused: a host middleware changed the authorized request ({Reason})", tool.ToolName, hostCall.Refusal);

                return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.Refused);
            }

            if (!endpointInvoked)
            {
                if (exceptionHandled)
                {
                    // A middleware threw before the endpoint ran and a host exception handler answered: that is a
                    // failure, not a refusal, and the handler's response is not the endpoint's.
                    logger.LogWarning("Host endpoint tool {Tool} failed in a host middleware before its endpoint ran", tool.ToolName);

                    return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.Failed);
                }

                return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.Refused);
            }

            await httpContext.Response.CompleteAsync();

            if (responseBody.Exceeded)
            {
                return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.ResponseTooLarge);
            }

            return new HostEndpointDispatchResult(
                HostEndpointDispatchOutcome.Completed,
                httpContext.Response.StatusCode,
                httpContext.Response.ContentType,
                responseBody.ToArray());
        }
        catch (Exception) when (responseBody?.Exceeded == true)
        {
            return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.ResponseTooLarge);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeout?.IsCancellationRequested == true)
        {
            return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.TimedOut);
        }
        catch (Exception ex)
        {
            // §1.11 — the exception can quote arguments or row data; the type is enough to find it in the host's logs.
            logger.LogWarning("Host endpoint tool {Tool} failed with {ExceptionType}", tool.ToolName, ex.GetType().Name);

            return HostEndpointDispatchResult.Of(HostEndpointDispatchOutcome.Failed);
        }
        finally
        {
            if (invocation is { IsCompleted: false })
            {
                // The endpoint ignored its RequestAborted token: keep its scope, and its call slot, until it finishes.
                _ = invocation.ContinueWith(
                    _ => CleanupAsync(scope, accessor, timeout, linked, slot),
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default).Unwrap();
            }
            else
            {
                await CleanupAsync(scope, accessor, timeout, linked, slot);
            }
        }
    }

    /// <summary>
    /// What <c>UseExceptionHandler()</c> does, for a dispatched call that runs no host middleware: an exception the
    /// endpoint (or a host dispatch middleware) throws goes through the host's <see cref="IExceptionHandler"/>s in
    /// registration order, with the response cleared and <see cref="IExceptionHandlerFeature"/> set, and the first that
    /// handles it writes the response the tool result carries — the 403, 404 or 400 problem a browser would get. A
    /// cancelled call, a response past the size cap, and an exception no handler takes propagate as before.
    /// </summary>
    private static async Task HandleWithHostExceptionHandlersAsync(
        HttpContext httpContext,
        CappedResponseStream responseBody,
        Func<Task> next,
        IServiceProvider services,
        Action onHandled,
        CancellationToken cancellationToken)
    {
        try
        {
            await next();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (!responseBody.Exceeded && !httpContext.Response.HasStarted)
        {
            var handlers = services.GetServices<IExceptionHandler>().ToList();
            if (handlers.Count == 0)
            {
                throw;
            }

            // As ExceptionHandlerMiddleware does: a handler that takes the exception but writes no status still answers 500.
            httpContext.Response.Clear();
            responseBody.Discard();
            httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
            var feature = new ExceptionHandlerFeature
            {
                Error = exception,
                Path = httpContext.Request.Path,
                Endpoint = httpContext.GetEndpoint(),
                RouteValues = httpContext.Request.RouteValues
            };
            httpContext.Features.Set<IExceptionHandlerFeature>(feature);
            httpContext.Features.Set<IExceptionHandlerPathFeature>(feature);

            foreach (var handler in handlers)
            {
                if (await handler.TryHandleAsync(httpContext, exception, cancellationToken))
                {
                    onHandled();

                    return;
                }
            }

            throw;
        }
    }

    private async Task CleanupAsync(
        AsyncServiceScope? scope,
        IHttpContextAccessor? accessor,
        CancellationTokenSource? timeout,
        CancellationTokenSource? linked,
        IDisposable slot)
    {
        try
        {
            if (accessor != null)
            {
                accessor.HttpContext = null;
            }

            linked?.Dispose();
            timeout?.Dispose();
            if (scope != null)
            {
                await scope.Value.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            // A host service whose Dispose throws must not replace a completed call's result (§1.11: type only).
            logger.LogWarning("Host endpoint dispatch cleanup failed with {ExceptionType}", ex.GetType().Name);
        }
        finally
        {
            slot.Dispose();
        }
    }

    private static HttpContext CreateHttpContext(
        HostEndpointToolDescriptor tool,
        HostEndpointRequestParts parts,
        ClaimsPrincipal principal,
        McpCaller caller,
        HostEndpointToolOptions options,
        IServiceProvider services,
        Stream responseBody,
        string? traceId,
        CancellationToken requestAborted)
    {
        var httpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = principal,
            // Joins host-side logging to the MCP trace: traceId is the MCP SDK's tools/call activity id, captured by
            // the caller BEFORE ExecutionContext.SuppressFlow (Activity.Current is itself AsyncLocal-backed, so it
            // reads back null from inside the suppressed-flow dispatch task). Falls back to a synthetic id when no
            // activity was current.
            TraceIdentifier = traceId ?? "beacon-mcp-" + Guid.NewGuid().ToString("N"),
            RequestAborted = requestAborted
        };

        var request = httpContext.Request;
        request.Protocol = "HTTP/1.1";
        request.Method = tool.HttpMethod;
        request.Scheme = "https";
        request.Host = new HostString(SyntheticHost);
        request.Path = parts.Path;
        request.QueryString = parts.QueryString;
        request.Headers.Accept = "application/json, text/plain;q=0.9, */*;q=0.1";

        // What a browser grid sends; lets host code that distinguishes AJAX reads (JSON, 401 instead of a login redirect) do so.
        request.Headers["X-Requested-With"] = "XMLHttpRequest";

        foreach (var header in parts.Headers)
        {
            request.Headers.Append(header.Key, header.Value);
        }

        if (options.RequestHeaders.Count > 0)
        {
            // The host's own headers, computed for this call; nothing of the MCP request is forwarded.
            var headerContext = new HostEndpointRequestHeaderContext(
                caller,
                principal,
                new HostEndpointToolNote(tool.Name, tool.HttpMethod, tool.RouteTemplate, tool.ReadOnly));
            foreach (var header in options.RequestHeaders)
            {
                var value = header.Value(headerContext);
                if (value == null)
                {
                    continue;
                }

                if (value.Any(char.IsControl))
                {
                    throw new InvalidOperationException("A dispatch request header value contains a control character.");
                }

                request.Headers[header.Key] = value;
            }
        }

        var formFields = parts.FormFields.ToList();
        var tokens = MintAntiforgeryTokens(tool, principal, services);
        if (tokens != null)
        {
            var cookieName = services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name;
            request.Headers.Cookie = $"{cookieName}={tokens.CookieToken}";

            if (tokens.HeaderName != null)
            {
                request.Headers[tokens.HeaderName] = tokens.RequestToken;
            }
            else
            {
                formFields.Add(new KeyValuePair<string, string>(tokens.FormFieldName, tokens.RequestToken ?? string.Empty));
            }
        }

        byte[] body = [];
        if (parts.JsonBody != null)
        {
            body = Encoding.UTF8.GetBytes(parts.JsonBody);
            request.ContentType = JsonContentType;
        }
        else if (formFields.Count > 0 || HostEndpointToolDescriptor.HasBody(tool.HttpMethod))
        {
            body = Encoding.UTF8.GetBytes(HostEndpointRequestBuilder.EncodeForm(formFields));
            request.ContentType = FormContentType;
        }

        request.Body = new MemoryStream(body, writable: false);
        request.ContentLength = body.Length;
        httpContext.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestBodyDetectionFeature(body.Length > 0));

        request.RouteValues = new RouteValueDictionary(parts.RouteValues);
        httpContext.SetEndpoint(tool.Endpoint);
        httpContext.Response.Body = responseBody;

        return httpContext;
    }

    /// <summary>
    /// A server-minted antiforgery token pair for the host principal, so the host's own validation
    /// (<c>[ValidateAntiForgeryToken]</c>, <c>AutoValidateAntiforgeryToken</c>, minimal API form endpoints) runs and
    /// passes for this in-process request. CSRF cannot apply to it: it never came from a browser. Real requests are
    /// untouched — nothing is exempted, and the tokens never leave the process.
    /// </summary>
    private static AntiforgeryTokenSet? MintAntiforgeryTokens(HostEndpointToolDescriptor tool, ClaimsPrincipal principal, IServiceProvider services)
    {
        if (!HostEndpointToolDescriptor.HasBody(tool.HttpMethod))
        {
            return null;
        }

        var antiforgery = services.GetService<IAntiforgery>();
        if (antiforgery == null)
        {
            return null;
        }

        var tokenContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = principal
        };
        tokenContext.Request.Scheme = "https";
        tokenContext.Request.Host = new HostString(SyntheticHost);

        return antiforgery.GetTokens(tokenContext);
    }

    /// <summary>
    /// What <c>UseAntiforgery()</c> does for a minimal API endpoint that requires validation: validate, and record
    /// the verdict in <see cref="IAntiforgeryValidationFeature"/> for the endpoint's form binding to honour.
    /// </summary>
    private static async Task ValidateMinimalApiAntiforgeryAsync(Endpoint endpoint, HttpContext httpContext, IServiceProvider services)
    {
        if (endpoint.Metadata.GetMetadata<IAntiforgeryMetadata>() is not { RequiresValidation: true }
            || !HostEndpointToolDescriptor.HasBody(httpContext.Request.Method))
        {
            return;
        }

        var antiforgery = services.GetService<IAntiforgery>();
        if (antiforgery == null)
        {
            return;
        }

        var valid = await antiforgery.IsRequestValidAsync(httpContext);
        httpContext.Features.Set<IAntiforgeryValidationFeature>(new AntiforgeryValidationResult(valid));
    }

    /// <summary>
    /// Evaluates the endpoint's authorization exactly as <c>AuthorizationMiddleware</c> would, but against the host
    /// principal and without re-authenticating through the host's schemes (the synthetic request carries no cookie).
    /// No authorization metadata means the host's fallback policy; no fallback policy either means refused.
    /// </summary>
    internal static async Task<bool> AuthorizeAsync(Endpoint endpoint, HttpContext httpContext, ClaimsPrincipal principal, IServiceProvider services)
    {
        var metadata = endpoint.Metadata;
        if (metadata.GetMetadata<IAllowAnonymous>() != null)
        {
            return true;
        }

        var policyProvider = services.GetService<IAuthorizationPolicyProvider>();
        var policyEvaluator = services.GetService<IPolicyEvaluator>();
        if (policyProvider == null || policyEvaluator == null)
        {
            return false;
        }

        var policy = await CombinedPolicyAsync(metadata, policyProvider);
        if (policy == null)
        {
            return false;
        }

        var ticket = new AuthenticationTicket(principal, principal.Identity?.AuthenticationType ?? "BeaconMcp");
        var result = await policyEvaluator.AuthorizeAsync(policy, AuthenticateResult.Success(ticket), httpContext, httpContext);

        return result.Succeeded;
    }

    /// <summary>
    /// The policy <see cref="AuthorizeAsync"/> evaluates for a non-anonymous endpoint: its <c>[Authorize]</c>, policy and
    /// requirement metadata combined, else the host's fallback policy; null when there is neither.
    /// </summary>
    internal static async Task<AuthorizationPolicy?> CombinedPolicyAsync(EndpointMetadataCollection metadata, IAuthorizationPolicyProvider policyProvider)
    {
        var policy = await AuthorizationPolicy.CombineAsync(
            policyProvider,
            metadata.GetOrderedMetadata<IAuthorizeData>(),
            metadata.GetOrderedMetadata<AuthorizationPolicy>());

        var requirementData = metadata.GetOrderedMetadata<IAuthorizationRequirementData>();
        if (requirementData.Count > 0)
        {
            var builder = new AuthorizationPolicyBuilder();
            if (policy != null)
            {
                builder.Combine(policy);
            }

            foreach (var data in requirementData)
            {
                builder.AddRequirements(data.GetRequirements().ToArray());
            }

            policy = builder.Build();
        }

        return policy ?? await policyProvider.GetFallbackPolicyAsync();
    }

    private sealed class RequestBodyDetectionFeature(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody { get; } = canHaveBody;
    }

    private sealed class AntiforgeryValidationResult(bool isValid) : IAntiforgeryValidationFeature
    {
        public bool IsValid { get; } = isValid;

        public Exception? Error => isValid ? null : new AntiforgeryValidationException("The antiforgery token minted for the Beacon tool call did not validate.");
    }
}

internal sealed class HostEndpointResponseTooLargeException() : IOException("The host endpoint response exceeded the configured size cap.");

/// <summary>A write-only response buffer that fails the write that would take it past the cap.</summary>
internal sealed class CappedResponseStream(int maxBytes) : Stream
{
    private readonly MemoryStream _buffer = new();

    public bool Exceeded { get; private set; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => _buffer.Length;

    public override long Position
    {
        get => _buffer.Length;
        set => throw new NotSupportedException();
    }

    public byte[] ToArray() => _buffer.ToArray();

    /// <summary>Drops what was written so far, as clearing a response that has not started does.</summary>
    public void Discard() => _buffer.SetLength(0);

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_buffer.Length + buffer.Length > maxBytes)
        {
            Exceeded = true;
            throw new HostEndpointResponseTooLargeException();
        }

        _buffer.Write(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer.AsSpan(offset, count));

        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);

        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
