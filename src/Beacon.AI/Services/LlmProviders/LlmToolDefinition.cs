using System.Buffers;
using System.Text.Json;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// A tool a model may call: its name, what it does, and the JSON schema of its arguments. It holds only what every provider
/// takes, because the provider can change while the host runs.
/// </summary>
public sealed record LlmToolDefinition
{
    private const int MaxNameLength = 64;

    /// <param name="name">1 to 64 ASCII letters, digits, <c>_</c> or <c>-</c>: what every provider accepts.</param>
    /// <param name="description">What the tool does and when to use it. Azure OpenAI accepts at most 1,024 characters.</param>
    /// <param name="parametersSchema">
    /// A JSON schema of type <c>object</c>; the type is added when it is left out. Its numbers fit a 64-bit integer or a
    /// double exactly: the AWS SDK would round any other.
    /// </param>
    public LlmToolDefinition(string name, string description, JsonElement parametersSchema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (name.Length > MaxNameLength || !name.All(x => char.IsAsciiLetterOrDigit(x) || x is '_' or '-'))
        {
            throw new ArgumentException("A tool name has 1 to 64 ASCII letters, digits, '_' or '-'.", nameof(name));
        }

        if (parametersSchema.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("A tool's parameters schema must be a JSON object.", nameof(parametersSchema));
        }

        var hasType = parametersSchema.TryGetProperty("type", out var type);
        if (hasType && (type.ValueKind != JsonValueKind.String || type.GetString() != "object"))
        {
            throw new ArgumentException("A tool's parameters schema must be of type object.", nameof(parametersSchema));
        }

        if (InexactNumberIn(parametersSchema, string.Empty) is { } path)
        {
            throw new ArgumentException(
                $"The parameters schema of tool '{name}' has a number at '{path}' that fits neither a 64-bit integer nor a double exactly.",
                nameof(parametersSchema));
        }

        Name = name;
        Description = description;

        // A copy, so the definition outlives the document the schema was read from.
        ParametersSchema = hasType ? parametersSchema.Clone() : WithObjectType(parametersSchema);
    }

    public string Name { get; }

    public string Description { get; }

    public JsonElement ParametersSchema { get; }

    private static JsonElement WithObjectType(JsonElement schema)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            foreach (var property in schema.EnumerateObject())
            {
                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);

        return document.RootElement.Clone();
    }

    // Where the first number is that a provider would round, or null.
    private static string? InexactNumberIn(JsonElement element, string path)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element
                .EnumerateObject()
                .Select(x => InexactNumberIn(x.Value, path.Length == 0 ? x.Name : $"{path}.{x.Name}"))
                .FirstOrDefault(x => x is not null),
            JsonValueKind.Array => element
                .EnumerateArray()
                .Select((x, i) => InexactNumberIn(x, $"{path}[{i}]"))
                .FirstOrDefault(x => x is not null),
            JsonValueKind.Number when !LlmToolSupport.TryGetWhole(element, out _) && !LlmToolSupport.TryGetExactDouble(element, out _) => path,
            _ => null
        };
    }
}
