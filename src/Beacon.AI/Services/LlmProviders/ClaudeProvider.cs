using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Helpers;

namespace Beacon.AI.Services.LlmProviders;

public class ClaudeProvider : ILlmProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly TimeProvider _timeProvider;
    private const decimal DefaultInputCostPerMillionTokens = 3.00m;
    private const decimal DefaultOutputCostPerMillionTokens = 15.00m;

    // Per million tokens, matched by the model id containing the name. Any other model is costed at the default,
    // marked as an estimate.
    private static readonly (string Name, decimal Input, decimal Output)[] ModelPricing =
    [
        ("claude-opus-5-5", 4.00m, 20.00m),
        ("claude-sonnet-5-5", 2.00m, 10.00m),
        ("claude-haiku-5-5", 0.10m, 0.50m),
        ("claude-fable-5-2", 8.00m, 40.00m)
    ];

    private const string AnthropicVersion = "2023-06-01";

    internal const long MaxResponseBytes = LlmHttpClients.MaxResponseBytes;

    private static readonly Uri MessagesUri = new("https://api.anthropic.com/v1/messages");

    public ClaudeProvider(string apiKey, string model = "claude-sonnet-5-5")
        : this(LlmHttpClients.Shared, apiKey, model)
    {
    }

    internal ClaudeProvider(HttpClient httpClient, string apiKey, string model, TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentNullException(nameof(apiKey));
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentNullException(nameof(model));

        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _apiKey = apiKey;
        _model = model;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The model the client was built for.</summary>
    internal string Model => _model;

    public async Task<Beacon.Core.Models.Ai.LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpRequest = CreateRequest(request, stream: false);

            // The body is read under the client's own deadline, as the headers are, and only up to MaxResponseBytes.
            using var deadline = new CancellationTokenSource(_httpClient.Timeout, _timeProvider);
            using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, call.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw StatusFailure(response);
            }

            var responseContent = await LlmHttpClients.ReadCappedAsync(response.Content, MaxResponseBytes, call.Token)
                ?? throw TooLarge();
            var result = JsonSerializer.Deserialize<ClaudeResponse>(responseContent);

            if (result == null)
                throw new AiServiceException("Failed to parse Claude API response");

            if (result.Usage == null)
                throw new AiServiceException("Claude API response did not contain usage information");

            var content = ClaudeResponseText.Of(result.Content?.Select(x => (x.Type, x.Text)));

            // The cache counts are absent (or null) when the request asked for no caching.
            var answer = Response(
                content,
                result.Model,
                result.StopReason,
                result.Usage.InputTokens,
                result.Usage.OutputTokens,
                result.Usage.CacheReadInputTokens ?? 0,
                result.Usage.CacheCreationInputTokens ?? 0);

            return request.UsesTools ? ClaudeTools.WithCalls(answer, responseContent) : answer;
        }
        catch (Exception ex) when (Failure(ex, cancellationToken) is { } failure)
        {
            throw failure;
        }
    }

    public bool SupportsTools(LlmTier tier = LlmTier.Default)
    {
        return ClaudeTools.AreSupportedBy(_model);
    }

    public async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var updates = ReadStreamAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (await MoveNextAsync(updates, cancellationToken))
        {
            yield return updates.Current;
        }
    }

    // The whole stream, reading included, must finish within the client's timeout, as a completion must.
    private async IAsyncEnumerable<LlmStreamUpdate> ReadStreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var httpRequest = CreateRequest(request, stream: true);
        using var deadline = new CancellationTokenSource(_httpClient.Timeout, _timeProvider);
        using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, call.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw StatusFailure(response);
        }

        var answer = new ClaudeStreamAnswer("Claude API", new LlmStreamText(MaxResponseBytes, TooLarge), request.UsesTools);
        await foreach (var data in LlmEventStream.ReadAsync(response.Content, MaxResponseBytes, TooLarge, call.Token))
        {
            using var document = JsonDocument.Parse(data);
            var delta = answer.Read(document.RootElement);
            if (delta.Length > 0)
            {
                yield return new LlmStreamUpdate { Delta = delta };
            }

            if (answer.CompletedCall is { } toolCall)
            {
                yield return new LlmStreamUpdate { ToolCall = toolCall };
            }

            if (answer.IsComplete)
            {
                var usage = LlmStreamUsage.OrEstimated(
                    request,
                    answer.Characters,
                    answer.InputTokens,
                    answer.OutputTokens,
                    answer.CacheReadInputTokens + answer.CacheWriteInputTokens);

                yield return new LlmStreamUpdate
                {
                    Completion = answer.WithCalls(Response(
                        answer.Text,
                        answer.Model ?? _model,
                        answer.StopReason,
                        usage.InputTokens,
                        usage.OutputTokens,
                        answer.CacheReadInputTokens,
                        answer.CacheWriteInputTokens)) with
                    { UsageEstimated = usage.Estimated }
                };

                yield break;
            }
        }

        throw new LlmTransientException("Claude API ended the answer before it was complete.");
    }

    private static async Task<bool> MoveNextAsync(IAsyncEnumerator<LlmStreamUpdate> updates, CancellationToken cancellationToken)
    {
        try
        {
            return await updates.MoveNextAsync();
        }
        catch (Exception ex) when (Failure(ex, cancellationToken) is { } failure)
        {
            throw failure;
        }
    }

    // The failure as Beacon reports it, or null when it stands as it is (the caller's cancellation, Beacon's own failure).
    private static AiServiceException? Failure(Exception exception, CancellationToken cancellationToken)
    {
        return exception switch
        {
            OperationCanceledException when cancellationToken.IsCancellationRequested => null,
            // The caller's token is not cancelled, so the client's own timeout ended the request.
            OperationCanceledException => new LlmTransientException("Claude API did not answer in time.", null, exception),
            HttpRequestException { StatusCode: null } or IOException =>
                new LlmTransientException("Claude API could not be reached.", null, exception),
            AiServiceException => null,
            // Beacon's wording and the failure's type and code only: a message can quote the response.
            _ => new AiServiceException($"Claude API request failed ({FailureCodes.Describe(exception)}).", exception)
        };
    }

    private HttpRequestMessage CreateRequest(LlmRequest request, bool stream)
    {
        LlmToolSupport.Require(this, request);

        var messages = request.Messages
            .Select(m => new
            {
                role = m.Role == ConversationRole.User ? "user" : "assistant",
                content = MessageContent(m)
            })
            .ToList();

        var requestBody = new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["messages"] = request.UsesTools ? ClaudeTools.Messages(request, cacheBreakpoints: true) : messages,
            ["max_tokens"] = request.MaxTokens
        };

        // A request without a system prompt (the connection test) gets no system field: the API refuses a null one.
        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            requestBody["system"] = request.SystemPrompt;
        }

        // A model that refuses sampling parameters gets no temperature at all, not a null one (ClaudeSampling).
        if (ClaudeSampling.AcceptsTemperature(_model))
        {
            requestBody["temperature"] = request.Temperature;
        }

        if (request.Tools.Count > 0)
        {
            requestBody["tools"] = ClaudeTools.Definitions(request);
        }

        if (stream)
        {
            requestBody["stream"] = true;
        }

        // Headers are set per request, never on the client: the client may be shared.
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, MessagesUri)
        {
            Content = JsonContent.Create(requestBody)
        };
        httpRequest.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
        httpRequest.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);

        return httpRequest;
    }

    // A cache read costs a tenth of the input price, a cache write a quarter more.
    private Beacon.Core.Models.Ai.LlmResponse Response(
        string content,
        string model,
        string? stopReason,
        int inputTokens,
        int outputTokens,
        int cacheReadTokens,
        int cacheWriteTokens)
    {
        var price = Pricing(_model);
        var (inputCostPerMillion, outputCostPerMillion) = price ?? (DefaultInputCostPerMillionTokens, DefaultOutputCostPerMillionTokens);
        var cost = (inputTokens / 1_000_000m) * inputCostPerMillion
            + (outputTokens / 1_000_000m) * outputCostPerMillion
            + (cacheReadTokens / 1_000_000m) * inputCostPerMillion * 0.1m
            + (cacheWriteTokens / 1_000_000m) * inputCostPerMillion * 1.25m;

        return new Beacon.Core.Models.Ai.LlmResponse
        {
            Content = content,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            Cost = cost,
            PriceEstimated = price is null,
            Model = model,
            PromptCacheHit = cacheReadTokens > 0,
            Truncated = stopReason == "max_tokens",
            CacheReadInputTokens = cacheReadTokens,
            CacheWriteInputTokens = cacheWriteTokens
        };
    }

    private static AiServiceException TooLarge()
    {
        return new AiServiceException($"Claude API returned a response larger than {MaxResponseBytes} bytes.");
    }

    // This provider does not retry: the request queue retries a transient failure (408, 429, 5xx and Anthropic's 529
    // overloaded), waiting as long as retry-after asks. The failure names the status only, never the response body.
    private AiServiceException StatusFailure(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var message = $"Claude API returned HTTP {status}.";
        if (status is not (408 or 429 or >= 500 and <= 599))
        {
            return new AiServiceException(message);
        }

        return new LlmTransientException(message, RetryAfter(response));
    }

    // An HTTP date is measured against the provider's clock; a date already past asks for no wait.
    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var wait = date - _timeProvider.GetUtcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static (decimal Input, decimal Output)? Pricing(string model)
    {
        foreach (var (name, input, output) in ModelPricing)
        {
            if (model.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                return (input, output);
            }
        }

        return null;
    }

    private class ClaudeResponse
    {
        [JsonPropertyName("model")]
        public string Model { get; set; } = null!;

        [JsonPropertyName("content")]
        public List<ContentBlock>? Content { get; set; }

        [JsonPropertyName("usage")]
        public UsageInfo? Usage { get; set; }

        [JsonPropertyName("stop_reason")]
        public string? StopReason { get; set; }
    }

    private class ContentBlock
    {
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }

    private class UsageInfo
    {
        [JsonPropertyName("input_tokens")]
        public int InputTokens { get; set; }

        [JsonPropertyName("output_tokens")]
        public int OutputTokens { get; set; }

        [JsonPropertyName("cache_read_input_tokens")]
        public int? CacheReadInputTokens { get; set; }

        [JsonPropertyName("cache_creation_input_tokens")]
        public int? CacheCreationInputTokens { get; set; }
    }

    // A message marked as a cache breakpoint goes as one text block carrying an ephemeral cache point (the prompt up to and
    // including it becomes a cacheable prefix); any other message keeps the plain string it always was.
    private static object MessageContent(ChatMessage message)
    {
        if (!message.CacheBreakpoint)
        {
            return message.Content;
        }

        return new[]
        {
            new
            {
                type = "text",
                text = message.Content,
                cache_control = new { type = "ephemeral" }
            }
        };
    }

    public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
    {
        // Approximate token count using Claude's estimation
        // ~4 characters per token as rough estimate
        var estimatedTokens = text.Length / 4;
        return Task.FromResult(new TokenCount(estimatedTokens));
    }
}
