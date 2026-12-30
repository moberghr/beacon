namespace Beacon.Core.Models.Ai;

/// <summary>
/// An assistant turn as its provider wrote it, for sending back unchanged: a Claude or OpenAI turn that thought
/// before it called a tool has to return with its signed or encrypted thinking. Opaque to callers; a provider that does not know the
/// <paramref name="Format"/> ignores it and sends the message's text and tool calls.
/// </summary>
public sealed record LlmProviderContent(string Format, string Json);
