using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;

namespace Beacon.MCP.Services;

/// <summary>
/// Records what the policy of the <c>/beacon/mcp</c> route refuses (§1.7): the 403 is answered before the MCP layer runs, so
/// neither <see cref="McpScopeMessageFilter"/> nor the MCP audit sees the request, a tool call included. The decision is the
/// inner evaluator's and is handed on unchanged.
/// <para>
/// Only a 403 whose reason <see cref="McpScopeCallToolFilter.Refusal"/> can name is recorded. A 401 is not: it asks for a
/// credential and is the first step of every client that signs in. Nor is a refusal by a policy the host added to the route,
/// whose reason is not Beacon's to state.
/// </para>
/// <para>
/// A policy evaluator rather than an <see cref="IAuthorizationMiddlewareResultHandler"/>: a host may register its own
/// result handler, and Beacon's REST API wraps one that answers some requests itself, so what such a handler sees depends on
/// the order of registration.
/// </para>
/// </summary>
internal sealed class McpRouteRefusalPolicyEvaluator(IPolicyEvaluator inner) : IPolicyEvaluator
{
    /// <summary>How long a refusal waits for the start of a slow body before its event names the method <c>other</c>.</summary>
    internal static readonly TimeSpan BodyTimeout = TimeSpan.FromSeconds(2);

    public Task<AuthenticateResult> AuthenticateAsync(AuthorizationPolicy policy, HttpContext context)
    {
        return inner.AuthenticateAsync(policy, context);
    }

    public async Task<PolicyAuthorizationResult> AuthorizeAsync(
        AuthorizationPolicy policy,
        AuthenticateResult authenticationResult,
        HttpContext context,
        object? resource)
    {
        var result = await inner.AuthorizeAsync(policy, authenticationResult, context, resource);
        if (result.Forbidden
            && context.GetEndpoint() != null
            && context.Request.Path.StartsWithSegments(McpDiscoveryPaths.McpPath, StringComparison.OrdinalIgnoreCase)
            && McpScopeCallToolFilter.Refusal(context.User) is { } refusal)
        {
            await RecordAsync(context, refusal);
        }

        return result;
    }

    /// <summary>Puts this evaluator around the one registered so far (the framework's, or the host's).</summary>
    public static void AddTo(IServiceCollection services)
    {
        var current = services.LastOrDefault(x => x.ServiceType == typeof(IPolicyEvaluator) && !x.IsKeyedService);
        services.Replace(ServiceDescriptor.Describe(
            typeof(IPolicyEvaluator),
            x => new McpRouteRefusalPolicyEvaluator(Create(current, x)),
            current?.Lifetime ?? ServiceLifetime.Transient));
    }

    private static IPolicyEvaluator Create(ServiceDescriptor? descriptor, IServiceProvider services)
    {
        if (descriptor?.ImplementationInstance is IPolicyEvaluator instance)
        {
            return instance;
        }

        if (descriptor?.ImplementationFactory != null)
        {
            return (IPolicyEvaluator)descriptor.ImplementationFactory(services);
        }

        return (IPolicyEvaluator)ActivatorUtilities.CreateInstance(services, descriptor?.ImplementationType ?? typeof(PolicyEvaluator));
    }

    private static async Task RecordAsync(HttpContext context, string refusal)
    {
        var logger = context.RequestServices
            .GetService<ILoggerFactory>()?
            .CreateLogger(typeof(McpRouteRefusalPolicyEvaluator));
        var method = await MethodAsync(context, logger);

        // Identifiers and codes only (§1.11).
        logger?.LogWarning(
            "MCP request refused by the route policy: {Reason} Method={Method} ApiKeyId={ApiKeyId}",
            refusal,
            McpScopeRefusalAudit.MethodCode(method),
            context.User.FindFirst(McpCallerClaimTypes.ApiKeyId)?.Value);

        await McpScopeRefusalAudit.RecordAsync(context.RequestServices, context.User, method, refusal, logger);
    }

    // Null when the request names no method (a GET or DELETE of the transport) or its body cannot be read in time: the
    // refusal is recorded all the same, and answered as it would have been.
    private static async Task<string?> MethodAsync(HttpContext context, ILogger? logger)
    {
        if (!HttpMethods.IsPost(context.Request.Method))
        {
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(BodyTimeout);

            return (await McpRequestMethodPeek.ReadAsync(context.Request, timeout.Token)).Method;
        }
        catch (Exception ex)
        {
            logger?.LogDebug("The method of a refused MCP request could not be read: {Failure}", FailureCodes.Describe(ex));

            return null;
        }
    }
}
