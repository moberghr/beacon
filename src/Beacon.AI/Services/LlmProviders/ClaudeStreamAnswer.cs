using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// A streamed Claude answer, put together from its events; the Anthropic API and Bedrock send the same ones. Only text
/// deltas are the answer: thinking and any other block type are left out, as <see cref="ClaudeResponseText"/> does. The
/// usage figures are cumulative, so the last ones reported stand; one that was never reported is null.
/// <paramref name="source"/> names the service in a failure. For a request that uses tools
/// (<paramref name="usesTools"/>) every block is also put together again, thinking and its signature included, because the
/// turn goes back whole with the tools' results.
/// </summary>
public sealed class ClaudeStreamAnswer(string source, LlmStreamText text, bool usesTools = false)
{
    private readonly JsonArray _blocks = [];
    private readonly List<LlmToolCall> _calls = [];
    private readonly StringBuilder _part = new();
    private readonly StringBuilder _signature = new();
    private JsonObject? _open;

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

    /// <summary>The tool call the event read last completed; null when it completed none.</summary>
    public LlmToolCall? CompletedCall { get; private set; }

    /// <summary>The characters received that count as the answer's: its text and its tool calls.</summary>
    public long Characters => text.Length + LlmStreamUsage.CharactersOf(_calls);

    /// <summary><paramref name="response"/> with the tool calls the stream carried.</summary>
    public LlmResponse WithCalls(LlmResponse response)
    {
        return ClaudeTools.WithCalls(response, _calls, _blocks.ToJsonString(), StopReason);
    }

    /// <summary>Reads one event and returns the text it adds, empty for an event that adds none.</summary>
    public string Read(JsonElement data)
    {
        CompletedCall = null;
        switch (StringOf(data, "type"))
        {
            case "message_start":
                var message = ObjectOf(data, "message");
                Model = StringOf(message, "model");
                ReadUsage(message);

                return string.Empty;

            case "content_block_start":
                OpenBlock(ObjectOf(data, "content_block"));

                return string.Empty;

            case "content_block_stop":
                CloseBlock();

                return string.Empty;

            case "content_block_delta":
                var delta = ObjectOf(data, "delta");
                AddToBlock(delta);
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
                if (_open is not null)
                {
                    throw new LlmTransientException($"{source} ended the answer before it was complete.");
                }

                IsComplete = true;

                return string.Empty;

            case "error":
                throw Failure(StringOf(ObjectOf(data, "error"), "type"));

            default:
                // A ping, or an event type added later.
                return string.Empty;
        }
    }

    private void OpenBlock(JsonElement block)
    {
        if (!usesTools || block.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var written = block.GetRawText();
        text.Count(written);
        _open = JsonObject.Create(block.Clone());
        _part.Clear();
        _signature.Clear();
    }

    // Blocks arrive one after another, so a delta always belongs to the open one.
    private void AddToBlock(JsonElement delta)
    {
        if (_open is null)
        {
            return;
        }

        var (part, buffer) = StringOf(delta, "type") switch
        {
            "text_delta" => (StringOf(delta, "text"), _part),
            "thinking_delta" => (StringOf(delta, "thinking"), _part),
            "input_json_delta" => (StringOf(delta, "partial_json"), _part),
            "signature_delta" => (StringOf(delta, "signature"), _signature),
            _ => (null, _part)
        };
        if (part is null)
        {
            return;
        }

        // The text itself is counted where it is added to the answer.
        if (StringOf(delta, "type") != "text_delta")
        {
            text.Count(part);
        }

        buffer.Append(part);
    }

    private void CloseBlock()
    {
        if (_open is not { } block)
        {
            return;
        }

        _open = null;
        var written = _part.ToString();
        switch ((string?)block["type"])
        {
            // Claude refuses a blank text block when it comes back.
            case "text" when string.IsNullOrWhiteSpace(written):
                return;

            case "text":
                block["text"] = written;
                break;

            case "thinking":
                block["thinking"] = written;
                if (_signature.Length > 0)
                {
                    block["signature"] = _signature.ToString();
                }

                break;

            case "tool_use":
                CompletedCall = ClaudeTools.Call((string?)block["id"], (string?)block["name"], written);
                _calls.Add(CompletedCall);
                block["input"] = JsonObject.Create(LlmToolSupport.ArgumentsObject(CompletedCall.ArgumentsJson));
                break;
        }

        _blocks.Add(block);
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
