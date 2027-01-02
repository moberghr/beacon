using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;

namespace Beacon.MCP.Services;

/// <summary>
/// Records a refused MCP request in the security audit trail (§1.7) as <see cref="SecurityAuditActions.McpRequestRefused"/>,
/// for the route's policy (<see cref="McpRouteRefusalPolicyEvaluator"/>) and for <see cref="McpScopeMessageFilter"/> alike:
/// the caller, the reason as a code and the method as one of <see cref="AuditedMethods"/> or <c>other</c>. Both share one
/// <see cref="McpScopeRefusalAuditLimiter"/>.
/// </summary>
internal static class McpScopeRefusalAudit
{
    public const string NoExecuteScopeReason = "no_execute_scope";

    public const string BrowserSessionReason = "browser_session";

    public const string NotSignedInReason = "not_signed_in";

    public const string OtherMethod = "other";

    // The methods an event names, by the code it carries (a code holds no slash). The last three are refused by the route's
    // policy only: inside the MCP layer a tool call is a row of the MCP audit, and the handshake and ping pass.
    internal static readonly IReadOnlyDictionary<string, string> AuditedMethods = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [RequestMethods.ToolsList] = "tools_list",
        [RequestMethods.ResourcesList] = "resources_list",
        [RequestMethods.ResourcesTemplatesList] = "resources_templates_list",
        [RequestMethods.ResourcesRead] = "resources_read",
        [RequestMethods.ResourcesSubscribe] = "resources_subscribe",
        [RequestMethods.ResourcesUnsubscribe] = "resources_unsubscribe",
        [RequestMethods.PromptsList] = "prompts_list",
        [RequestMethods.PromptsGet] = "prompts_get",
        [RequestMethods.CompletionComplete] = "completion_complete",
        [RequestMethods.LoggingSetLevel] = "logging_set_level",

        // The discovery request of a client on the stateless protocol revision.
        [RequestMethods.ServerDiscover] = "server_discover",
        [RequestMethods.ToolsCall] = "tools_call",
        [RequestMethods.Initialize] = "initialize",
        [RequestMethods.Ping] = "ping"
    };

    internal static string MethodCode(string? method)
    {
        return AuditedMethods.GetValueOrDefault(method ?? string.Empty, OtherMethod);
    }

    internal static string ReasonCode(string refusal)
    {
        return refusal switch
        {
            McpScopeCallToolFilter.MissingScopeMessage => NoExecuteScopeReason,
            McpScopeCallToolFilter.SessionMessage => BrowserSessionReason,
            _ => NotSignedInReason
        };
    }

    /// <summary>
    /// One event per caller, reason and method code in the limiter's window. Nothing here changes the refusal, and it is
    /// delayed by no more than the recorder's own bounded write. Written with <see cref="CancellationToken.None"/>: a client
    /// that disconnects right after the refusal must not take its event with it.
    /// </summary>
    public static async Task RecordAsync(IServiceProvider? services, ClaimsPrincipal? user, string? method, string refusal, ILogger? logger)
    {
        try
        {
            var limiter = services?.GetService<McpScopeRefusalAuditLimiter>();
            var recorder = services?.GetService<ISecurityAuditRecorder>();
            if (limiter == null || recorder == null)
            {
                return;
            }

            var signedIn = user?.Identity?.IsAuthenticated == true;
            var reason = ReasonCode(refusal);
            var methodCode = MethodCode(method);
            if (!limiter.TryAcquire(signedIn ? CallerKey(user!) : "anonymous", reason, methodCode))
            {
                return;
            }

            var entry = new SecurityAuditEntry(SecurityAuditActions.McpRequestRefused)
                .Ending(SecurityAuditOutcomes.Refused)
                .With(new SecurityAuditDetails()
                    .AddCode("reason", reason)
                    .AddCode("method", methodCode));

            // A signed-in caller is the request's caller, as the recorder reads it; anyone else is nobody.
            await recorder.RecordAsync(signedIn ? entry : entry.By(SecurityAuditActor.Anonymous), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger?.LogWarning("MCP request refusal not recorded in the security audit trail: {Failure}", FailureCodes.Describe(ex));
        }
    }

    // Who the limiter counts a refusal against; held in memory only, never logged or stored.
    private static string CallerKey(ClaimsPrincipal user)
    {
        var apiKeyId = user.FindFirst(McpCallerClaimTypes.ApiKeyId)?.Value;
        if (!string.IsNullOrEmpty(apiKeyId))
        {
            return "key:" + apiKeyId;
        }

        var callerHash = user.FindFirst(McpCallerClaimTypes.CallerHash)?.Value;
        if (!string.IsNullOrEmpty(callerHash))
        {
            return "caller:" + callerHash;
        }

        return "user:" + (user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty);
    }
}
