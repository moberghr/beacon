using System.Text.Json;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime.Documents;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// Tool calling through Bedrock's Converse API: which models take it, as AWS documents them, and the mapping to its blocks.
/// A model that is not listed, an application inference profile whose ARN does not name its model included, is reported as
/// taking no tools.
/// </summary>
internal static class BedrockTools
{
    // Converse refuses a blank text.
    private const string NoOutput = "(no output)";

    private static readonly string[] Models =
    [
        "amazon.nova-",
        "ai21.jamba-1-5-large",
        "cohere.command-r",
        "deepseek.v3",
        "google.gemma-3-27b",
        "minimax.minimax-m2",
        "mistral.ministral-3",
        "mistral.mistral-large",
        "mistral.mistral-small",
        "mistral.pixtral-large",
        "moonshotai.kimi-k2",
        "nvidia.nemotron-super-3",
        "openai.gpt-oss",
        "qwen.qwen3",
        "writer.palmyra-x4",
        "writer.palmyra-x5",
        "zai.glm-5"
    ];

    // Bedrock refuses these with "This model doesn't support tool use in streaming mode".
    private static readonly string[] ModelsWithoutStreamedTools =
    [
        "mistral.mistral-large-2402",
        "mistral.mistral-large-2407",
        "mistral.pixtral-large-2502",
        "writer.palmyra-x4",
        "writer.palmyra-x5"
    ];

    // The reasons a turn ends on its own. After any other (the token limit, a guardrail, a filter) a call may be cut off.
    private static readonly StopReason[] FinishedReasons = [StopReason.Tool_use, StopReason.End_turn, StopReason.Stop_sequence];

