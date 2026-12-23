using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// The token counts of a completed stream: the provider's own, or an estimate (four characters a token) for a count it did
/// not report, so an answer is never recorded as free. The request queue reserves and settles by the same estimate.
/// </summary>
public readonly record struct LlmStreamUsage(int InputTokens, int OutputTokens, bool Estimated)
{
    /// <summary>
    /// The reported counts, with a missing one (zero or less) estimated from <paramref name="request"/>'s prompt or from
    /// the answer's length. A prompt read wholly from the provider's cache is reported in <paramref name="cachedTokens"/>
    /// and is not missing.
    /// </summary>
    public static LlmStreamUsage OrEstimated(
        LlmRequest request,
        long answerCharacters,
        int inputTokens,
        int outputTokens,
        int cachedTokens = 0)
    {
        var inputMissing = inputTokens <= 0 && cachedTokens <= 0;
        var outputMissing = outputTokens <= 0 && answerCharacters > 0;

        return new LlmStreamUsage(
            inputMissing ? Math.Max(1, Clamp(PromptTokens(request))) : inputTokens,
            outputMissing ? Clamp(TextTokens(answerCharacters)) : outputTokens,
            inputMissing || outputMissing);
    }

    internal static long PromptTokens(LlmRequest request)
    {
        long characters = request.SystemPrompt?.Length ?? 0;
        foreach (var message in request.Messages ?? [])
        {
            characters += message?.Content?.Length ?? 0;
        }

        return TextTokens(characters);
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
