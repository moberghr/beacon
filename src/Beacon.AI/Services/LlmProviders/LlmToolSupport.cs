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

    /// <summary>
    /// Whether <paramref name="number"/> is a whole number a long holds, however it is written (<c>1.0</c>, <c>1e3</c>).
    /// </summary>
    public static bool TryGetWhole(JsonElement number, out long value)
    {
        if (number.TryGetInt64(out value))
        {
            return true;
        }

        if (!number.TryGetDecimal(out var written) || written < long.MinValue || written > long.MaxValue)
        {
            return false;
        }

        value = (long)written;

        return IsSameNumber(number, JsonSerializer.SerializeToElement(value));
    }

    /// <summary>Whether a double holds <paramref name="number"/> without rounding it.</summary>
    public static bool TryGetExactDouble(JsonElement number, out double value)
    {
        value = number.GetDouble();

        return double.IsFinite(value) && IsSameNumber(number, JsonSerializer.SerializeToElement(value));
    }

    // Compares the numbers as written, at any precision.
    private static bool IsSameNumber(JsonElement number, JsonElement other)
    {
        try
        {
            return JsonElement.DeepEquals(number, other);
        }
        catch (ArgumentOutOfRangeException)
        {
            // An exponent beyond what .NET compares.
            return false;
        }
    }
}
