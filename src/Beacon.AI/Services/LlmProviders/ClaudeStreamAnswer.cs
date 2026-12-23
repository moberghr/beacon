using System.Text.Json;
using Beacon.Core.Exceptions;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// A streamed Claude answer, put together from its events; the Anthropic API and Bedrock send the same ones. Only text
/// deltas are the answer: thinking and any other block type are left out, as <see cref="ClaudeResponseText"/> does. The
/// usage figures are cumulative, so the last ones reported stand; one that was never reported is null.
/// <paramref name="source"/> names the service in a failure.
/// </summary>
public sealed class ClaudeStreamAnswer(string source, LlmStreamText text)
{
    // The error types that may pass: the statuses 429, 500, 504 and 529 of a response that is not streamed.
    private static readonly string[] TransientErrors = ["overloaded_error", "rate_limit_error", "api_error", "timeout_error"];

    private static readonly string[] LastingErrors =
        ["invalid_request_error", "authentication_error", "billing_error", "permission_error", "not_found_error", "request_too_large"];

    public string Text => text.ToString();

    public string? Model { get; private set; }

    public string? StopReason { get; private set; }

    public int? InputTokens { get; private set; }

    /// <summary>The final count, from <c>message_delta</c>: the one in <c>message_start</c> is only where counting began.</summary>
    public int? OutputTokens { get; private set; }

    public int CacheReadInputTokens { get; private set; }

    public int CacheWriteInputTokens { get; private set; }

    /// <summary>True once the answer's last event was read; a stream that ends before it was cut short.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Reads one event and returns the text it adds, empty for an event that adds none.</summary>
    public string Read(JsonElement data)
    {
        switch (StringOf(data, "type"))
        {
            case "message_start":
                var message = ObjectOf(data, "message");
                Model = StringOf(message, "model");
                ReadUsage(message);

                return string.Empty;

            case "content_block_delta":
                var delta = ObjectOf(data, "delta");
                if (StringOf(delta, "type") != "text_delta" || StringOf(delta, "text") is not { } added)
                {
                    return string.Empty;
                }

                text.Append(added);

                return added;

            case "message_delta":
                StopReason = StringOf(ObjectOf(data, "delta"), "stop_reason") ?? StopReason;
                ReadUsage(data);
                OutputTokens = CountOf(ObjectOf(data, "usage"), "output_tokens") ?? OutputTokens;

                return string.Empty;

            case "message_stop":
                IsComplete = true;

                return string.Empty;

            case "error":
                throw Failure(StringOf(ObjectOf(data, "error"), "type"));

            default:
                // A ping, a block's start or stop, or an event type added later.
                return string.Empty;
        }
    }

    // Names the error's type only when it is one Anthropic documents, never the error's message.
    private AiServiceException Failure(string? errorType)
    {
        if (TransientErrors.Contains(errorType))
        {
            return new LlmTransientException($"{source} failed while answering ({errorType}).");
        }

        return new AiServiceException(LastingErrors.Contains(errorType)
            ? $"{source} failed while answering ({errorType})."
            : $"{source} failed while answering.");
    }

    private void ReadUsage(JsonElement parent)
    {
        var usage = ObjectOf(parent, "usage");
        InputTokens = CountOf(usage, "input_tokens") ?? InputTokens;
        CacheReadInputTokens = CountOf(usage, "cache_read_input_tokens") ?? CacheReadInputTokens;
        CacheWriteInputTokens = CountOf(usage, "cache_creation_input_tokens") ?? CacheWriteInputTokens;
    }

    private static JsonElement ObjectOf(JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;
    }

    private static string? StringOf(JsonElement parent, string name)
    {
        var value = ObjectOf(parent, name);

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? CountOf(JsonElement parent, string name)
    {
        var value = ObjectOf(parent, name);

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) ? count : null;
    }
}
