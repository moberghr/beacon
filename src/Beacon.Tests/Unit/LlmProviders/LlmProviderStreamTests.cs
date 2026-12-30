using System.Net;
using System.Text;
using System.Text.Json;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// The streaming form of the HTTP providers: the request asks for a stream, text deltas arrive as they are sent, the last
/// update carries the same figures a whole completion reports, a stream cut short or refused fails in Beacon's wording,
/// and the response bound holds.
/// </summary>
[TestFixture]
[CancelAfter(20_000)]
public class LlmProviderStreamTests
{
    private const string Key = TestCredentials.ProviderSecretKey;
    private const string ServiceText = "SERVICE-TEXT-5b1c";

    internal static readonly string[] ClaudeEvents =
    [
        """{"type":"message_start","message":{"model":"claude-x-1","usage":{"input_tokens":11,"output_tokens":1,"cache_read_input_tokens":5,"cache_creation_input_tokens":7}}}""",
        """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
        """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"hmm"}}""",
        """{"type":"ping"}""",
        """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"SELECT"}}""",
        """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":" 1"}}""",
        """{"type":"message_delta","delta":{"stop_reason":"max_tokens"},"usage":{"output_tokens":20}}""",
        """{"type":"message_stop"}"""
    ];

    private static readonly string[] OpenAiChunks =
    [
        """{"choices":[],"prompt_filter_results":[]}""",
        """{"choices":[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":null}],"usage":null}""",
        """{"choices":[{"index":0,"delta":{"content":"SELECT"},"finish_reason":null}],"usage":null}""",
        """{"choices":[{"index":0,"delta":{"content":" 1"},"finish_reason":null}],"usage":null}""",
        """{"choices":[{"index":0,"delta":{},"finish_reason":"length"}],"usage":null}""",
        """{"choices":[],"usage":{"prompt_tokens":1000000,"completion_tokens":1000000}}""",
        "[DONE]"
    ];

    [TestCase(false)]
    [TestCase(true)]
    public async Task OpenAi_StreamsTheDeltas_AndEndsWithTheUsage(bool azure)
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(OpenAiChunks));

        var updates = await ReadAsync(OpenAi(handler, azure));

        updates.Select(x => x.Delta).Should().Equal("SELECT", " 1", string.Empty);
        var completion = updates[^1].Completion!;
        completion.Content.Should().Be("SELECT 1");
        completion.InputTokens.Should().Be(1_000_000);
        completion.OutputTokens.Should().Be(1_000_000);
        completion.Cost.Should().Be(20.00m);
        completion.Truncated.Should().BeTrue();
        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Headers["Accept"].Should().Be("text/event-stream");
        using var body = JsonDocument.Parse(sent.Body);
        body.RootElement.GetProperty("stream").GetBoolean().Should().BeTrue();
        body.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean().Should().BeTrue();
    }

    [Test]
    public async Task OpenAi_RetriesARefusal_AndAStreamCutBeforeItsFirstText()
    {
        var delays = new List<TimeSpan>();
        var handler = new OpenAiCompatibleProviderTests.StubHandler(
            _ => OpenAiCompatibleProviderTests.Json(HttpStatusCode.TooManyRequests, "{}", x => x.Headers.Add("retry-after-ms", "1500")),
            _ => Sse(OpenAiChunks[..2]),
            _ => Sse(OpenAiChunks));
        var provider = OpenAiCompatibleProvider.ForOpenAi(new HttpClient(handler), Key, "m", OpenAiCompatibleProviderTests.Recorder(delays));

        var updates = await ReadAsync(provider);

        updates[^1].Completion!.Content.Should().Be("SELECT 1");
        handler.Requests.Should().HaveCount(3);
        delays.Should().HaveCount(2);
        delays[0].Should().Be(TimeSpan.FromMilliseconds(1500));
    }

    [Test]
    public async Task OpenAi_AStreamCutAfterText_Fails_WithoutARetry()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(OpenAiChunks[..3]));

        await FluentActions.Awaiting(() => ReadAsync(OpenAi(handler, azure: false)))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("OpenAI ended the answer before it was complete.");

        handler.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task OpenAi_ARefusalThatIsNotRetried_CarriesItsStatusAndCode()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => OpenAiCompatibleProviderTests.Json(
            HttpStatusCode.Unauthorized,
            $$$"""{"error":{"code":"invalid_api_key","message":"{{{ServiceText}}}"}}"""));

        var thrown = await FluentActions.Awaiting(() => ReadAsync(OpenAi(handler, azure: false)))
            .Should().ThrowExactlyAsync<HttpRequestException>().WithMessage("OpenAI returned HTTP 401 (invalid_api_key).");

        thrown.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task OpenAi_AnErrorInsideTheStream_FailsWithItsCode_NeverItsMessage()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(
            OpenAiChunks[2],
            $$$"""{"error":{"code":"server_error","message":"{{{ServiceText}}}"}}"""));

        await FluentActions.Awaiting(() => ReadAsync(OpenAi(handler, azure: false)))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("OpenAI failed while answering (server_error).");
    }

    [Test]
    public async Task OpenAi_AnErrorThatIsNotAnObject_StillFailsTheStream()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(OpenAiChunks[2], $$"""{"error":"{{ServiceText}}"}""", "[DONE]"));

        await FluentActions.Awaiting(() => ReadAsync(OpenAi(handler, azure: false)))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("OpenAI failed while answering.");
    }

    [Test]
    public async Task OpenAi_WithoutUsage_DeliversTheAnswer_WithEstimatedTokensAndTheirCost()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(OpenAiChunks[2], "[DONE]"));

        var updates = await ReadAsync(OpenAi(handler, azure: false));

        // 33 prompt characters and 6 of the answer, over four and rounded up.
        var reporting = new OpenAiCompatibleProviderTests.StubHandler(
            _ => Sse(OpenAiChunks[2], """{"choices":[],"usage":{"prompt_tokens":9,"completion_tokens":2}}""", "[DONE]"));
        var reported = (await ReadAsync(OpenAi(reporting, azure: false)))[^1].Completion!;
        reported.UsageEstimated.Should().BeFalse();
        reported.Cost.Should().BePositive();
        updates[^1].Completion.Should().Be(reported with { UsageEstimated = true });
    }

    [Test]
    public async Task OpenAi_AStreamThatStalls_FailsAtTheAttemptTimeout()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Stalled());
        var provider = OpenAiCompatibleProvider.ForOpenAi(new HttpClient(handler), Key, "m", attemptTimeout: TimeSpan.FromMilliseconds(100));

        await FluentActions.Awaiting(() => ReadAsync(provider))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("OpenAI did not answer within 0.1 seconds.");
    }

    [Test]
    public async Task Claude_WithoutUsage_DeliversTheAnswer_WithEstimatedTokensAndTheirCost()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(ClaudeEvents[4], ClaudeEvents[5], ClaudeEvents[7]));

        AssertEstimated((await ReadAsync(Claude(handler)))[^1].Completion!);
    }

    // message_start's output count (1) is where counting began, never the answer's.
    [Test]
    public async Task Claude_WithoutItsFinalUsage_EstimatesTheOutput_AndKeepsTheReportedInput()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(ClaudeEvents[0], ClaudeEvents[4], ClaudeEvents[5], ClaudeEvents[7]));

        var completion = (await ReadAsync(Claude(handler)))[^1].Completion!;

        completion.InputTokens.Should().Be(11);
        completion.OutputTokens.Should().Be(2);
        completion.UsageEstimated.Should().BeTrue();
    }

    // The golden request's prompt is estimated at 9 tokens; what was cached of it is not counted twice.
    [TestCase(null, 20, 5, 100, 4, 20, true)]
    [TestCase(0, 20, 5, 100, 0, 20, false)]
    [TestCase(0, 20, 0, 100, 9, 20, true)]
    [TestCase(11, null, 0, 0, 11, 0, true)]
    [TestCase(11, 0, 0, 0, 11, 0, false)]
    [TestCase(11, 0, 0, 100, 11, 25, true)]
    [TestCase(11, 20, 5, 100, 11, 20, false)]
    public void AMissingCount_IsEstimated_AndAReportedOneStands(
        int? input,
        int? output,
        int cached,
        int answerCharacters,
        int expectedInput,
        int expectedOutput,
        bool estimated)
    {
        LlmStreamUsage.OrEstimated(OpenAiCompatibleProviderTests.GoldenRequest(), answerCharacters, input, output, cached)
            .Should().Be(new LlmStreamUsage(expectedInput, expectedOutput, estimated));
    }

    // The golden request's 33 prompt characters and "SELECT 1", over four and rounded up.
    internal static void AssertEstimated(LlmResponse completion)
    {
        completion.Content.Should().Be("SELECT 1");
        completion.InputTokens.Should().Be(9);
        completion.OutputTokens.Should().Be(2);
        completion.Cost.Should().BePositive();
        completion.UsageEstimated.Should().BeTrue();
    }

    [Test]
    public async Task Claude_StreamsOnlyTheText_AndEndsWithTheUsage()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(ClaudeEvents));

        var updates = await ReadAsync(Claude(handler));

        updates.Select(x => x.Delta).Should().Equal("SELECT", " 1", string.Empty);
        var completion = updates[^1].Completion!;
        completion.Content.Should().Be("SELECT 1");
        completion.Model.Should().Be("claude-x-1");
        completion.InputTokens.Should().Be(11);
        completion.OutputTokens.Should().Be(20, "the last figure stands");
        completion.CacheReadInputTokens.Should().Be(5);
        completion.CacheWriteInputTokens.Should().Be(7);
        completion.PromptCacheHit.Should().BeTrue();
        completion.Truncated.Should().BeTrue();
        using var body = JsonDocument.Parse(handler.Requests.Single().Body);
        body.RootElement.GetProperty("stream").GetBoolean().Should().BeTrue();
    }

    [Test]
    public async Task Claude_AStreamCutShort_IsTransient()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(ClaudeEvents[..5]));

        await FluentActions.Awaiting(() => ReadAsync(Claude(handler)))
            .Should().ThrowExactlyAsync<LlmTransientException>().WithMessage("Claude API ended the answer before it was complete.");
    }

    [TestCase("overloaded_error", true, "Claude API failed while answering (overloaded_error).")]
    [TestCase("invalid_request_error", false, "Claude API failed while answering (invalid_request_error).")]
    [TestCase(ServiceText, false, "Claude API failed while answering.")]
    public async Task Claude_AnErrorInsideTheStream_NamesAKnownTypeOnly(string type, bool transient, string expected)
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(
            $$$"""{"type":"error","error":{"type":"{{{type}}}","message":"{{{ServiceText}}}"}}"""));

        var thrown = await FluentActions.Awaiting(() => ReadAsync(Claude(handler))).Should().ThrowAsync<AiServiceException>();

        thrown.Which.Should().BeOfType(transient ? typeof(LlmTransientException) : typeof(AiServiceException));
        thrown.Which.Message.Should().Be(expected);
    }

    [Test]
    public async Task Claude_ARefusedStream_IsTransient_WithTheWaitAskedFor()
    {
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => OpenAiCompatibleProviderTests.Json(
            (HttpStatusCode)529,
            ServiceText,
            x => x.Headers.Add("Retry-After", "7")));

        var thrown = await FluentActions.Awaiting(() => ReadAsync(Claude(handler)))
            .Should().ThrowExactlyAsync<LlmTransientException>().WithMessage("Claude API returned HTTP 529.");

        thrown.Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(7));
    }

    [Test]
    public async Task Claude_AStreamThatStalls_FailsAtTheClientsTimeout()
    {
        var time = new FakeTimeProvider();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Stalled(reading));
        var provider = new ClaudeProvider(new HttpClient(handler), Key, "claude-x", time);
        var read = ReadAsync(provider);
        await reading.Task;

        time.Advance(TimeSpan.FromSeconds(100));

        await FluentActions.Awaiting(() => read)
            .Should().ThrowExactlyAsync<LlmTransientException>().WithMessage("Claude API did not answer in time.");
    }

    [Test]
    public async Task AnEventLargerThanTheCap_Fails()
    {
        var line = "data: " + new string('x', (int)LlmHttpClients.MaxResponseBytes);

        await FluentActions.Awaiting(() => ReadAsync(OpenAi(new OpenAiCompatibleProviderTests.StubHandler(_ => Body(line)), azure: false)))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("OpenAI returned a response larger than *");
        await FluentActions.Awaiting(() => ReadAsync(Claude(new OpenAiCompatibleProviderTests.StubHandler(_ => Body(line)))))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("Claude API returned a response larger than *");
    }

    [Test]
    public async Task TextLargerThanTheCap_Fails_AcrossManyEvents()
    {
        var delta = $$$"""{"type":"content_block_delta","delta":{"type":"text_delta","text":"{{{new string('x', 1024 * 1024)}}}"}}""";
        var handler = new OpenAiCompatibleProviderTests.StubHandler(_ => Sse(Enumerable.Repeat(delta, 9).ToArray()));
        var received = new List<LlmStreamUpdate>();

        await FluentActions.Awaiting(() => ReadAsync(Claude(handler), received))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("Claude API returned a response larger than *");

        received.Should().HaveCount(8, "the ninth MiB passes the cap of eight");
    }

    internal static async Task<List<LlmStreamUpdate>> ReadAsync(
        ILlmProvider provider,
        List<LlmStreamUpdate>? into = null,
        LlmRequest? request = null)
    {
        var updates = into ?? [];
        await foreach (var update in provider.StreamAsync(request ?? OpenAiCompatibleProviderTests.GoldenRequest()))
        {
            updates.Add(update);
        }

        return updates;
    }

    private static OpenAiCompatibleProvider OpenAi(HttpMessageHandler handler, bool azure)
    {
        var delay = OpenAiCompatibleProviderTests.Recorder([]);

        return azure
            ? OpenAiCompatibleProvider.ForAzure(new HttpClient(handler), "https://h.example/", Key, "dep", delay)
            : OpenAiCompatibleProvider.ForOpenAi(new HttpClient(handler), Key, "m", delay);
    }

    private static ClaudeProvider Claude(HttpMessageHandler handler)
    {
        return new ClaudeProvider(new HttpClient(handler), Key, "claude-x");
    }

    private static HttpResponseMessage Sse(params string[] data)
    {
        return Body(string.Concat(data.Select(x => $"data: {x}\n\n")));
    }

    private static HttpResponseMessage Body(string text)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/event-stream") };
    }

    private static HttpResponseMessage Stalled(TaskCompletionSource? reading = null)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new OpenAiCompatibleProviderTests.StalledStream(reading))
        };
    }
}
