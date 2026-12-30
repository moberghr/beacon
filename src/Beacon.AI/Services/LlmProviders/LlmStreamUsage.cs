using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// The token counts of a completed stream: the provider's own, or an estimate (four characters a token) for a count it did
/// not report, so an answer is never recorded as free. The request queue reserves and settles by the same estimate.
/// </summary>
public readonly record struct LlmStreamUsage(int InputTokens, int OutputTokens, bool Estimated)
{
    /// <summary>
    /// The reported counts, with a missing one estimated from <paramref name="request"/>'s prompt (less
    /// <paramref name="cachedTokens"/>) or from the answer's length. A count is missing when it is null, and also when it
    /// is a zero that cannot be true: no input tokens and none cached, or no output tokens for an answer with text.
    /// </summary>
    public static LlmStreamUsage OrEstimated(
        LlmRequest request,
        long answerCharacters,
        int? inputTokens,
        int? outputTokens,
        int cachedTokens = 0)
    {
        var reportedInput = inputTokens > 0 || cachedTokens > 0 ? inputTokens : null;
        var reportedOutput = outputTokens > 0 || answerCharacters == 0 ? outputTokens : null;

        return new LlmStreamUsage(
            reportedInput ?? Math.Max(1, Clamp(PromptTokens(request) - cachedTokens)),
            reportedOutput ?? Clamp(TextTokens(answerCharacters)),
            reportedInput is null || reportedOutput is null);
    }

    internal static long PromptTokens(LlmRequest request)
    {
        long characters = request.SystemPrompt?.Length ?? 0;
        foreach (var message in request.Messages ?? [])
        {
            characters += message is null ? 0 : CharactersOf(message);
        }

        foreach (var tool in request.Tools)
        {
            characters += tool.Name.Length + tool.Description.Length + tool.ParametersSchema.GetRawText().Length;
        }

        return TextTokens(characters);
    }

    /// <summary>The characters of tool calls that count as text sent or received.</summary>
    public static long CharactersOf(IEnumerable<LlmToolCall> calls)
    {
        return calls.Sum(x => (long)x.Name.Length + x.ArgumentsJson.Length);
    }

    // A turn that goes back as its provider wrote it is counted as that: it holds the text and the calls too.
    private static long CharactersOf(ChatMessage message)
    {
        var characters = (message.Content?.Length ?? 0) + CharactersOf(message.ToolCalls);

        return Math.Max(characters, message.ProviderContent?.Json.Length ?? 0);
    }

    internal static long TextTokens(long characters)
    {
        return (characters + 3) / 4;
    }

    private static int Clamp(long tokens)
    {
        return (int)Math.Min(tokens, int.MaxValue);
    }
}
