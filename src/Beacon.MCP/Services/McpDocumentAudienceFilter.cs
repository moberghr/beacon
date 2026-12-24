using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Beacon.Core.HostDocs;
using Beacon.Core.Mcp;

namespace Beacon.MCP.Services;

/// <summary>
/// What a caller served imported documents only (a highest document audience narrower than the project) may use of MCP
/// (§1.18): the three tools that serve documents, each of which filters by the caller's audience. They are told by
/// <see cref="ServesImportedDocumentsAttribute"/> on Beacon's own tool methods, never by name: a saved-query tool, a host endpoint tool, a host's own tool (also one named <c>search</c>) and any tool added later is neither listed nor
/// callable, whatever serves it. A refused call reaches no tool and is audited.
/// </summary>
internal static class McpDocumentAudienceFilter
{
    public const string RefusalMessage =
        "Permission denied: this credential is served imported documents only. Use search, get_documentation or get_context.";

    /// <summary>Whether <paramref name="user"/>, or the request's caller as the tools resolve it, is served documents only.</summary>
    internal static bool IsDocumentsOnly(ClaimsPrincipal? user, IServiceProvider? services)
    {
        return DocumentAudienceResolver.HighestOf(user).DocumentsOnly
            || services?.GetService<IDocumentAudienceResolver>()?.Highest.DocumentsOnly == true;
    }

    // The tool a call reaches, not its name. One a list/call handler serves matches no primitive.
    private static bool ServesDocuments(McpServerTool? tool)
    {
        return tool?.Metadata.OfType<ServesImportedDocumentsAttribute>().Any() == true;
    }

    // The tools filter by what IDocumentAudienceResolver answers, so it may not be wider than the credential of this call.
    private static bool ToolsServeNoMoreThan(ClaimsPrincipal? user, IServiceProvider? services)
    {
        return services?.GetService<IDocumentAudienceResolver>() is not { } audience
            || DocumentAudienceResolver.ServesNoMoreThan(audience, user);
    }

    public static McpRequestFilter<ListToolsRequestParams, ListToolsResult> CreateListToolsFilter()
    {
        return next => async (request, cancellationToken) =>
        {
            var result = await next(request, cancellationToken);
            if (IsDocumentsOnly(request.User, request.Services))
            {
                // The names of the server's own collection, which is listed first and answers a call before any handler: a
                // tool a handler lists under one of these names is dropped.
                var documentTools = (request.Server.ServerOptions.ToolCollection?.AsEnumerable() ?? [])
                    .Where(ServesDocuments)
                    .Select(x => x.ProtocolTool.Name)
                    .ToHashSet(StringComparer.Ordinal);
                result.Tools = (result.Tools ?? [])
                    .Where(x => documentTools.Contains(x.Name))
                    .DistinctBy(x => x.Name, StringComparer.Ordinal)
                    .ToList();
            }

            return result;
        };
    }

    public static McpRequestFilter<CallToolRequestParams, CallToolResult> CreateCallToolFilter()
    {
        return next => async (request, cancellationToken) =>
        {
            var tool = request.Params?.Name;
            if (!IsDocumentsOnly(request.User, request.Services)
                || (ServesDocuments(request.MatchedPrimitive as McpServerTool) && ToolsServeNoMoreThan(request.User, request.Services)))
            {
                return await next(request, cancellationToken);
            }

            // Identifiers only (§1.11): the tool name is bounded, the key id is an id.
            request.Services?
                .GetService<ILoggerFactory>()?
                .CreateLogger(typeof(McpDocumentAudienceFilter))
                .LogWarning(
                    "MCP tool call refused: the caller is served documents only. Tool={Tool} ApiKeyId={ApiKeyId}",
                    McpAuditService.BoundedToolName(tool),
                    request.User?.FindFirst(McpCallerClaimTypes.ApiKeyId)?.Value);

            return await McpScopeCallToolFilter.RefuseAsync(request.Services, tool, RefusalMessage);
        };
    }
}

/// <summary>
/// Marks a Beacon tool a caller served imported documents only may use (§1.18): it filters by the caller's resolved
/// audience and returns nothing but documents to it. Internal, so no host tool can carry it.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class ServesImportedDocumentsAttribute : Attribute;
