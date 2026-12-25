using System.Text.Json;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// Tool calling in Claude's Messages format, which the Anthropic API and Bedrock share. An assistant turn that called tools
/// goes back as Claude wrote it (<see cref="LlmResponse.ProviderContent"/>): its thinking blocks are signed and have to
/// return unchanged with the tool results.
/// </summary>
public static class ClaudeTools
{
    private const string ContentFormat = "anthropic";

    private static readonly string[] ModelsWithoutTools = ["claude-instant", "claude-v1", "claude-v2", "claude-1", "claude-2"];

    // The reasons a turn ends on its own. After any other (the token limit, a refusal, a full context) a call may be cut off.
    private static readonly string[] FinishedReasons = ["tool_use", "end_turn", "stop_sequence"];

    /// <summary>Every Claude model since Claude 3 takes tools.</summary>
    public static bool AreSupportedBy(string modelId)
    {
        return !ModelsWithoutTools.Any(x => modelId.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The <c>tools</c> field of a request.</summary>
    public static List<object> Definitions(LlmRequest request)
    {
        return request.Tools
            .Select(x =>
                (object)new
                {
                    name = x.Name,
                    description = x.Description,
                    input_schema = x.ParametersSchema
                })
            .ToList();
    }

    /// <summary>
    /// The <c>messages</c> field of a request that uses tools. Results in a row go as one user message, and a user's text
    /// after them joins it: Claude expects every result of a turn's calls in the message after that turn.
    /// </summary>
    public static List<object> Messages(LlmRequest request, bool cacheBreakpoints)
    {
        var messages = new List<object>();
        List<object>? results = null;
        foreach (var message in request.Messages)
        {
            var cached = cacheBreakpoints && message.CacheBreakpoint;
            if (message.ToolCallId is { } callId)
            {
                if (results is null)
                {
                    results = [];
                    messages.Add(new { role = "user", content = results });
                }

                results.Add(ResultBlock(callId, message, cached));
                continue;
            }

            if (results is not null && message.Role == ConversationRole.User)
            {
                results.Add(TextBlock(message.Content, cached));
                continue;
            }

            results = null;
            messages.Add(new
            {
                role = message.Role == ConversationRole.User ? "user" : "assistant",
                content = message.ToolCalls.Count > 0 ? CallContent(message, cached) : TextContent(message, cached)
            });
        }

        return messages;
    }

    /// <summary><paramref name="response"/> with the tool calls in the body it was read from.</summary>
    public static LlmResponse WithCalls(LlmResponse response, ReadOnlyMemory<byte> body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return response;
        }

        var calls = content
            .EnumerateArray()
            .Where(x => StringOf(x, "type") == "tool_use")
            .Select(x => Call(StringOf(x, "id"), StringOf(x, "name"), x.TryGetProperty("input", out var input) ? input.GetRawText() : string.Empty))
            .ToList();

        // Claude writes blank text blocks at times, and refuses them when they come back.
        var blocks = content
            .EnumerateArray()
            .Where(x => StringOf(x, "type") != "text" || !string.IsNullOrWhiteSpace(StringOf(x, "text")))
            .Select(x => x.GetRawText());

        return WithCalls(response, calls, $"[{string.Join(',', blocks)}]", StringOf(document.RootElement, "stop_reason"));
    }

    /// <summary><paramref name="response"/> with <paramref name="calls"/>, and the content blocks they came in.</summary>
    public static LlmResponse WithCalls(LlmResponse response, IReadOnlyList<LlmToolCall> calls, string contentJson, string? stopReason)
    {
        if (calls.Count == 0)
        {
            return response;
        }

        return response with
        {
            ToolCalls = calls,
            ProviderContent = new LlmProviderContent(ContentFormat, contentJson),
            Truncated = !FinishedReasons.Contains(stopReason)
        };
    }

    internal static LlmToolCall Call(string? id, string? name, string argumentsJson)
    {
        // Left out, it would read as an answer that called nothing.
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
        {
            throw new AiServiceException("Claude returned a tool call without an id or a name.");
        }

        return new LlmToolCall(id, name, string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
    }

    private static object CallContent(ChatMessage message, bool cached)
    {
        if (message.ProviderContent is { Format: ContentFormat } written)
        {
            using var document = JsonDocument.Parse(written.Json);

            return cached ? WithCachePoint(document.RootElement.Clone()) : document.RootElement.Clone();
        }

        var blocks = new List<object>();

        // Claude refuses a blank text block.
        if (!string.IsNullOrWhiteSpace(message.Content))
        {
            blocks.Add(TextBlock(message.Content, cached: false));
        }

        foreach (var call in message.ToolCalls)
        {
            var block = new Dictionary<string, object>
            {
                ["type"] = "tool_use",
                ["id"] = call.Id,
                ["name"] = call.Name,
                ["input"] = LlmToolSupport.ArgumentsObject(call.ArgumentsJson)
            };
            blocks.Add(WithCachePoint(block, cached && ReferenceEquals(call, message.ToolCalls[^1])));
        }

        return blocks;
    }

    private static object TextContent(ChatMessage message, bool cached)
    {
        return cached ? new[] { TextBlock(message.Content, cached) } : message.Content;
    }

    private static object TextBlock(string text, bool cached)
    {
        return WithCachePoint(new Dictionary<string, object> { ["type"] = "text", ["text"] = text }, cached);
    }

    private static object ResultBlock(string callId, ChatMessage message, bool cached)
    {
        var block = new Dictionary<string, object>
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = callId,
            ["content"] = message.Content
        };
        if (message.ToolCallFailed)
        {
            block["is_error"] = true;
        }

        return WithCachePoint(block, cached);
    }

    // On the last text or call block: a thinking block takes no cache point and goes back as it came.
    private static List<object> WithCachePoint(JsonElement content)
    {
        var blocks = content
            .EnumerateArray()
            .Select(x => (object)x)
            .ToList();
        var last = blocks.FindLastIndex(x => StringOf((JsonElement)x, "type") is "text" or "tool_use");
        if (last >= 0)
        {
            var block = ((JsonElement)blocks[last])
                .EnumerateObject()
                .ToDictionary(x => x.Name, x => (object)x.Value);
            blocks[last] = WithCachePoint(block, cached: true);
        }

        return blocks;
    }

    private static Dictionary<string, object> WithCachePoint(Dictionary<string, object> block, bool cached)
    {
        if (cached)
        {
            block["cache_control"] = new { type = "ephemeral" };
        }

        return block;
    }

    private static string? StringOf(JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}
