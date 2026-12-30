using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// The APIs of OpenAI and of Azure OpenAI deployments, over plain HTTP: Chat Completions, and the Responses API
/// (<see cref="OpenAiResponses"/>) for what a model answers only there or answers better there (<see cref="OpenAiTools"/>).
/// To Chat Completions it sends the request the vendor SDKs sent before (OpenAI: <c>max_completion_tokens</c>; Azure:
/// <c>max_tokens</c> at a pinned API version). It retries like their default policy: up to <see cref="MaxRetries"/> times
/// on 408, 429, 5xx and transport failures, waiting as the service asks (<c>retry-after-ms</c> / <c>Retry-After</c>, up
/// to <see cref="MaxRetryAfter"/>) or with exponential backoff. Each attempt, sending and reading the body, must finish within the attempt timeout (by default
/// the clients' <see cref="LlmHttpClients.Timeout"/>); one that does not is not retried. This provider is its own retry
/// layer: a status it stopped retrying surfaces as an <see cref="HttpRequestException"/> carrying the status, and a
/// connection failure still failing after its retries, or a timeout, as a plain <see cref="AiServiceException"/> (the
/// failure kept as its inner exception) that the request queue does not retry again and that is never mistaken for the
/// caller's cancellation. A streamed completion follows the same rules until its first update: an attempt then covers the
/// whole stream, and nothing is retried once text has been handed over. The Responses API reports an overload or a rate
/// limit inside its answer: that is a <see cref="LlmTransientException"/>, which the request queue retries. A failure names
/// the provider, the HTTP status and the error code only: never the response body, the request or the key.
/// </summary>
internal sealed partial class OpenAiCompatibleProvider : ILlmProvider
{
    /// <summary>The Azure OpenAI API version: the default of the Azure SDK Beacon used before (Azure.AI.OpenAI 2.1.0).</summary>
    internal const string AzureApiVersion = "2024-10-21";

    internal const int MaxRetries = 3;

    internal const long MaxResponseBytes = LlmHttpClients.MaxResponseBytes;

    internal static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

    private const long MaxErrorBytes = 64 * 1024;

    private const string StreamEnd = "[DONE]";

    // The reasons a turn ends on its own. After any other (the token limit, a content filter) a tool call may be cut off.
    private static readonly string[] FinishedReasons = ["tool_calls", "stop", "function_call"];

    private static readonly TimeSpan ErrorBodyTimeout = TimeSpan.FromSeconds(10);

    private const decimal DefaultInputCostPerMillionTokens = 5.00m;

    private const decimal DefaultOutputCostPerMillionTokens = 15.00m;

    private static readonly Uri OpenAiChatCompletionsUri = new("https://api.openai.com/v1/chat/completions");

    private static readonly Uri OpenAiResponsesUri = new("https://api.openai.com/v1/responses");

    private static readonly TimeSpan BaseRetryDelay = TimeSpan.FromMilliseconds(800);

    // Matched by prefix in this order.
    private static readonly (string Prefix, decimal Input, decimal Output)[] OpenAiPricing =
    [
        ("gpt-6.2-astra", 8.00m, 40.00m),
        ("gpt-6.2-sol", 2.00m, 10.00m),
        ("gpt-6.1-terra", 1.00m, 5.00m),
        ("gpt-6-luna", 0.10m, 0.50m),
        ("gpt-4o-mini", 0.15m, 0.60m),
        ("gpt-4o", 5.00m, 15.00m),
        ("gpt-4-turbo", 10.00m, 30.00m),
        ("gpt-3.5-turbo", 0.50m, 1.50m)
    ];

    private readonly HttpClient _httpClient;
    private readonly bool _isAzure;
    private readonly Uri _requestUri;
    private readonly Uri _responsesUri;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _attemptTimeout;
    private readonly OpenAiToolMode _toolMode;

