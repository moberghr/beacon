using System.Text;
using System.Text.Json;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// A request in the form of the Responses API of OpenAI and Azure OpenAI. Nothing is kept at the service
/// (<c>store: false</c>), so every request carries the whole conversation, and a turn that called tools goes back as the
/// model wrote it (<see cref="LlmResponse.ProviderContent"/>): its encrypted reasoning has to return with the results.
/// </summary>
internal static class OpenAiResponses
{
    private const string OpenAiContentFormat = "openai-responses";

    private const string AzureContentFormat = "azure-openai-responses";

    // The API refuses a smaller limit.
    private const int MinOutputTokens = 16;

    /// <summary>The two services cannot read each other's encrypted reasoning, so each has a format of its own.</summary>
    public static string ContentFormat(bool isAzure)
    {
        return isAzure ? AzureContentFormat : OpenAiContentFormat;
    }

    /// <summary>
    /// Writes the request. <see cref="LlmRequest.Temperature"/> is left out, as for these models on Chat Completions:
    /// they all reason. The effort is left out too, so the model reasons as it does by default.
    /// </summary>
    public static void WriteRequest(Utf8JsonWriter writer, LlmRequest request, string model, bool isAzure, bool stream)
    {
        writer.WriteStartObject();
        writer.WriteString("model", model);
        writer.WriteStartArray("input");

        // As the first message, not as "instructions": those are for one turn and are not cached from GPT-6.2 on.
        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            WriteMessage(writer, "developer", request.SystemPrompt);
        }

        foreach (var message in request.Messages)
        {
            WriteItems(writer, message, ContentFormat(isAzure));
        }

        writer.WriteEndArray();
        writer.WriteNumber("max_output_tokens", Math.Max(MinOutputTokens, request.MaxTokens));
        writer.WriteBoolean("store", false);
        if (request.UsesTools)
        {
            writer.WriteStartArray("include");
            writer.WriteStringValue("reasoning.encrypted_content");
            writer.WriteEndArray();
        }

        if (request.Tools.Count > 0)
        {
            WriteTools(writer, request.Tools);
        }

        if (stream)
        {
            writer.WriteBoolean("stream", true);
        }

        writer.WriteEndObject();
    }

    private static void WriteTools(Utf8JsonWriter writer, IReadOnlyList<LlmToolDefinition> tools)
    {
        writer.WriteStartArray("tools");
        foreach (var tool in tools)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "function");
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("parameters");
            tool.ParametersSchema.WriteTo(writer);

            // Left out, the service rewrites the schema to its strict form, which makes every argument required.
            writer.WriteBoolean("strict", false);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteItems(Utf8JsonWriter writer, ChatMessage message, string contentFormat)
    {
        if (message.ToolCallId is { } callId)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "function_call_output");
            writer.WriteString("call_id", callId);
            writer.WriteString("output", message.Content);
            writer.WriteEndObject();

            return;
        }

        if (message.ToolCalls.Count == 0)
        {
            WriteMessage(writer, message.Role == ConversationRole.Assistant ? "assistant" : "user", message.Content);

            return;
        }

        if (message.ProviderContent is { } written && written.Format == contentFormat)
        {
            using var document = JsonDocument.Parse(written.Json);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                item.WriteTo(writer);
            }

            return;
        }

        if (!string.IsNullOrEmpty(message.Content))
        {
            WriteMessage(writer, "assistant", message.Content);
        }

        foreach (var call in message.ToolCalls)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "function_call");
            writer.WriteString("call_id", call.Id);
            writer.WriteString("name", call.Name);
            writer.WriteString("arguments", call.ArgumentsJson);
            writer.WriteEndObject();
        }
    }

    private static void WriteMessage(Utf8JsonWriter writer, string role, string content)
    {
        writer.WriteStartObject();
        writer.WriteString("role", role);
        writer.WriteString("content", content);
        writer.WriteEndObject();
    }
}

/// <summary>
/// An answer of the Responses API, read whole (<see cref="ReadWhole"/>) or from its stream's events
/// (<see cref="ReadEvent"/>). Its text is what its messages say, a refusal included; reasoning is never part of it.
/// <paramref name="source"/> names the service in a failure, and what is kept counts against <paramref name="text"/>'s
/// bound.
/// </summary>
internal sealed class OpenAiResponsesAnswer(string source, LlmStreamText text, bool usesTools)
{
    private const string Completed = "completed";

    // The service answers 200 before the model starts, so these arrive in the answer and not as a status.
    private static readonly string[] TransientErrors = ["server_error", "rate_limit_exceeded", "server_is_overloaded", "slow_down"];

    private readonly List<string> _items = [];
    private readonly List<LlmToolCall> _calls = [];
    private int _openCalls;
    private bool _refused;
    private bool _callCutOff;

    public string Text => text.ToString();

    public IReadOnlyList<LlmToolCall> Calls => _calls;

    /// <summary>The characters that count as the answer's: its text and its tool calls.</summary>
    public long Characters => text.Length + LlmStreamUsage.CharactersOf(_calls);

    /// <summary>The turn's items as the model wrote them, a JSON array; kept only for a request that uses tools.</summary>
    public string ItemsJson => $"[{string.Join(',', _items)}]";

    public int? InputTokens { get; private set; }

