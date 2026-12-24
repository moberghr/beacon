using System.Text.Json;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>A tool a model may call: its name, what it does, and the JSON schema of its arguments.</summary>
public sealed record LlmToolDefinition
{
    private const int MaxNameLength = 64;

    /// <param name="name">1 to 64 ASCII letters, digits, <c>_</c> or <c>-</c>: what every provider accepts.</param>
    /// <param name="description">What the tool does and when to use it. Azure OpenAI accepts at most 1,024 characters.</param>
    /// <param name="parametersSchema">A JSON schema of type <c>object</c>.</param>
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

        if (parametersSchema.TryGetProperty("type", out var type)
            && (type.ValueKind != JsonValueKind.String || type.GetString() != "object"))
        {
            throw new ArgumentException("A tool's parameters schema must be of type object.", nameof(parametersSchema));
        }

        Name = name;
        Description = description;

        // A copy, so the definition outlives the document the schema was read from.
        ParametersSchema = parametersSchema.Clone();
    }

    public string Name { get; }

    public string Description { get; }

    public JsonElement ParametersSchema { get; }
}
