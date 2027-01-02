namespace Beacon.Core.Models.Ai;

/// <summary>
/// Response from an LLM provider after completing a request.
/// This model is in Core to allow both Core and AI projects to use it as a shared contract.
/// </summary>
public record LlmResponse
{
    public required string Content { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public string Model { get; init; } = null!;
    public decimal Cost { get; init; }
    public bool PromptCacheHit { get; init; }

    /// <summary>
    /// True when the provider stopped generating because the max-token limit was hit, and for an answer with
    /// <see cref="ToolCalls"/> also when anything else (a refusal, a filter) ended it early.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>Prompt tokens read from the provider's prompt cache, when the provider reports them (not in <see cref="InputTokens"/>).</summary>
    public int CacheReadInputTokens { get; init; }

    /// <summary>Prompt tokens written to the provider's prompt cache, when the provider reports them (not in <see cref="InputTokens"/>).</summary>
    public int CacheWriteInputTokens { get; init; }

    /// <summary>
    /// True when the provider did not report all of its token counts, so the missing ones, and the <see cref="Cost"/> that
    /// follows from them, are Beacon's estimate.
    /// </summary>
    public bool UsageEstimated { get; init; }

    /// <summary>
    /// True when Beacon has no price for the model, so <see cref="Cost"/> is the tokens at the provider's default rate: an
    /// estimate that can be far too low or too high.
    /// </summary>
    public bool PriceEstimated { get; init; }

    /// <summary>
    /// The tools the model asks to have run before it goes on, in order; empty when it answered. Run none of them when the
    /// response is <see cref="Truncated"/>: the last one may be cut off.
    /// </summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; init; } = [];

    /// <summary>The turn as the provider wrote it, set only beside <see cref="ToolCalls"/> by a provider that needs it back unchanged.</summary>
    public LlmProviderContent? ProviderContent { get; init; }

    public int TotalTokens => InputTokens + OutputTokens;
}
