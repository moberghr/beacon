using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime.EventStreams.Internal;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Helpers;
using Beacon.Core.Models.Ai;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// An LLM provider on AWS Bedrock. Disposing it retires it: its client is disposed once the calls already sending on it
/// have ended, and a call that starts afterwards is refused, so a replaced configuration's client and credentials are
/// not used again.
/// </summary>
public class BedrockProvider : ILlmProvider, IDisposable
{
    /// <summary>The largest response body the provider reads (8 MiB, as the HTTP providers); a larger one fails the call.</summary>
    internal const long MaxResponseBytes = 8 * 1024 * 1024;

    /// <summary>Why a call on a provider that was disposed (replaced by a new configuration) is refused.</summary>
    internal const string RetiredMessage = "The AWS Bedrock provider was replaced by a new LLM configuration. Try again.";

    /// <summary>
    /// How long a whole streamed answer may take, as the client's timeout for a completion: the SDK's own timeout ends once
    /// the response's headers have arrived.
    /// </summary>
    internal static readonly TimeSpan StreamTimeout = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions ResponseJson = new() { PropertyNameCaseInsensitive = true };

    private readonly IAmazonBedrockRuntime _client;
    private readonly string _modelId;
    private readonly Amazon.Runtime.AWSCredentials? _explicitCredentials;
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly object _lifetime = new();
    private int _callsInFlight;
    private bool _retired;
    private bool _clientDisposed;
    // What a model without a price below is recorded at, marked as an estimate (LlmResponse.PriceEstimated).
    private static readonly (decimal Input, decimal Output) DefaultPrice = (3.00m, 15.00m);

    private readonly Dictionary<string, (decimal input, decimal output)> _pricing = new()
    {
        // Claude 5.x pricing (per million tokens), matched whatever the geo prefix
        ["claude-opus-5-5"] = (4.00m, 20.00m),
        ["claude-sonnet-5-5"] = (2.00m, 10.00m),
        ["claude-haiku-5-5"] = (0.10m, 0.50m),
        ["claude-fable-5-2"] = (8.00m, 40.00m),

        // Mistral Large 3 and DeepSeek V3.2 (US on-demand rates; other regions differ slightly)
        ["mistral-large-3"] = (0.50m, 1.50m),
        ["deepseek.v3.2"] = (0.62m, 1.85m),

        // Claude Sonnet 4.5 pricing (per million tokens)
        ["anthropic.claude-sonnet-4-5"] = (3.00m, 15.00m),
        ["us.anthropic.claude-sonnet-4-5"] = (3.00m, 15.00m),
        ["eu.anthropic.claude-sonnet-4-5"] = (3.00m, 15.00m),

        // Claude 3.5 Sonnet pricing (per million tokens)
        ["anthropic.claude-3-5-sonnet"] = (3.00m, 15.00m),
        ["us.anthropic.claude-3-5-sonnet"] = (3.00m, 15.00m),

        // Claude 3.5 Haiku pricing
        ["anthropic.claude-3-5-haiku"] = (0.80m, 4.00m),
        ["us.anthropic.claude-3-5-haiku"] = (0.80m, 4.00m),

        // Claude 3 Opus pricing
        ["anthropic.claude-3-opus"] = (15.00m, 75.00m),
        ["us.anthropic.claude-3-opus"] = (15.00m, 75.00m),

        // Claude 3 Sonnet pricing
        ["anthropic.claude-3-sonnet"] = (3.00m, 15.00m),
        ["us.anthropic.claude-3-sonnet"] = (3.00m, 15.00m),

        // Claude 3 Haiku pricing
        ["anthropic.claude-3-haiku"] = (0.25m, 1.25m),
        ["us.anthropic.claude-3-haiku"] = (0.25m, 1.25m),

        // Meta Llama 3.1 pricing
        ["meta.llama3-1-405b"] = (2.65m, 3.50m),
        ["meta.llama3-1-70b"] = (0.99m, 0.99m),
        ["meta.llama3-1-8b"] = (0.22m, 0.22m)
    };

    public BedrockProvider(string region, string modelId)
    {
        ArgumentNullException.ThrowIfNullOrWhiteSpace(region);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(modelId);

        _client = CreateClient(null, CreateConfig(region));
        _modelId = modelId;
    }

