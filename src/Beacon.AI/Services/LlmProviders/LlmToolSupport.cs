using System.Text.Json;
using Beacon.Core.Exceptions;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>What the providers share about tool calls.</summary>
public static class LlmToolSupport
{
    /// <summary>
    /// Refuses a request that uses tools when <paramref name="provider"/> takes none: it is never sent with its tools, or
    /// the results in it, left out.
    /// </summary>
    public static void Require(ILlmProvider provider, LlmRequest request)
    {
        if (request.UsesTools && !provider.SupportsTools(request.Tier))
        {
            throw new LlmToolsNotSupportedException();
        }
    }

    /// <summary>
    /// A call's arguments as the JSON object Claude and Bedrock require when the call is sent back. Text that is no JSON
    /// object is wrapped, so the model sees what it wrote.
    /// </summary>
    public static JsonElement ArgumentsObject(string argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            argumentsJson = "{}";
        }

        try
        {
            using var document = JsonDocument.Parse(argumentsJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document.RootElement.Clone();
            }
        }
        catch (JsonException)
        {
            // Not JSON: wrapped below.
        }

        return JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["INVALID_JSON"] = argumentsJson });
    }
}
