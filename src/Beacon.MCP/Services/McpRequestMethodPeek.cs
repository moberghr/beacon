using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Beacon.MCP.Services;

/// <summary>
/// What the start of a request body says its JSON-RPC method is: the caller's own text, null when the body names none, or
/// <paramref name="CutOff"/> when the part that was read ends before the method.
/// </summary>
internal readonly record struct McpPeekedMethod(string? Method, bool CutOff);

/// <summary>
/// Reads the JSON-RPC method of an MCP request ahead of the SDK, from the first <see cref="PeekBytes"/> of the body; the
/// rest is never buffered or parsed here, and the body is handed on from its start.
/// </summary>
internal static class McpRequestMethodPeek
{
    private const int PeekBytes = 8 * 1024;

    public static async Task<McpPeekedMethod> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        var buffer = new byte[PeekBytes];
        var read = 0;
        try
        {
            while (read < buffer.Length)
            {
                var count = await request.Body.ReadAsync(buffer.AsMemory(read), cancellationToken);
                if (count == 0)
                {
                    break;
                }

                read += count;
            }
        }
        finally
        {
            request.Body.Position = 0;
        }

        return Of(buffer.AsSpan(0, read), complete: read < buffer.Length);
    }

    /// <summary>The top-level <c>method</c> in <paramref name="prefix"/>, which is the whole body when <paramref name="complete"/>.</summary>
    public static McpPeekedMethod Of(ReadOnlySpan<byte> prefix, bool complete)
    {
        var none = new McpPeekedMethod(null, CutOff: false);
        var reader = new Utf8JsonReader(prefix, isFinalBlock: complete, default);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return none;
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    return none;
                }

                var isMethod = reader.ValueTextEquals("method"u8);
                if (!reader.Read())
                {
                    break;
                }

                if (isMethod)
                {
                    return reader.TokenType == JsonTokenType.String ? new McpPeekedMethod(reader.GetString(), CutOff: false) : none;
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray && !SkipValue(ref reader))
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, or a method that is no valid text: the body names no method.
            return none;
        }

        return new McpPeekedMethod(null, CutOff: !complete);
    }

    private static bool SkipValue(ref Utf8JsonReader reader)
    {
        var depth = 1;
        while (depth > 0)
        {
            if (!reader.Read())
            {
                return false;
            }

            depth += reader.TokenType switch
            {
                JsonTokenType.StartObject or JsonTokenType.StartArray => 1,
                JsonTokenType.EndObject or JsonTokenType.EndArray => -1,
                _ => 0
            };
        }

        return true;
    }
}