    public BedrockProvider(string accessKey, string secretKey, string region, string modelId)
    {
        ArgumentNullException.ThrowIfNullOrWhiteSpace(accessKey);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(secretKey);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(region);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(modelId);

        _explicitCredentials = new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey);
        _client = CreateClient(_explicitCredentials, CreateConfig(region));
        _modelId = modelId;
    }

    public BedrockProvider(string accessKey, string secretKey, string sessionToken, string region, string modelId)
    {
        ArgumentNullException.ThrowIfNullOrWhiteSpace(accessKey);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(secretKey);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(sessionToken);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(region);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(modelId);

        try
        {
            _explicitCredentials = new Amazon.Runtime.SessionAWSCredentials(accessKey, secretKey, sessionToken);
            _client = CreateClient(_explicitCredentials, CreateConfig(region));
            _modelId = modelId;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to initialize the AWS Bedrock client ({FailureCodes.Describe(ex)}).", ex);
        }
    }

    internal BedrockProvider(IAmazonBedrockRuntime client, string modelId, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNullOrWhiteSpace(modelId);

        _timeProvider = timeProvider ?? TimeProvider.System;
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _modelId = modelId;
    }

    /// <summary>The static credentials the client was built with; null when it uses the default AWS credential chain.</summary>
    internal Amazon.Runtime.AWSCredentials? ExplicitCredentials => _explicitCredentials;

    /// <summary>The model id the client was built for.</summary>
    internal string ModelId => _modelId;

    // The SDK does not retry (MaxErrorRetry = 0): the request queue is the one retry layer, and TransientFailure tells it
    // which failures may pass. The client's retry policy (ClockSkewRetryPolicy, see CreateClient) only re-signs and sends
    // once more a request refused because the local clock is off.
    internal static AmazonBedrockRuntimeConfig CreateConfig(string region)
    {
        var regionEndpoint = RegionEndpoint.GetBySystemName(region)
            ?? throw new InvalidOperationException($"Invalid AWS region: {region}");

        return new AmazonBedrockRuntimeConfig
        {
            RegionEndpoint = regionEndpoint,
            Timeout = TimeSpan.FromMinutes(5),
            MaxErrorRetry = 0
        };
    }

    internal static IAmazonBedrockRuntime CreateClient(Amazon.Runtime.AWSCredentials? credentials, AmazonBedrockRuntimeConfig config)
    {
        return credentials == null
            ? new ClockSkewCorrectingBedrockClient(config)
            : new ClockSkewCorrectingBedrockClient(credentials, config);
    }

    /// <summary>
    /// The failure as one the request queue retries, or null when it is not one: throttling, an unavailable service, a
    /// model that is not ready or timed out, an internal error, any service failure with status 408, 429 or 5xx, and a
    /// connection failure or client timeout may pass. With its retries off the SDK reports a connection failure as an
    /// <see cref="HttpRequestException"/> without a status or as the <see cref="IOException"/> inside it, and its client
    /// timeout as a <see cref="TimeoutException"/> (or a cancellation while the caller's token is not cancelled). The
    /// message names the failure's type only, never the service's text.
    /// </summary>
    internal static LlmTransientException? TransientFailure(Exception exception)
    {
        return exception switch
        {
            ThrottlingException
                or ServiceUnavailableException
                or ModelTimeoutException
                or ModelNotReadyException
                or InternalServerException
                or ModelStreamErrorException
                or Amazon.Runtime.AmazonServiceException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError and <= (HttpStatusCode)599 }
                or HttpRequestException { StatusCode: null }
                or IOException and not FileNotFoundException =>
                new LlmTransientException($"AWS Bedrock request failed and may be retried ({exception.GetType().Name}).", null, exception),
            OperationCanceledException or TimeoutException =>
                new LlmTransientException("Bedrock request timed out. The AI model took too long to respond.", null, exception),
            _ => null
        };
    }

    internal const string ExpiredCredentialsMessage =
        "AWS Bedrock refused Beacon's AWS credentials: they have expired or are not valid. Retrying will not help; a Beacon administrator has to renew them in the LLM settings.";

    internal const string AccessDeniedMessage =
        "AWS Bedrock denied Beacon's AWS credentials access to the configured model. Retrying will not help; a Beacon administrator has to grant the model in AWS or change the LLM settings.";

    // A failure of Beacon's own AWS credentials, told apart by the service's error code so the caller learns that no
    // retry helps and who can fix it. Beacon's wording only, never the service's message.
    internal static AiServiceException? CredentialFailure(Exception exception)
    {
        if (exception is not Amazon.Runtime.AmazonServiceException service)
        {
            return null;
        }

        return service.ErrorCode switch
        {
            "ExpiredTokenException" or "ExpiredToken" or "UnrecognizedClientException" or "InvalidClientTokenId"
                or "InvalidSignatureException" or "SignatureDoesNotMatch" =>
                new AiServiceException($"{ExpiredCredentialsMessage} ({service.ErrorCode})", exception),
            "AccessDeniedException" or "AccessDenied" =>
                new AiServiceException($"{AccessDeniedMessage} ({service.ErrorCode})", exception),
            _ => null
        };
    }

    public async Task<Beacon.Core.Models.Ai.LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        BeginCall(request);

        try
        {
            if (_modelId.Contains("claude", StringComparison.OrdinalIgnoreCase))
                return await InvokeClaudeModelAsync(request, cancellationToken);

            if (_modelId.Contains("llama", StringComparison.OrdinalIgnoreCase))
                return await InvokeLlamaModelAsync(request, cancellationToken);

            // Every other model (Amazon Nova, DeepSeek, Mistral, ...) goes through Bedrock's model-independent Converse API.
            return await ConverseAsync(request, cancellationToken);
        }
        catch (Exception ex) when (Failure(ex, cancellationToken) is { } failure)
        {
            throw failure;
        }
        finally
        {
            EndCall();
        }
    }

    /// <summary>
    /// Claude and the Converse models AWS documents take tools. Llama does not: Beacon writes its prompt itself, without a
    /// form for tools.
    /// </summary>
    public bool SupportsTools(LlmTier tier = LlmTier.Default)
    {
        if (_modelId.Contains("claude", StringComparison.OrdinalIgnoreCase))
        {
            return ClaudeTools.AreSupportedBy(_modelId);
        }

        return !_modelId.Contains("llama", StringComparison.OrdinalIgnoreCase) && BedrockTools.AreSupportedBy(_modelId);
    }

    public async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        BeginCall(request);
        try
        {
            using var deadline = new CancellationTokenSource(StreamTimeout, _timeProvider);
            using var call = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            await using var updates = ReadStreamAsync(request, call.Token).GetAsyncEnumerator(call.Token);
            while (await MoveNextAsync(updates, cancellationToken))
            {
                yield return updates.Current;
            }
        }
        finally
        {
            EndCall();
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        lock (_lifetime)
        {
            _retired = true;
        }

        DisposeClientWhenIdle();
    }

    // The failure as Beacon reports it, or null when it stands as it is (the caller's cancellation, Beacon's own failure).
    private static AiServiceException? Failure(Exception exception, CancellationToken cancellationToken)
    {
        if (exception is AiServiceException
            || (exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            return null;
        }

        var failure = Unwrapped(exception);

        return TransientFailure(failure)
            ?? CredentialFailure(failure)
            ?? new AiServiceException($"AWS Bedrock API request failed ({FailureCodes.Describe(failure)}).", failure);
    }

    // The SDK wraps a failure that arrives inside a stream; the failure in it is the one to judge.
    private static Exception Unwrapped(Exception exception)
    {
        return exception is EventStreamException { InnerException: { } inner } ? inner : exception;
    }

    private static async Task<bool> MoveNextAsync(IAsyncEnumerator<LlmStreamUpdate> updates, CancellationToken cancellationToken)
    {
        try
        {
            return await updates.MoveNextAsync();
        }
        catch (EventStreamException ex) when (Unwrapped(ex) is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            // The caller's own cancellation, which the SDK wrapped as a failure of the stream.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception ex) when (Failure(ex, cancellationToken) is { } failure)
        {
            throw failure;
        }
    }

    // The model families of CompleteAsync, each through the streaming form of the same call.
    private IAsyncEnumerable<LlmStreamUpdate> ReadStreamAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        if (_modelId.Contains("claude", StringComparison.OrdinalIgnoreCase))
        {
            return StreamClaudeModelAsync(request, cancellationToken);
        }

        if (_modelId.Contains("llama", StringComparison.OrdinalIgnoreCase))
        {
            return StreamLlamaModelAsync(request, cancellationToken);
        }

        return request.UsesTools && !BedrockTools.AreStreamedBy(_modelId)
            ? ConverseWholeAsync(request, cancellationToken)
            : ConverseStreamAsync(request, cancellationToken);
    }

    private async IAsyncEnumerable<LlmStreamUpdate> StreamClaudeModelAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var answer = new ClaudeStreamAnswer("AWS Bedrock", new LlmStreamText(MaxResponseBytes, TooLarge), request.UsesTools);
        await foreach (var chunk in InvokeStreamAsync(ClaudeRequestJson(request), cancellationToken))
        {
            using var document = JsonDocument.Parse(chunk);
            var delta = answer.Read(document.RootElement);
            if (delta.Length > 0)
            {
                yield return new LlmStreamUpdate { Delta = delta };
            }

            if (answer.CompletedCall is { } call)
            {
                yield return new LlmStreamUpdate { ToolCall = call };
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
                    Completion = answer.WithCalls(ClaudeResponse(
                        answer.Text,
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

        throw CutShort();
    }

    private async IAsyncEnumerable<LlmStreamUpdate> StreamLlamaModelAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = new LlmStreamText(MaxResponseBytes, TooLarge);
        int? inputTokens = null;
        int? outputTokens = null;
        string? stopReason = null;
        await foreach (var chunk in InvokeStreamAsync(LlamaRequestJson(request, LlamaPrompt(request)), cancellationToken))
        {
            var part = JsonSerializer.Deserialize<LlamaBedrockResponse>(chunk, ResponseJson)
                ?? throw new AiServiceException("Failed to parse Bedrock Llama API response");

            inputTokens = part.PromptTokenCount ?? inputTokens;
            outputTokens = part.GenerationTokenCount ?? outputTokens;
            stopReason = part.StopReason ?? stopReason;
            if (!string.IsNullOrEmpty(part.Generation))
            {
                text.Append(part.Generation);

                yield return new LlmStreamUpdate { Delta = part.Generation };
            }
        }

        // The last chunk carries the stop reason.
        if (stopReason is null)
        {
            throw CutShort();
        }

        yield return new LlmStreamUpdate
        {
            Completion = StreamedResponse(request, text, [], inputTokens, outputTokens, stopReason == "length")
        };
    }

    // For a model that takes tools but does not stream with them: its whole answer, as a provider that cannot stream.
    private async IAsyncEnumerable<LlmStreamUpdate> ConverseWholeAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var response = await ConverseAsync(request, cancellationToken);
        if (response.Content.Length > 0)
        {
            yield return new LlmStreamUpdate { Delta = response.Content };
        }

        foreach (var call in response.ToolCalls)
        {
            yield return new LlmStreamUpdate { ToolCall = call };
        }

        // A count Converse left out is estimated and priced, as on the other streams.
        var usage = LlmStreamUsage.OrEstimated(
            request,
            response.Content.Length + LlmStreamUsage.CharactersOf(response.ToolCalls),
            response.InputTokens,
            response.OutputTokens);

        yield return new LlmStreamUpdate
        {
            Completion = response with
            {
                InputTokens = usage.InputTokens,
                OutputTokens = usage.OutputTokens,
                Cost = Response(response.Content, usage.InputTokens, usage.OutputTokens, response.Truncated).Cost,
                UsageEstimated = usage.Estimated
            }
        };
    }

    private async IAsyncEnumerable<LlmStreamUpdate> ConverseStreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var converseRequest = new ConverseStreamRequest
        {
            ModelId = _modelId,
            Messages = ConverseMessages(request),
            InferenceConfig = ConverseLimits(request),
            ToolConfig = BedrockTools.Configuration(request)
        };
        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            converseRequest.System = [new SystemContentBlock { Text = request.SystemPrompt }];
        }

        using var response = await _client.ConverseStreamAsync(converseRequest, cancellationToken);
        var text = new LlmStreamText(MaxResponseBytes, TooLarge);
        var open = new Dictionary<int, (ToolUseBlockStart Start, System.Text.StringBuilder Arguments)>();
        var calls = new List<LlmToolCall>();
        StopReason? stopReason = null;
        TokenUsage? usage = null;
        await foreach (var streamEvent in response.Stream.WithCancellation(cancellationToken))
        {
            // A reasoning block's delta carries no text of the answer.
            if (streamEvent is ContentBlockDeltaEvent { Delta.Text: { Length: > 0 } delta })
            {
                text.Append(delta);

                yield return new LlmStreamUpdate { Delta = delta };
            }

            if (streamEvent is ContentBlockStartEvent { Start.ToolUse: { } toolUse } blockStart)
            {
                text.CountCall();
                text.Count(toolUse.ToolUseId + toolUse.Name);
                open[blockStart.ContentBlockIndex ?? 0] = (toolUse, new System.Text.StringBuilder());
            }

            if (streamEvent is ContentBlockDeltaEvent { Delta.ToolUse.Input: { } part } blockDelta
                && open.TryGetValue(blockDelta.ContentBlockIndex ?? 0, out var building))
            {
                text.Count(part);
                building.Arguments.Append(part);
            }

            if (streamEvent is ContentBlockStopEvent blockStop && open.Remove(blockStop.ContentBlockIndex ?? 0, out var built))
            {
                var call = BedrockTools.Call(built.Start.ToolUseId, built.Start.Name, built.Arguments.ToString());
                calls.Add(call);

                yield return new LlmStreamUpdate { ToolCall = call };
            }

            if (streamEvent is MessageStopEvent stop)
            {
                stopReason = stop.StopReason;
            }

            if (streamEvent is ConverseStreamMetadataEvent metadata)
            {
                usage = metadata.Usage;
            }
        }

        // The usage follows the stop event.
        if (stopReason is null || open.Count > 0)
        {
            throw CutShort();
        }

        yield return new LlmStreamUpdate
        {
            Completion = BedrockTools.WithCalls(
                StreamedResponse(request, text, calls, usage?.InputTokens, usage?.OutputTokens, stopReason == StopReason.Max_tokens),
                calls,
                stopReason)
        };
    }

    // The JSON chunks of an InvokeModel stream, in the model's own format.
    private async IAsyncEnumerable<byte[]> InvokeStreamAsync(
        string jsonRequest,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var invokeRequest = new InvokeModelWithResponseStreamRequest
        {
            ModelId = _modelId,
            ContentType = "application/json",
            Accept = "application/json",
            Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(jsonRequest))
        };

        using var response = await _client.InvokeModelWithResponseStreamAsync(invokeRequest, cancellationToken);
        await foreach (var streamEvent in response.Body.WithCancellation(cancellationToken))
        {
            if (streamEvent is PayloadPart { Bytes: { } bytes })
            {
                // The SDK already holds the payload; the cap bounds what Beacon copies and parses.
                if (bytes.Length > MaxResponseBytes)
                {
                    throw TooLarge();
                }

                yield return bytes.ToArray();
            }
        }
    }

    private Beacon.Core.Models.Ai.LlmResponse StreamedResponse(
        LlmRequest request,
        LlmStreamText text,
        List<LlmToolCall> calls,
        int? inputTokens,
        int? outputTokens,
        bool truncated)
    {
        var usage = LlmStreamUsage.OrEstimated(request, text.Length + LlmStreamUsage.CharactersOf(calls), inputTokens, outputTokens);

        return Response(text.ToString(), usage.InputTokens, usage.OutputTokens, truncated) with { UsageEstimated = usage.Estimated };
    }

    private static LlmTransientException CutShort()
    {
        return new LlmTransientException("AWS Bedrock ended the answer before it was complete.");
    }

    private string ClaudeRequestJson(LlmRequest request)
    {
        // Build Claude-specific request format
        var messages = request.Messages.Select(m => new
        {
            role = m.Role == Beacon.Core.Data.Enums.ConversationRole.User ? "user" : "assistant",
            content = m.Content
        }).ToList();

        var requestBody = new Dictionary<string, object?>
        {
            ["anthropic_version"] = "bedrock-2023-05-31",
            ["max_tokens"] = request.MaxTokens,
            ["messages"] = request.UsesTools ? ClaudeTools.Messages(request, cacheBreakpoints: false) : messages
        };

        // A request without a system prompt (the connection test) gets no system field, as on the Anthropic API.
        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            requestBody["system"] = request.SystemPrompt;
        }

        // A model that refuses sampling parameters gets no temperature at all, not a null one (ClaudeSampling).
        if (ClaudeSampling.AcceptsTemperature(_modelId))
        {
            requestBody["temperature"] = request.Temperature;
        }

        if (request.Tools.Count > 0)
        {
            requestBody["tools"] = ClaudeTools.Definitions(request);
        }

        return JsonSerializer.Serialize(requestBody);
    }

    private async Task<Beacon.Core.Models.Ai.LlmResponse> InvokeClaudeModelAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var invokeRequest = new InvokeModelRequest
            {
                ModelId = _modelId,
                ContentType = "application/json",
                Accept = "application/json",
                Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ClaudeRequestJson(request)))
            };

            var response = await _client.InvokeModelAsync(invokeRequest, cancellationToken);
            var responseBody = await ReadBodyAsync(response, cancellationToken);

            var answer = ParseClaudeResponse(responseBody);

            return request.UsesTools ? ClaudeTools.WithCalls(answer, System.Text.Encoding.UTF8.GetBytes(responseBody)) : answer;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TransientFailure(ex) is { } transient)
        {
            throw transient;
        }
        catch (Exception ex) when (CredentialFailure(ex) is { } refused)
        {
            throw refused;
        }
        // Beacon's wording and the failure's type and code only (FailureCodes), never the service's message.
        catch (Amazon.BedrockRuntime.Model.ValidationException vex)
        {
            throw new AiServiceException($"AWS Bedrock refused the request as invalid ({FailureCodes.Describe(vex)}).", vex);
        }
        catch (Amazon.Runtime.AmazonServiceException asex)
        {
            throw new AiServiceException($"AWS Bedrock returned HTTP {(int)asex.StatusCode} ({FailureCodes.Describe(asex)}).", asex);
        }
        catch (Exception ex) when (ex is not AiServiceException)
        {
            throw new AiServiceException($"AWS Bedrock request failed ({FailureCodes.Describe(ex)}).", ex);
        }
    }

    private static string LlamaPrompt(LlmRequest request)
    {
        // Build Llama-specific request format: one turn per run of messages of one role, and no text Beacon sends can
        // write a turn marker of its own (LlamaText).
        var prompt = new System.Text.StringBuilder();

        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            prompt.AppendLine($"<|begin_of_text|><|start_header_id|>system<|end_header_id|>");
            prompt.AppendLine(LlamaText(request.SystemPrompt));
            prompt.AppendLine("<|eot_id|>");
        }

        foreach (var turn in Turns(request.Messages))
        {
            var role = turn.IsUser ? "user" : "assistant";
            prompt.AppendLine($"<|start_header_id|>{role}<|end_header_id|>");
            prompt.AppendLine(LlamaText(string.Join("\n\n", turn.Messages.Select(x => x.Content))));
            prompt.AppendLine("<|eot_id|>");
        }

        prompt.AppendLine("<|start_header_id|>assistant<|end_header_id|>");

        return prompt.ToString();
    }

    private static string LlamaRequestJson(LlmRequest request, string prompt)
    {
        var requestBody = new
        {
            prompt,
            max_gen_len = request.MaxTokens,
            temperature = request.Temperature
        };

        return JsonSerializer.Serialize(requestBody);
    }

    private async Task<Beacon.Core.Models.Ai.LlmResponse> InvokeLlamaModelAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var prompt = LlamaPrompt(request);
        var jsonRequest = LlamaRequestJson(request, prompt);

        var invokeRequest = new InvokeModelRequest
        {
            ModelId = _modelId,
            ContentType = "application/json",
            Accept = "application/json",
            Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(jsonRequest))
        };

        var response = await _client.InvokeModelAsync(invokeRequest, cancellationToken);
        var responseBody = await ReadBodyAsync(response, cancellationToken);
        var result = JsonSerializer.Deserialize<LlamaBedrockResponse>(responseBody, ResponseJson);

        if (result == null)
            throw new AiServiceException("Failed to parse Bedrock Llama API response");

        if (result.Generation == null)
            throw new AiServiceException("Bedrock Llama API response did not contain a generation");

        // The counts the response reports; estimated (about four characters a token) only when it reports none.
        var inputTokens = result.PromptTokenCount ?? prompt.Length / 4;
        var outputTokens = result.GenerationTokenCount ?? result.Generation.Length / 4;

        return Response(result.Generation, inputTokens, outputTokens, result.StopReason == "length") with
        {
            UsageEstimated = result.PromptTokenCount is null || result.GenerationTokenCount is null
        };
    }

    private Beacon.Core.Models.Ai.LlmResponse Response(string content, int inputTokens, int outputTokens, bool truncated)
    {
        var price = GetPricing(_modelId);
        var (inputCostPerMillion, outputCostPerMillion) = price ?? DefaultPrice;

        return new Beacon.Core.Models.Ai.LlmResponse
        {
            Content = content,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            Cost = (inputTokens / 1_000_000m) * inputCostPerMillion + (outputTokens / 1_000_000m) * outputCostPerMillion,
            PriceEstimated = price is null,
            Model = _modelId,
            PromptCacheHit = false,
            Truncated = truncated
        };
    }

    private List<Message> ConverseMessages(LlmRequest request)
    {
        return Turns(request.Messages)
            .Select(x =>
                new Message
                {
                    Role = x.IsUser
                        ? Amazon.BedrockRuntime.ConversationRole.User
                        : Amazon.BedrockRuntime.ConversationRole.Assistant,
                    Content = x.Messages
                        .SelectMany(y => BedrockTools.Blocks(y, _modelId))
                        .ToList()
                })
            .ToList();
    }

    private static InferenceConfiguration ConverseLimits(LlmRequest request)
    {
        return new InferenceConfiguration
        {
            MaxTokens = request.MaxTokens,
            Temperature = (float)request.Temperature
        };
    }

    private async Task<Beacon.Core.Models.Ai.LlmResponse> ConverseAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        var converseRequest = new ConverseRequest
        {
            ModelId = _modelId,
            Messages = ConverseMessages(request),
            InferenceConfig = ConverseLimits(request),
            ToolConfig = BedrockTools.Configuration(request)
        };

        if (!string.IsNullOrEmpty(request.SystemPrompt))
        {
            converseRequest.System = [new SystemContentBlock { Text = request.SystemPrompt }];
        }

        var response = await _client.ConverseAsync(converseRequest, cancellationToken);

        // The answer is the text blocks and the calls; a reasoning block before them is not part of it.
        var text = new LlmStreamText(MaxResponseBytes, TooLarge);
        var calls = new List<LlmToolCall>();
        foreach (var block in response.Output?.Message?.Content ?? [])
        {
            if (block.Text is not null)
            {
                text.Append(block.Text);
            }

            if (block.ToolUse is { } toolUse)
            {
                text.Count(toolUse.ToolUseId + toolUse.Name);
                var arguments = BedrockTools.ToJson(toolUse.Input, text.Remaining, TooLarge);
                text.Count(arguments);
                calls.Add(BedrockTools.Call(toolUse.ToolUseId, toolUse.Name, arguments));
            }
        }

        return BedrockTools.WithCalls(
            Response(text.ToString(), response.Usage?.InputTokens ?? 0, response.Usage?.OutputTokens ?? 0, response.StopReason == StopReason.Max_tokens),
            calls,
            response.StopReason);
    }

    public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
    {
        // Approximate token count
        // ~4 characters per token as rough estimate
        var estimatedTokens = text.Length / 4;
        return Task.FromResult(new TokenCount(estimatedTokens));
    }

    /// <summary>
    /// The response of a Claude model on Bedrock: content, token counts (prompt cache read and write included, null-safe),
    /// cost at this model's prices and the truncation flag. Bedrock is sent no cache point yet, but a response that reports
    /// cache tokens is costed at Anthropic's cache rates.
    /// </summary>
    internal Beacon.Core.Models.Ai.LlmResponse ParseClaudeResponse(string responseBody)
    {
        var result = JsonSerializer.Deserialize<ClaudeBedrockResponse>(responseBody, ResponseJson);

        if (result == null)
        {
            throw new AiServiceException("Failed to parse Bedrock Claude API response");
        }

        var content = ClaudeResponseText.Of(result.Content?.Select(x => (x.Type, x.Text)));

        return ClaudeResponse(
            content,
            result.StopReason,
            result.Usage?.InputTokens ?? 0,
            result.Usage?.OutputTokens ?? 0,
            result.Usage?.CacheReadInputTokens ?? 0,
            result.Usage?.CacheCreationInputTokens ?? 0);
    }

    // Anthropic's cache rates on top of the model's prices: a read at a tenth of the input price, a write at a quarter more.
    private Beacon.Core.Models.Ai.LlmResponse ClaudeResponse(
        string content,
        string? stopReason,
        int inputTokens,
        int outputTokens,
        int cacheReadTokens,
        int cacheWriteTokens)
    {
        var response = Response(content, inputTokens, outputTokens, stopReason == "max_tokens");
        var inputCostPerMillion = (GetPricing(_modelId) ?? DefaultPrice).Input;

        return response with
        {
            Cost = response.Cost
                + (cacheReadTokens / 1_000_000m) * inputCostPerMillion * 0.1m
                + (cacheWriteTokens / 1_000_000m) * inputCostPerMillion * 1.25m,
            PromptCacheHit = cacheReadTokens > 0,
            CacheReadInputTokens = cacheReadTokens,
            CacheWriteInputTokens = cacheWriteTokens
        };
    }

    /// <summary>
    /// <paramref name="text"/> with every <c>&lt;|</c> taken out: Llama reads a special token (a turn marker such as
    /// <c>&lt;|eot_id|&gt;</c>; every one is written <c>&lt;|name|&gt;</c>) wherever the prompt holds one, so text Beacon
    /// sends can then neither close a turn nor open one. One pass, never joining two halves into a new marker: a '|' that
    /// would follow a kept '&lt;' is left out.
    /// </summary>
    internal static string LlamaText(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var previous = '\0';
        foreach (var x in text)
        {
            if (x == '|' && previous == '<')
            {
                continue;
            }

            result.Append(x);
            previous = x;
        }

        return result.ToString();
    }

    // Messages of one role in a row, as one turn holding them in order: Converse refuses a conversation whose roles
    // do not alternate, and SQL generation sends its context and the question as two user messages. Every role but the
    // user's is sent as the assistant's, as before.
    private static List<(bool IsUser, List<ChatMessage> Messages)> Turns(IEnumerable<ChatMessage> messages)
    {
        var turns = new List<(bool IsUser, List<ChatMessage> Messages)>();
        foreach (var message in messages)
        {
            var isUser = message.Role == Beacon.Core.Data.Enums.ConversationRole.User;
            if (turns.Count > 0 && turns[^1].IsUser == isUser)
            {
                turns[^1].Messages.Add(message);
                continue;
            }

            turns.Add((isUser, [message]));
        }

        return turns;
    }

    // Checks the request and counts the call in; every BeginCall that returns is matched by one EndCall.
    private void BeginCall(LlmRequest request)
    {
        if (_client == null)
        {
            throw new AiServiceException("Bedrock client is not initialized.");
        }

        ArgumentNullException.ThrowIfNull(request);

        if (request.Messages == null || !request.Messages.Any())
        {
            throw new ArgumentException("Request must contain at least one message", nameof(request));
        }

        LlmToolSupport.Require(this, request);

        // A provider replaced while the request waited for a slot or a retry sends nothing: the delegating provider hands
        // the request to the new one.
        if (!TryBeginCall())
        {
            throw new LlmProviderRetiredException(RetiredMessage);
        }
    }

    private bool TryBeginCall()
    {
        lock (_lifetime)
        {
            if (_retired)
            {
                return false;
            }

            _callsInFlight++;

            return true;
        }
    }

    private void EndCall()
    {
        lock (_lifetime)
        {
            _callsInFlight--;
        }

        DisposeClientWhenIdle();
    }

    // The client is disposed once, after the provider was retired and its last call ended.
    private void DisposeClientWhenIdle()
    {
        lock (_lifetime)
        {
            if (!_retired || _callsInFlight > 0 || _clientDisposed)
            {
                return;
            }

            _clientDisposed = true;
        }

        _client.Dispose();
    }

    // The SDK reads the whole response body into memory before it returns (InvokeModel gives no stream to stop early), so
    // the cap bounds what Beacon decodes and keeps: a body past it fails the call before it is decoded.
    private static async Task<string> ReadBodyAsync(InvokeModelResponse response, CancellationToken cancellationToken)
    {
        await using var body = response.Body;
        if (body.CanSeek && body.Length - body.Position > MaxResponseBytes)
        {
            throw TooLarge();
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw TooLarge();
            }

            buffer.Write(chunk, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static AiServiceException TooLarge()
    {
        return new AiServiceException($"AWS Bedrock returned a response larger than {MaxResponseBytes} bytes.");
    }

    private (decimal Input, decimal Output)? GetPricing(string modelId)
    {
        // Try to find exact match or closest match
        foreach (var key in _pricing.Keys)
        {
            if (modelId.Contains(key, StringComparison.OrdinalIgnoreCase))
            {
                return _pricing[key];
            }
        }

        return null;
    }

    // Response models for Claude
    private class ClaudeBedrockResponse
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = null!;

        [JsonPropertyName("type")]
        public string Type { get; set; } = null!;

        [JsonPropertyName("role")]
        public string Role { get; set; } = null!;

        [JsonPropertyName("content")]
        public List<ContentBlock>? Content { get; set; }

        [JsonPropertyName("model")]
        public string Model { get; set; } = null!;

        [JsonPropertyName("usage")]
        public UsageInfo Usage { get; set; } = null!;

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

    // Response models for Llama
    private class LlamaBedrockResponse
    {
        [JsonPropertyName("generation")]
        public string Generation { get; set; } = null!;

        [JsonPropertyName("prompt_token_count")]
        public int? PromptTokenCount { get; set; }

        [JsonPropertyName("generation_token_count")]
        public int? GenerationTokenCount { get; set; }

        [JsonPropertyName("stop_reason")]
        public string? StopReason { get; set; }
    }
}
