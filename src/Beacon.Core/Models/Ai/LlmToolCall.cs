namespace Beacon.Core.Models.Ai;

/// <summary>
/// One tool call a model asked for. <paramref name="Id"/> ties the tool's result to it. <paramref name="ArgumentsJson"/>
/// is the model's own output: usually a JSON object, but not guaranteed to be valid JSON or to match the tool's schema, so
/// whoever runs the tool checks both, and the caller's access, first.
/// </summary>
public sealed record LlmToolCall(string Id, string Name, string ArgumentsJson);