    public int? OutputTokens { get; private set; }

    public bool Truncated { get; private set; }

    /// <summary>True once the answer's last event was read; a stream that ends before it was cut short.</summary>
    public bool IsComplete { get; private set; }

    public void ReadWhole(JsonElement response)
    {
        var output = PropertyOf(response, "output");
        if (output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                foreach (var part in PartsOf(item))
                {
                    text.Append(PartText(part));
                }

                AddItem(item);
            }
        }

        Finish(response);
    }

    /// <summary>Reads one event and returns the update it makes; null for an event that adds nothing to show.</summary>
    public LlmStreamUpdate? ReadEvent(JsonElement data)
    {
        switch (StringOf(data, "type"))
        {
            case "response.output_text.delta":
            case "response.refusal.delta":
                if (StringOf(data, "delta") is not { Length: > 0 } delta)
                {
                    return null;
                }

                text.Append(delta);

                return new LlmStreamUpdate { Delta = delta };

            case "response.output_item.added":
                if (IsCall(PropertyOf(data, "item")))
                {
                    text.CountCall();
                    _openCalls++;
                }

                return null;

            // The whole item: a call's arguments and a reasoning item's encrypted content are complete only here.
            case "response.output_item.done":
                var item = PropertyOf(data, "item");
                if (IsCall(item))
                {
                    _openCalls = Math.Max(0, _openCalls - 1);
                }

                return AddItem(item) is { } call ? new LlmStreamUpdate { ToolCall = call } : null;

            case "response.completed":
            case "response.incomplete":
            case "response.failed":
                Finish(PropertyOf(data, "response"));

                return null;

            case "error":
                throw Failure(OpenAiCompatibleProvider.ErrorCodeOf(data) ?? OpenAiCompatibleProvider.CodeOf(data));

            default:
                // Progress, reasoning, a part of a call's arguments, or an event type added later.
                return null;
        }
    }

    // Keeps the item for the turn's way back, and returns the call it is.
    private LlmToolCall? AddItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (usesTools)
        {
            // A message's text is already counted.
            var written = item.GetRawText();
            var counted = PartsOf(item).Sum(x => (long)Encoding.UTF8.GetByteCount(PartText(x)));
            text.Count(Math.Max(0, Encoding.UTF8.GetByteCount(written) - counted));
            _items.Add(written);
        }

        _refused |= PartsOf(item).Any(x => StringOf(x, "type") == "refusal");
        if (!IsCall(item))
        {
            return null;
        }

        var id = StringOf(item, "call_id");
        var name = StringOf(item, "name");

        // Left out, it would read as an answer that called nothing.
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
        {
            throw UnreadableCall();
        }

        var arguments = StringOf(item, "arguments");
        var call = new LlmToolCall(id, name, string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
        _calls.Add(call);
        _callCutOff |= StringOf(item, "status") is { } status && status != Completed;

        return call;
    }

    private void Finish(JsonElement response)
    {
        var status = StringOf(response, "status");
        if (status == "failed")
        {
            throw Failure(OpenAiCompatibleProvider.ErrorCodeOf(response));
        }

        if (status is not (Completed or "incomplete"))
        {
            throw new AiServiceException($"{source} response did not contain a completion.");
        }

        if (status == Completed && _openCalls > 0)
        {
            throw UnreadableCall();
        }

        var usage = PropertyOf(response, "usage");
        InputTokens = CountOf(usage, "input_tokens");
        OutputTokens = CountOf(usage, "output_tokens");

        // As on Chat Completions, an answer without calls that a filter ended is not reported as cut off by a limit.
        var filtered = StringOf(PropertyOf(response, "incomplete_details"), "reason") == "content_filter";
        var calledTools = _calls.Count > 0 || _openCalls > 0;
        Truncated = calledTools
            ? status != Completed || _refused || _callCutOff
            : status != Completed && !filtered;
        IsComplete = true;
    }

    private AiServiceException Failure(string? code)
    {
        if (TransientErrors.Contains(code))
        {
            return new LlmTransientException($"{source} failed while answering ({code}).");
        }

        return new AiServiceException(code is null
            ? $"{source} failed while answering."
            : $"{source} failed while answering ({code}).");
    }

    private AiServiceException UnreadableCall()
    {
        return new AiServiceException($"{source} returned a tool call that could not be read.");
    }

    private static bool IsCall(JsonElement item)
    {
        return StringOf(item, "type") == "function_call";
    }

    private static IEnumerable<JsonElement> PartsOf(JsonElement item)
    {
        var content = StringOf(item, "type") == "message" ? PropertyOf(item, "content") : default;

        return content.ValueKind == JsonValueKind.Array ? content.EnumerateArray() : [];
    }

    private static string PartText(JsonElement part)
    {
        return StringOf(part, "type") switch
        {
            "output_text" => StringOf(part, "text") ?? string.Empty,
            "refusal" => StringOf(part, "refusal") ?? string.Empty,
            _ => string.Empty
        };
    }

    private static JsonElement PropertyOf(JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;
    }

    private static string? StringOf(JsonElement parent, string name)
    {
        var value = PropertyOf(parent, name);

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? CountOf(JsonElement parent, string name)
    {
        var value = PropertyOf(parent, name);

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) ? count : null;
    }
}