    private OpenAiCompatibleProvider(
        HttpClient httpClient,
        bool isAzure,
        Uri requestUri,
        Uri responsesUri,
        string apiKey,
        string model,
        Func<TimeSpan, CancellationToken, Task>? delay,
        TimeProvider? timeProvider,
        TimeSpan? attemptTimeout)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrEmpty(apiKey);
        ArgumentException.ThrowIfNullOrEmpty(model);

        _httpClient = httpClient;
        _isAzure = isAzure;
        _requestUri = requestUri;
        _responsesUri = responsesUri;
        _apiKey = apiKey;
        _model = model;
        _toolMode = OpenAiTools.ModeOf(model, isAzure);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _attemptTimeout = attemptTimeout ?? LlmHttpClients.Timeout;
        _delay = delay ?? ((wait, cancellationToken) => Task.Delay(wait, _timeProvider, cancellationToken));
    }

    /// <summary>The model (OpenAI) or deployment (Azure) the provider was built for.</summary>
    internal string Model => _model;

    internal bool IsAzure => _isAzure;

    /// <summary>Where a Chat Completions request goes.</summary>
    internal Uri RequestUri => _requestUri;

    /// <summary>Where a Responses API request goes.</summary>
    internal Uri ResponsesUri => _responsesUri;

    private string DisplayName => _isAzure ? "Azure OpenAI" : "OpenAI";

    public static OpenAiCompatibleProvider ForOpenAi(
        HttpClient httpClient,
        string apiKey,
        string model,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeProvider? timeProvider = null,
        TimeSpan? attemptTimeout = null)
    {
        return new OpenAiCompatibleProvider(httpClient, isAzure: false, OpenAiChatCompletionsUri, OpenAiResponsesUri, apiKey, model, delay, timeProvider, attemptTimeout);
    }

    public static OpenAiCompatibleProvider ForAzure(
        HttpClient httpClient,
        string endpoint,
        string apiKey,
        string deployment,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeProvider? timeProvider = null,
        TimeSpan? attemptTimeout = null,
        bool allowInsecureEndpoint = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(deployment);

        // Escaping leaves a dot segment as it is, and the URI would then drop or climb a path segment.
        if (deployment is "." or "..")
        {
            throw new ArgumentException("The Azure OpenAI deployment name cannot be a dot segment.", nameof(deployment));
        }

        // The Responses API takes the deployment as the model, and the v1 API no version.
        return new OpenAiCompatibleProvider(
            httpClient,
            isAzure: true,
            AzureUri(endpoint, $"deployments/{Uri.EscapeDataString(deployment)}/chat/completions", $"api-version={AzureApiVersion}", allowInsecureEndpoint),
            AzureUri(endpoint, "v1/responses", null, allowInsecureEndpoint),
            apiKey,
            deployment,
            delay,
            timeProvider,
            attemptTimeout);
    }

    public async Task<Beacon.Core.Models.Ai.LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        var body = RequestBody(request, stream: false);
        var usesResponses = UsesResponses(request);
        var answer = await SendWithRetriesAsync(() => SendOnceAsync(body, usesResponses, cancellationToken), cancellationToken);

        return usesResponses ? ResponsesCompletion(request, answer) : Completion(answer);
    }

    public async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var body = RequestBody(request, stream: true);

        await using var updates = await SendWithRetriesAsync(() => OpenStreamOnceAsync(request, body, cancellationToken), cancellationToken);
        do
        {
            yield return updates.Current;
        }
        while (await ContinueAsync(updates, cancellationToken));
    }

    public bool SupportsTools(LlmTier tier = LlmTier.Default)
    {
        return _toolMode != OpenAiToolMode.None;
    }

    private bool UsesResponses(LlmRequest request)
    {
        return _toolMode == OpenAiToolMode.ResponsesOnly || (_toolMode == OpenAiToolMode.Responses && request.UsesTools);
    }

    private async Task<T> SendWithRetriesAsync<T>(Func<Task<Attempt<T>>> sendOnce, CancellationToken cancellationToken)
        where T : class
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Attempt<T> result;
            try
            {
                result = await sendOnce();
            }
            catch (Exception ex) when (IsTransportFailure(ex) && !cancellationToken.IsCancellationRequested)
            {
                if (attempt >= MaxRetries)
                {
                    throw new AiServiceException($"{DisplayName} could not be reached.", ex);
                }

                await _delay(BackoffDelay(attempt), cancellationToken);
                continue;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The caller's token is not cancelled, so the client's own timeout ended the attempt.
                throw new AiServiceException($"{DisplayName} did not answer in time.", ex);
            }

            if (result.Succeeded)
            {
                return result.Result;
            }

            if (attempt < MaxRetries && IsRetryableStatus(result.Status) && RetryDelay(result.RequestedDelay, attempt) is { } delay)
            {
                await _delay(delay, cancellationToken);
                continue;
            }

            throw new HttpRequestException(FailureMessage(result.Status, result.ErrorCode), null, result.Status);
        }
    }

    public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
    {
        // ~4 characters per token as rough estimate
        var estimatedTokens = text.Length / 4;
        return Task.FromResult(new TokenCount(estimatedTokens));
    }

    internal static bool IsRetryableStatus(HttpStatusCode status)
    {
        return status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;
    }

    private static Uri AzureUri(string endpoint, string path, string? parameter, bool allowInsecureEndpoint)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        var endpointUri = new Uri(endpoint);
        if (endpointUri.Scheme != Uri.UriSchemeHttps && endpointUri.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("The Azure OpenAI endpoint must be an absolute http or https URI.", nameof(endpoint));
        }

        // The key and every prompt travel to this endpoint: plain http only to a loopback host or where the host allows it.
        if (!LlmEndpointRule.IsAllowed(endpointUri, allowInsecureEndpoint))
        {
            throw new ArgumentException(LlmEndpointRule.Message, nameof(endpoint));
        }

        // Credentials in the endpoint would travel in every request URI; the key goes in its own header.
        if (endpointUri.UserInfo.Length > 0)
        {
            throw new ArgumentException("The Azure OpenAI endpoint must not contain user information.", nameof(endpoint));
        }

        var basePath = endpointUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var query = string.Join('&', new[] { endpointUri.Query.TrimStart('?'), parameter }.Where(x => !string.IsNullOrEmpty(x)));

        return new Uri($"{basePath}/openai/{path}{(query.Length > 0 ? "?" : string.Empty)}{query}");
    }

    private static bool IsTransportFailure(Exception exception)
    {
        return exception is HttpRequestException { StatusCode: null } or IOException;
    }

    private static TimeSpan BackoffDelay(int attempt)
    {
        var jitter = 0.8 + (Random.Shared.NextDouble() * 0.4);
        return BaseRetryDelay * (1 << attempt) * jitter;
    }

    // The wait the service asked for, or backoff when it asked for none; null when it asked for longer than the cap.
    private static TimeSpan? RetryDelay(TimeSpan? requested, int attempt)
    {
        if (requested is null)
        {
            return BackoffDelay(attempt);
        }

        return requested <= MaxRetryAfter ? requested : null;
    }

    private static string? StringOf(JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    // The choice's tool calls: whole under "message", in parts under "delta".
    private static IEnumerable<JsonElement> ToolCallsOf(JsonElement choice, string property)
    {
        if (choice.ValueKind != JsonValueKind.Object
            || !choice.TryGetProperty(property, out var message)
            || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("tool_calls", out var calls)
            || calls.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return calls.EnumerateArray();
    }

    private static JsonElement FunctionOf(JsonElement call)
    {
        return call.ValueKind == JsonValueKind.Object && call.TryGetProperty("function", out var function) ? function : default;
    }

    // The choice's text: under "message" in a whole completion, under "delta" in a streamed chunk.
    private static string ContentOf(JsonElement choice, string property)
    {
        if (choice.ValueKind != JsonValueKind.Object
            || !choice.TryGetProperty(property, out var message)
            || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("content", out var content))
        {
            return string.Empty;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString() ?? string.Empty;
        }

        // Content parts: the SDK read the first part's text.
        if (content.ValueKind == JsonValueKind.Array
            && content.GetArrayLength() > 0
            && content[0].ValueKind == JsonValueKind.Object
            && content[0].TryGetProperty("text", out var text)
            && text.ValueKind == JsonValueKind.String)
        {
            return text.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static int TokenCountOf(JsonElement usage, string name)
    {
        return ReportedCountOf(usage, name) ?? 0;
    }

    private static int? ReportedCountOf(JsonElement usage, string name)
    {
        return usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count)
            ? count
            : null;
    }

    // One attempt under its own deadline: HttpClient's timeout stops at the response headers, so the body read needs one too.
    private async Task<Attempt<byte[]>> SendOnceAsync(byte[] body, bool usesResponses, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_attemptTimeout, _timeProvider);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        return await WithinAttemptAsync(() => SendAndReadAsync(body, usesResponses, attempt.Token, cancellationToken), timeout, cancellationToken);
    }

    // One attempt at a stream, up to its first update: until then a failure is an attempt's failure and may be retried.
    private async Task<Attempt<IAsyncEnumerator<LlmStreamUpdate>>> OpenStreamOnceAsync(
        LlmRequest request,
        byte[] body,
        CancellationToken cancellationToken)
    {
        var refusal = new StreamRefusal();
        var updates = ReadStreamAsync(request, body, refusal, cancellationToken).GetAsyncEnumerator(cancellationToken);
        var opened = false;
        try
        {
            opened = await updates.MoveNextAsync();

            return opened ? new Attempt<IAsyncEnumerator<LlmStreamUpdate>>(HttpStatusCode.OK, updates, null, null) : refusal.Attempt;
        }
        finally
        {
            if (!opened)
            {
                await updates.DisposeAsync();
            }
        }
    }

    // Text was already handed over, so a failure is final.
    private async Task<bool> ContinueAsync(IAsyncEnumerator<LlmStreamUpdate> updates, CancellationToken cancellationToken)
    {
        try
        {
            return await updates.MoveNextAsync();
        }
        catch (Exception ex) when (IsTransportFailure(ex) && !cancellationToken.IsCancellationRequested)
        {
            throw new AiServiceException($"{DisplayName} ended the answer before it was complete.", ex);
        }
    }

    // Ends without an update, with the refusal set, when the service answers with a failure status.
    private async IAsyncEnumerable<LlmStreamUpdate> ReadStreamAsync(
        LlmRequest completionRequest,
        byte[] body,
        StreamRefusal refusal,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_attemptTimeout, _timeProvider);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var usesResponses = UsesResponses(completionRequest);
        using var request = CreateRequest(body, usesResponses, "text/event-stream");
        using var response = await WithinAttemptAsync(
            () => _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token),
            timeout,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            refusal.Attempt = await WithinAttemptAsync(
                () => RefusedAsync<IAsyncEnumerator<LlmStreamUpdate>>(response, attempt.Token, cancellationToken),
                timeout,
                cancellationToken);

            yield break;
        }

        await using var events = LlmEventStream
            .ReadAsync(response.Content, MaxResponseBytes, TooLarge, attempt.Token)
            .GetAsyncEnumerator(attempt.Token);
        var text = new LlmStreamText(MaxResponseBytes, TooLarge);
        if (usesResponses)
        {
            var answer = new OpenAiResponsesAnswer(DisplayName, text, completionRequest.UsesTools);
            while (!answer.IsComplete
                && await WithinAttemptAsync(() => events.MoveNextAsync().AsTask(), timeout, cancellationToken)
                && events.Current != StreamEnd)
            {
                using var document = Parse(Encoding.UTF8.GetBytes(events.Current));
                if (answer.ReadEvent(document.RootElement) is { } update)
                {
                    yield return update;
                }
            }

            if (!answer.IsComplete)
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded);
            }

            yield return new LlmStreamUpdate { Completion = ResponsesCompletion(completionRequest, answer) };
            yield break;
        }

        var answered = false;
        string? finishReason = null;
        var calls = new SortedDictionary<int, ToolCallParts>();
        int? inputTokens = null;
        int? outputTokens = null;
        while (await WithinAttemptAsync(() => events.MoveNextAsync().AsTask(), timeout, cancellationToken))
        {
            if (events.Current == StreamEnd)
            {
                if (!answered)
                {
                    throw new AiServiceException($"{DisplayName} response did not contain a completion.");
                }

                // Usage is asked for (stream_options); without it the counts are estimated, rather than failing a whole answer.
                var toolCalls = calls.Values
                    .Select(x => ToolCall(x.Id, x.Name, x.Arguments.ToString()))
                    .ToList();
                var characters = text.Length + LlmStreamUsage.CharactersOf(toolCalls);
                var counted = LlmStreamUsage.OrEstimated(completionRequest, characters, inputTokens, outputTokens);
                foreach (var call in toolCalls)
                {
                    yield return new LlmStreamUpdate { ToolCall = call };
                }

                yield return new LlmStreamUpdate
                {
                    Completion = Response(text.ToString(), counted.InputTokens, counted.OutputTokens, finishReason, toolCalls) with { UsageEstimated = counted.Estimated }
                };
                yield break;
            }

            using var document = Parse(Encoding.UTF8.GetBytes(events.Current));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            {
                throw new AiServiceException(ErrorCodeOf(root) is { } code
                    ? $"{DisplayName} failed while answering ({code})."
                    : $"{DisplayName} failed while answering.");
            }

            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                inputTokens = ReportedCountOf(usage, "prompt_tokens") ?? inputTokens;
                outputTokens = ReportedCountOf(usage, "completion_tokens") ?? outputTokens;
            }

            // The usage chunk, and Azure's prompt filter results, carry no choice.
            if (!root.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                continue;
            }

            answered = true;
            finishReason = StringOf(choices[0], "finish_reason") ?? finishReason;
            foreach (var part in ToolCallsOf(choices[0], "delta"))
            {
                AddPart(calls, part, text);
            }

            var delta = ContentOf(choices[0], "delta");
            if (delta.Length > 0)
            {
                text.Append(delta);

                yield return new LlmStreamUpdate { Delta = delta };
            }
        }

        throw new HttpIOException(HttpRequestError.ResponseEnded);
    }

    private async Task<T> WithinAttemptAsync<T>(Func<Task<T>> work, CancellationTokenSource timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await work();
        }
        catch (Exception ex) when ((ex is OperationCanceledException or IOException or HttpRequestException)
            && timeout.IsCancellationRequested
            && !cancellationToken.IsCancellationRequested)
        {
            throw new AiServiceException(
                $"{DisplayName} did not answer within {_attemptTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.",
                new TimeoutException("The attempt timeout elapsed."));
        }
    }

    private async Task<Attempt<byte[]>> SendAndReadAsync(byte[] body, bool usesResponses, CancellationToken cancellationToken, CancellationToken callerToken)
    {
        using var request = CreateRequest(body, usesResponses, "application/json");
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            var completion = await LlmHttpClients.ReadCappedAsync(response.Content, MaxResponseBytes, cancellationToken)
                ?? throw TooLarge();

            return new Attempt<byte[]>(response.StatusCode, completion, null, null);
        }

        return await RefusedAsync<byte[]>(response, cancellationToken, callerToken);
    }

    private async Task<Attempt<T>> RefusedAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken, CancellationToken callerToken)
        where T : class
    {
        return new Attempt<T>(response.StatusCode, null, RequestedDelay(response), await ErrorCodeAsync(response.Content, cancellationToken, callerToken));
    }

    private AiServiceException TooLarge()
    {
        return new AiServiceException($"{DisplayName} returned a response larger than {MaxResponseBytes} bytes.");
    }

    private HttpRequestMessage CreateRequest(byte[] body, bool usesResponses, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, usesResponses ? _responsesUri : _requestUri)
        {
            Content = new ByteArrayContent(body)
            {
                Headers = { ContentType = new MediaTypeHeaderValue("application/json") }
            }
        };

        // Set per request, never on the client: the client may be shared.
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (_isAzure)
        {
            request.Headers.TryAddWithoutValidation("api-key", _apiKey);
        }
        else
        {
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_apiKey}");
        }

        return request;
    }

    private byte[] RequestBody(LlmRequest request, bool stream)
    {
        LlmToolSupport.Require(this, request);

        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);
        if (UsesResponses(request))
        {
            OpenAiResponses.WriteRequest(writer, request, _model, _isAzure, stream);
            writer.Flush();

            return buffer.ToArray();
        }

        writer.WriteStartObject();
        writer.WriteString("model", _model);
        writer.WriteStartArray("messages");
        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            WriteMessage(writer, "system", request.SystemPrompt);
        }

        foreach (var message in request.Messages)
        {
            WriteMessage(writer, message);
        }

        writer.WriteEndArray();

        // What each SDK sent: Azure.AI.OpenAI swapped max_completion_tokens for max_tokens. An Azure deployment name
        // need not say its model: only one that names a reasoning model is sent what such a model takes
        // (max_completion_tokens, no temperature); any other deployment gets the request as before.
        var reasoningDeployment = _isAzure && OpenAiSampling.NamesReasoningModel(_model);
        writer.WriteNumber(_isAzure && !reasoningDeployment ? "max_tokens" : "max_completion_tokens", request.MaxTokens);
        if (_isAzure ? !reasoningDeployment : OpenAiSampling.AcceptsTemperature(_model))
        {
            writer.WriteNumber("temperature", request.Temperature);
        }

        if (request.Tools.Count > 0)
        {
            WriteTools(writer, request.Tools);
        }

        // Without include_usage a stream reports no token counts.
        if (stream)
        {
            writer.WriteBoolean("stream", true);
            writer.WriteStartObject("stream_options");
            writer.WriteBoolean("include_usage", true);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.Flush();

        return buffer.ToArray();
    }

    private static void WriteTools(Utf8JsonWriter writer, IReadOnlyList<LlmToolDefinition> tools)
    {
        writer.WriteStartArray("tools");
        foreach (var tool in tools)
        {
            writer.WriteStartObject();
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            writer.WriteString("name", tool.Name);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("parameters");
            tool.ParametersSchema.WriteTo(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteMessage(Utf8JsonWriter writer, ChatMessage message)
    {
        if (message.ToolCallId is { } callId)
        {
            writer.WriteStartObject();
            writer.WriteString("role", "tool");
            writer.WriteString("tool_call_id", callId);
            writer.WriteString("content", message.Content);
            writer.WriteEndObject();

            return;
        }

        if (message.ToolCalls.Count == 0)
        {
            WriteMessage(writer, message.Role == ConversationRole.Assistant ? "assistant" : "user", message.Content);

            return;
        }

        writer.WriteStartObject();
        writer.WriteString("role", "assistant");
        writer.WriteString("content", string.IsNullOrEmpty(message.Content) ? null : message.Content);
        writer.WriteStartArray("tool_calls");
        foreach (var call in message.ToolCalls)
        {
            writer.WriteStartObject();
            writer.WriteString("id", call.Id);
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            writer.WriteString("name", call.Name);
            writer.WriteString("arguments", call.ArgumentsJson);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteMessage(Utf8JsonWriter writer, string role, string content)
    {
        writer.WriteStartObject();
        writer.WriteString("role", role);
        writer.WriteString("content", content);
        writer.WriteEndObject();
    }

    private Beacon.Core.Models.Ai.LlmResponse Completion(byte[] body)
    {
        using var document = Parse(body);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            throw new AiServiceException($"{DisplayName} response did not contain a completion.");
        }

        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            throw new AiServiceException($"{DisplayName} response did not contain usage information.");
        }

        var choice = choices[0];
        var inputTokens = TokenCountOf(usage, "prompt_tokens");
        var outputTokens = TokenCountOf(usage, "completion_tokens");

        var calls = ToolCallsOf(choice, "message")
            .Select(x => ToolCall(StringOf(x, "id"), StringOf(FunctionOf(x), "name"), StringOf(FunctionOf(x), "arguments")))
            .ToList();

        return Response(ContentOf(choice, "message"), inputTokens, outputTokens, StringOf(choice, "finish_reason"), calls);
    }

    private Beacon.Core.Models.Ai.LlmResponse ResponsesCompletion(LlmRequest request, byte[] body)
    {
        using var document = Parse(body);
        var answer = new OpenAiResponsesAnswer(DisplayName, new LlmStreamText(MaxResponseBytes, TooLarge), request.UsesTools);
        answer.ReadWhole(document.RootElement);

        return ResponsesCompletion(request, answer);
    }

    // The API may leave the usage of an incomplete answer out: a missing count is estimated, whole or streamed.
    private Beacon.Core.Models.Ai.LlmResponse ResponsesCompletion(LlmRequest request, OpenAiResponsesAnswer answer)
    {
        var counted = LlmStreamUsage.OrEstimated(request, answer.Characters, answer.InputTokens, answer.OutputTokens);

        return Response(answer.Text, counted.InputTokens, counted.OutputTokens, finishReason: null, [.. answer.Calls]) with
        {
            Truncated = answer.Truncated,
            UsageEstimated = counted.Estimated,
            ProviderContent = answer.Calls.Count > 0
                ? new LlmProviderContent(OpenAiResponses.ContentFormat(_isAzure), answer.ItemsJson)
                : null
        };
    }

    // A streamed call: the first part carries its id and name, every part a piece of its arguments.
    private void AddPart(SortedDictionary<int, ToolCallParts> calls, JsonElement part, LlmStreamText text)
    {
        if (part.ValueKind != JsonValueKind.Object
            || !part.TryGetProperty("index", out var position)
            || position.ValueKind != JsonValueKind.Number
            || !position.TryGetInt32(out var index))
        {
            throw UnreadableCall();
        }

        if (!calls.TryGetValue(index, out var call))
        {
            call = new ToolCallParts();
            calls.Add(index, call);
            text.CountCall();
        }

        // What is kept is counted, not the JSON around it: how the service splits a call never decides whether it fits.
        if (call.Id is null && StringOf(part, "id") is { } id)
        {
            text.Count(id);
            call.Id = id;
        }

        if (call.Name is null && StringOf(FunctionOf(part), "name") is { } name)
        {
            text.Count(name);
            call.Name = name;
        }

        if (StringOf(FunctionOf(part), "arguments") is { } arguments)
        {
            text.Count(arguments);
            call.Arguments.Append(arguments);
        }
    }

    private LlmToolCall ToolCall(string? id, string? name, string? arguments)
    {
        // Left out, it would read as an answer that called nothing.
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
        {
            throw UnreadableCall();
        }

        return new LlmToolCall(id, name, string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
    }

    private AiServiceException UnreadableCall()
    {
        return new AiServiceException($"{DisplayName} returned a tool call that could not be read.");
    }

    private Beacon.Core.Models.Ai.LlmResponse Response(
        string content,
        int inputTokens,
        int outputTokens,
        string? finishReason,
        List<LlmToolCall> calls)
    {
        var (inputCostPerMillion, outputCostPerMillion) = Pricing();

        return new Beacon.Core.Models.Ai.LlmResponse
        {
            Content = content,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            Cost = (inputTokens / 1_000_000m * inputCostPerMillion) + (outputTokens / 1_000_000m * outputCostPerMillion),
            Model = _model,
            PromptCacheHit = false,
            Truncated = calls.Count > 0 ? !FinishedReasons.Contains(finishReason) : finishReason == "length",
            ToolCalls = calls.Count > 0 ? calls : Array.Empty<LlmToolCall>()
        };
    }

    private JsonDocument Parse(byte[] body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            // The parser's message can quote the body; none of it goes into the exception.
            throw new AiServiceException($"{DisplayName} returned a response that could not be read.");
        }
    }

    private (decimal Input, decimal Output) Pricing()
    {
        if (_isAzure)
        {
            return (DefaultInputCostPerMillionTokens, DefaultOutputCostPerMillionTokens);
        }

        foreach (var (prefix, input, output) in OpenAiPricing)
        {
            if (_model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (input, output);
            }
        }

        return (DefaultInputCostPerMillionTokens, DefaultOutputCostPerMillionTokens);
    }

    private TimeSpan? RequestedDelay(HttpResponseMessage response)
    {
        // A negative, NaN or unreadable retry-after-ms is ignored; one past the cap (infinity included) is a wait too long.
        if (response.Headers.TryGetValues("retry-after-ms", out var values)
            && double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds)
            && milliseconds >= 0)
        {
            return milliseconds <= MaxRetryAfter.TotalMilliseconds ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.MaxValue;
        }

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

    // The provider's error code when it is a plain token such as invalid_api_key; never the error message. The status is
    // already known, so a body that cannot be read, or not within ErrorBodyTimeout or the attempt timeout, only means the
    // failure carries no code: only the caller's cancellation ends the attempt here.
    private async Task<string?> ErrorCodeAsync(HttpContent content, CancellationToken cancellationToken, CancellationToken callerToken)
    {
        using var timeout = new CancellationTokenSource(ErrorBodyTimeout, _timeProvider);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var body = await LlmHttpClients.ReadCappedAsync(content, MaxErrorBytes, read.Token);
            if (body is null)
            {
                return null;
            }

            using var document = JsonDocument.Parse(body);

            return ErrorCodeOf(document.RootElement);
        }
        catch (Exception ex) when ((ex is JsonException or OperationCanceledException or IOException or HttpRequestException)
            && !callerToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static string? ErrorCodeOf(JsonElement root)
    {
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error) ? CodeOf(error) : null;
    }

    /// <summary>The error's code when it is a plain token; anything else could be the service's text.</summary>
    internal static string? CodeOf(JsonElement error)
    {
        return StringOf(error, "code") is { } token && ErrorCodeToken().IsMatch(token) ? token : null;
    }

    private string FailureMessage(HttpStatusCode status, string? errorCode)
    {
        return errorCode is null
            ? $"{DisplayName} returned HTTP {(int)status}."
            : $"{DisplayName} returned HTTP {(int)status} ({errorCode}).";
    }

    [GeneratedRegex("^[a-z0-9_.\\-]{1,64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex ErrorCodeToken();

    private readonly record struct Attempt<T>(HttpStatusCode Status, T? Result, TimeSpan? RequestedDelay, string? ErrorCode)
        where T : class
    {
        [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(Result))]
        public bool Succeeded => Result is not null;
    }

    private sealed class ToolCallParts
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public StringBuilder Arguments { get; } = new();
    }

    // Carries a failure status out of the stream's iterator, which can only yield updates.
    private sealed class StreamRefusal
    {
        public Attempt<IAsyncEnumerator<LlmStreamUpdate>> Attempt { get; set; }
    }
}
