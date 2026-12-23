using System.Runtime.CompilerServices;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

public interface ILlmProvider
{
    Task<Beacon.Core.Models.Ai.LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
    Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// The completion as it is written: updates carrying text, then one last update carrying the
    /// <see cref="LlmStreamUpdate.Completion"/>. A stream that ends without it, or throws, was cut short: what was received
    /// is not the answer. Stop early by disposing the enumerator (leaving an <c>await foreach</c> does) or cancelling; the
    /// call holds its place in the request queue until then. A provider that does not implement this cannot stream: its
    /// whole answer comes as one text update, so a caller never has to ask which provider it has.
    /// </summary>
    async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await CompleteAsync(request, cancellationToken);
        if (!string.IsNullOrEmpty(response.Content))
        {
            yield return new LlmStreamUpdate { Delta = response.Content };
        }

        yield return new LlmStreamUpdate { Completion = response };
    }
}

/// <summary>One step of a streamed completion: more text, or the end of it.</summary>
public record LlmStreamUpdate
{
    /// <summary>The text added since the update before; empty on the last update.</summary>
    public string Delta { get; init; } = string.Empty;

    /// <summary>
    /// Set on the last update only: the whole answer with its usage, cost and truncation, as
    /// <see cref="ILlmProvider.CompleteAsync"/> returns it. Counts the provider did not report are
    /// estimated (<see cref="LlmResponse.UsageEstimated"/>).
    /// </summary>
    public LlmResponse? Completion { get; init; }
}

public record LlmRequest
{
    public List<ChatMessage> Messages { get; init; } = new();
    public string? SystemPrompt { get; init; }
    public decimal Temperature { get; init; } = 0.3m;
    public int MaxTokens { get; init; } = 4096;

    /// <summary>The request queue's lane: work done off a request (indexing, learning, generation jobs) is <see cref="LlmRequestPriority.Background"/>.</summary>
    public LlmRequestPriority Priority { get; init; } = LlmRequestPriority.Interactive;

    /// <summary>
    /// What the completion is for, one of the <see cref="LlmOperations"/> constants; tags the completion's span and metrics.
    /// Never content.
    /// </summary>
    public string? Operation { get; init; }

    /// <summary>Which configured model serves the request; <see cref="LlmTier.Fast"/> is for short classification calls.</summary>
    public LlmTier Tier { get; init; } = LlmTier.Default;
}

/// <summary>
/// The lane a request waits in. Background requests hold at most half the queue's concurrency slots, so a burst of them
/// always leaves room for interactive calls.
/// </summary>
public enum LlmRequestPriority
{
    Interactive,
    Background
}

public enum LlmTier
{
    Default,
    Fast
}

public record ChatMessage(ConversationRole Role, string Content)
{
    /// <summary>
    /// Marks the end of a reusable prompt prefix: the provider may cache everything up to and including this message
    /// (Claude gives it an ephemeral cache point). Set it on a long, repeated message such as one carrying the schema
    /// context. Providers that cache prompts on their own (OpenAI, Azure OpenAI) ignore it, and so does Bedrock, which does
    /// not request prompt caching yet.
    /// </summary>
    public bool CacheBreakpoint { get; init; }
}

public record TokenCount(int Tokens);
