using System.Runtime.CompilerServices;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

public interface ILlmProvider
{
    Task<Beacon.Core.Models.Ai.LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
    Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the active provider and model take <see cref="LlmRequest.Tools"/> and tool results for a request of this
    /// tier. Where they do not, such a request fails with <see cref="Beacon.Core.Exceptions.LlmToolsNotSupportedException"/>
    /// and is not sent. The answer changes when an Admin changes the provider or model.
    /// </summary>
    bool SupportsTools(LlmTier tier = LlmTier.Default) => false;

    /// <summary>
    /// The completion as it is written: updates carrying text or a tool call, then one last update carrying the
    /// <see cref="LlmStreamUpdate.Completion"/>. A stream that ends without it, or throws, was cut short: what was received
    /// is not the answer. Stop early by disposing the enumerator (leaving an <c>await foreach</c> does) or cancelling; the
    /// call holds its place in the request queue until then. A provider that does not implement this cannot stream: its
    /// whole answer comes as one text update (and one for each tool call), so a caller never has to ask which provider it has.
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

        foreach (var call in response.ToolCalls)
        {
            yield return new LlmStreamUpdate { ToolCall = call };
        }

        yield return new LlmStreamUpdate { Completion = response };
    }
}

/// <summary>One step of a streamed completion: more text, a tool call, or the end of it.</summary>
public record LlmStreamUpdate
{
    /// <summary>The text added since the update before; empty on the last update and on one that carries a tool call.</summary>
    public string Delta { get; init; } = string.Empty;

    /// <summary>
    /// A tool call whose arguments have all arrived, for showing what the model is about to do. Run tools only from the
    /// <see cref="Completion"/>, which repeats every call and says whether the answer was cut off.
    /// </summary>
    public LlmToolCall? ToolCall { get; init; }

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

    /// <summary>
    /// The tools the model may call; it decides whether to. Check <see cref="ILlmProvider.SupportsTools"/> first, and keep
    /// sending them while <see cref="Messages"/> hold tool calls or results: Claude and Bedrock require it.
    /// </summary>
    public IReadOnlyList<LlmToolDefinition> Tools { get; init; } = [];

    /// <summary>Whether only a provider that supports tools can serve the request.</summary>
    public bool UsesTools => Tools.Count > 0
        || (Messages ?? []).Any(x => x is not null && (x.ToolCalls.Count > 0 || x.ToolCallId is not null));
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

    /// <summary>The tool calls of an assistant's turn. Each needs its result (<see cref="ForToolResult"/>) in the messages right after it.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; init; } = [];

    /// <summary>The assistant's turn as its provider wrote it (<see cref="LlmResponse.ProviderContent"/>).</summary>
    public LlmProviderContent? ProviderContent { get; init; }

    /// <summary>Set on a tool's result: the <see cref="LlmToolCall.Id"/> of the call that <see cref="Content"/> answers.</summary>
    public string? ToolCallId { get; init; }

    /// <summary>
    /// Whether the tool failed. OpenAI and most Bedrock models have no field for it, so <see cref="Content"/> says so too.
    /// </summary>
    public bool ToolCallFailed { get; init; }

    /// <summary>The assistant's turn to send back before the results of its tool calls.</summary>
    public static ChatMessage FromResponse(LlmResponse response)
    {
        return new ChatMessage(ConversationRole.Assistant, response.Content)
        {
            ToolCalls = response.ToolCalls,
            ProviderContent = response.ProviderContent
        };
    }

    /// <summary>
    /// What a tool returned. It reaches the model as a tool result, never as system text. It is data: put anything a user,
    /// a database or a document can write in a <c>PromptData.Fence</c> block (§1.17).
    /// </summary>
    public static ChatMessage ForToolResult(string toolCallId, string content, bool failed = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(toolCallId);
        ArgumentNullException.ThrowIfNull(content);

        return new ChatMessage(ConversationRole.User, content) { ToolCallId = toolCallId, ToolCallFailed = failed };
    }
}

public record TokenCount(int Tokens);