    public static bool AreSupportedBy(string modelId)
    {
        return Models.Any(x => modelId.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    public static bool AreStreamedBy(string modelId)
    {
        return !ModelsWithoutStreamedTools.Any(x => modelId.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The request's tools, or null when it offers none.</summary>
    public static ToolConfiguration? Configuration(LlmRequest request)
    {
        if (request.Tools.Count == 0)
        {
            return null;
        }

        return new ToolConfiguration
        {
            Tools = request.Tools
                .Select(x =>
                    new Tool
                    {
                        ToolSpec = new ToolSpecification
                        {
                            Name = x.Name,
                            Description = x.Description,
                            InputSchema = new ToolInputSchema { Json = SchemaDocument(x) }
                        }
                    })
                .ToList()
        };
    }

    public static IEnumerable<ContentBlock> Blocks(ChatMessage message, string modelId)
    {
        if (message.ToolCallId is { } callId)
        {
            yield return new ContentBlock { ToolResult = Result(callId, message, modelId) };
            yield break;
        }

        // A turn that only calls tools has no text to send.
        if (message.ToolCalls.Count == 0 || !string.IsNullOrWhiteSpace(message.Content))
        {
            yield return new ContentBlock { Text = message.Content };
        }

        foreach (var call in message.ToolCalls)
        {
            yield return new ContentBlock
            {
                ToolUse = new ToolUseBlock
                {
                    ToolUseId = call.Id,
                    Name = call.Name,
                    Input = ToDocument(LlmToolSupport.ArgumentsObject(call.ArgumentsJson))
                }
            };
        }
    }

    public static LlmToolCall Call(string? id, string? name, string argumentsJson)
    {
        // Left out, it would read as an answer that called nothing.
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
        {
            throw new AiServiceException("AWS Bedrock returned a tool call without an id or a name.");
        }

        return new LlmToolCall(id, name, string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
    }

    public static LlmResponse WithCalls(LlmResponse response, IReadOnlyList<LlmToolCall> calls, StopReason? stopReason)
    {
        if (calls.Count == 0)
        {
            return response;
        }

        return response with { ToolCalls = calls, Truncated = !FinishedReasons.Contains(stopReason) };
    }

    public static string ToJson(Document document)
    {
        return ToJson(document, long.MaxValue, () => new InvalidOperationException());
    }

    /// <summary>
    /// <paramref name="document"/> as JSON of at most about <paramref name="maxBytes"/>: a value that would pass them fails
    /// with <paramref name="tooLarge"/> before it is written.
    /// </summary>
    public static string ToJson(Document document, long maxBytes, Func<Exception> tooLarge)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, document, new Limit(maxBytes, tooLarge));
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// <paramref name="element"/> in the SDK's form, which holds a number only as a long or a double. One that neither
    /// holds exactly goes as text with its digits: a turn that is sent back never changes a value, or fails for one.
    /// </summary>
    internal static Document ToDocument(JsonElement element)
    {
        return ToDocument(element, string.Empty, (_, number) => new Document(number.GetRawText()));
    }

    // A schema's number must stay a number, so one the SDK would round is refused. The message names no value.
    private static Document SchemaDocument(LlmToolDefinition tool)
    {
        return ToDocument(
            tool.ParametersSchema,
            string.Empty,
            (path, _) => throw new AiServiceException(
                $"The parameters schema of tool '{tool.Name}' has a number at '{path}' that AWS Bedrock cannot take exactly. The request was not sent."));
    }

    private static Document ToDocument(JsonElement element, string path, Func<string, JsonElement, Document> inexact)
    {
        return element.ValueKind switch
        {
            // A model can write a property twice; the last one counts.
            JsonValueKind.Object => new Document(element
                .EnumerateObject()
                .GroupBy(x => x.Name)
                .ToDictionary(x => x.Key, x => ToDocument(x.Last().Value, path.Length == 0 ? x.Key : $"{path}.{x.Key}", inexact))),
            JsonValueKind.Array => new Document(element
                .EnumerateArray()
                .Select((x, i) => ToDocument(x, $"{path}[{i}]", inexact))
                .ToList()),
            JsonValueKind.String => new Document(element.GetString()!),
            JsonValueKind.True => new Document(true),
            JsonValueKind.False => new Document(false),
            JsonValueKind.Number when element.TryGetInt64(out var number) => new Document(number),
            JsonValueKind.Number when IsExactDouble(element) => new Document(element.GetDouble()),
            JsonValueKind.Number => inexact(path, element),
            _ => new Document()
        };
    }

    private static bool IsExactDouble(JsonElement number)
    {
        var value = number.GetDouble();
        if (!double.IsFinite(value))
        {
            return false;
        }

        try
        {
            // Compares the numbers as written, at any precision.
            return JsonElement.DeepEquals(number, JsonSerializer.SerializeToElement(value));
        }
        catch (ArgumentOutOfRangeException)
        {
            // An exponent beyond what .NET compares.
            return false;
        }
    }

    private static ToolResultBlock Result(string callId, ChatMessage message, string modelId)
    {
        var result = new ToolResultBlock
        {
            ToolUseId = callId,
            Content = [new ToolResultContentBlock { Text = string.IsNullOrWhiteSpace(message.Content) ? NoOutput : message.Content }]
        };

        // Of the models that go through Converse only Amazon Nova takes a status.
        if (message.ToolCallFailed && modelId.Contains("amazon.nova-", StringComparison.OrdinalIgnoreCase))
        {
            result.Status = ToolResultStatus.Error;
        }

        return result;
    }

    private static void Write(Utf8JsonWriter writer, Document document, Limit limit)
    {
        limit.Require(writer, 0);

        if (document.IsDictionary())
        {
            writer.WriteStartObject();
            foreach (var (name, value) in document.AsDictionary())
            {
                limit.Require(writer, name.Length);
                writer.WritePropertyName(name);
                Write(writer, value, limit);
            }

            writer.WriteEndObject();
        }
        else if (document.IsList())
        {
            writer.WriteStartArray();
            foreach (var value in document.AsList())
            {
                Write(writer, value, limit);
            }

            writer.WriteEndArray();
        }
        else if (document.IsString())
        {
            var text = document.AsString();
            limit.Require(writer, text.Length);
            writer.WriteStringValue(text);
        }
        else if (document.IsBool())
        {
            writer.WriteBooleanValue(document.AsBool());
        }
        else if (document.IsInt())
        {
            writer.WriteNumberValue(document.AsInt());
        }
        else if (document.IsLong())
        {
            writer.WriteNumberValue(document.AsLong());
        }
        else if (document.IsDouble())
        {
            writer.WriteNumberValue(document.AsDouble());
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private sealed record Limit(long MaxBytes, Func<Exception> TooLarge)
    {
        public void Require(Utf8JsonWriter writer, int next)
        {
            if (writer.BytesCommitted + writer.BytesPending + next > MaxBytes)
            {
                throw TooLarge();
            }
        }
    }
}
