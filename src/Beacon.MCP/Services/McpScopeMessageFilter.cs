using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Beacon.Core.Helpers;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;

namespace Beacon.MCP.Services;

/// <summary>
/// Scope enforcement for every MCP request (§1.4), as an incoming message filter so it covers all of them —
/// <c>tools/list</c>, resources, prompts, completions and whatever a host or a later SDK adds. A caller
/// <see cref="McpScopeCallToolFilter.Refusal"/> refuses (a scoped caller without the Execute scope, a browser session, or
/// an unauthenticated caller) gets a JSON-RPC error for every request except three: <c>initialize</c> and
/// <c>ping</c>, which carry no Beacon data, and <c>tools/call</c>, which <see cref="McpScopeCallToolFilter"/> refuses
/// and audits with a tool error. Notifications and responses pass; without a request a refused caller gets nothing.
/// <para>
/// A request refused here is recorded in the security audit trail (§1.7) as
/// <see cref="SecurityAuditActions.McpRequestRefused"/>: the caller, the reason as a code and the method as one of
/// <see cref="AuditedMethods"/> or <c>other</c> — the method is the caller's text and never reaches the trail. How often
/// is bounded by <see cref="McpScopeRefusalAuditLimiter"/>. The refusal never depends on its record.
/// </para>
/// </summary>
internal static class McpScopeMessageFilter
{
    private static readonly HashSet<string> PassThroughMethods = new(StringComparer.Ordinal)
    {
        RequestMethods.Initialize,
        RequestMethods.Ping,
        RequestMethods.ToolsCall
    };

    public const string NoExecuteScopeReason = "no_execute_scope";

    public const string BrowserSessionReason = "browser_session";

    public const string NotSignedInReason = "not_signed_in";

    public const string OtherMethod = "other";

    // The methods an event names, by the code it carries (a code holds no slash).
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
        ["server/discover"] = "server_discover"
    };

    public static McpMessageFilter Create()
    {
        return next => async (context, cancellationToken) =>
        {
            if (context.JsonRpcMessage is not JsonRpcRequest request || PassThroughMethods.Contains(request.Method))
            {
                await next(context, cancellationToken);
                return;
            }

            var refusal = McpScopeCallToolFilter.Refusal(context.User);
            if (refusal == null)
            {
                await next(context, cancellationToken);
                return;
            }

            // Identifiers only (§1.11): the method is caller-chosen, so it is bounded; the key id is an id.
            var logger = context.Services?
                .GetService<ILoggerFactory>()?
                .CreateLogger(typeof(McpScopeMessageFilter));
            logger?.LogWarning(
                "MCP request refused: {Reason} Method={Method} ApiKeyId={ApiKeyId}",
                refusal,
                BoundedMethod(request.Method),
                context.User?.FindFirst(McpCallerClaimTypes.ApiKeyId)?.Value);

            await AuditRefusalAsync(context, request.Method, refusal, logger);

            throw new McpProtocolException(refusal, McpErrorCode.InvalidRequest);
        };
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

    // One event per caller, reason and method code in the limiter's window; nothing here changes the refusal, and it
    // is delayed by no more than the recorder's own bounded write. Written with CancellationToken.None: a client that disconnects right after the
    // refusal must not take its event with it.
    private static async Task AuditRefusalAsync(MessageContext context, string method, string refusal, ILogger? logger)
    {
        try
        {
            var limiter = context.Services?.GetService<McpScopeRefusalAuditLimiter>();
            var recorder = context.Services?.GetService<ISecurityAuditRecorder>();
            if (limiter == null || recorder == null)
            {
                return;
            }

            var user = context.User;
            var signedIn = user?.Identity?.IsAuthenticated == true;
            var reason = ReasonCode(refusal);
            var methodCode = AuditedMethods.GetValueOrDefault(method, OtherMethod);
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

    private static string BoundedMethod(string method)
    {
        var isBounded = method.Length is > 0 and <= 64
            && method.All(x => char.IsAsciiLetterOrDigit(x) || x is '/' or '_' or '.' or '-' or ':');

        return isBounded ? method : McpAuditService.InvalidToolName;
    }
}
