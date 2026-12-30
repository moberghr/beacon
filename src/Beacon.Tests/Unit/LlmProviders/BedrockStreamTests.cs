using System.Text;
using System.Text.Json;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime.EventStreams;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Exceptions;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// Streaming on Bedrock through the SDK's own event stream decoder: each model family's deltas and usage, a failure that
/// arrives inside the stream, a stream cut short or stalled, and a provider retired while it streams.
/// </summary>
[TestFixture]
[CancelAfter(20_000)]
public class BedrockStreamTests
{
    private const string ServiceText = "SERVICE-TEXT-c40d";

    [Test]
    public async Task Claude_StreamsTheText_AndEndsWithTheUsage()
    {
        var updates = await LlmProviderStreamTests.ReadAsync(Invoke("anthropic.claude-3-haiku", LlmProviderStreamTests.ClaudeEvents).Provider);

        updates.Select(x => x.Delta).Should().Equal("SELECT", " 1", string.Empty);
        var completion = updates[^1].Completion!;
        completion.Content.Should().Be("SELECT 1");
        completion.InputTokens.Should().Be(11);
        completion.OutputTokens.Should().Be(20);
        completion.CacheReadInputTokens.Should().Be(5);
        completion.Model.Should().Be("anthropic.claude-3-haiku");
        completion.Truncated.Should().BeTrue();
    }

    [Test]
    public async Task Llama_StreamsTheText_AndEndsWithTheUsage()
    {
        var updates = await LlmProviderStreamTests.ReadAsync(Invoke(
            "meta.llama3-1-8b",
            """{"generation":"SELECT","prompt_token_count":9,"generation_token_count":1,"stop_reason":null}""",
            """{"generation":" 1","prompt_token_count":null,"generation_token_count":2,"stop_reason":null}""",
            """{"generation":"","prompt_token_count":null,"generation_token_count":3,"stop_reason":"length"}""").Provider);

        updates.Select(x => x.Delta).Should().Equal("SELECT", " 1", string.Empty);
        var completion = updates[^1].Completion!;
        completion.Content.Should().Be("SELECT 1");
        completion.InputTokens.Should().Be(9);
        completion.OutputTokens.Should().Be(3);
        completion.Truncated.Should().BeTrue();
    }

    [Test]
    public async Task Converse_StreamsTheText_AndEndsWithTheUsage()
    {
        ConverseStreamRequest? sent = null;
        var provider = Converse(
            Frames(
                ("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"reasoningContent":{"text":"hmm"}}}"""),
                ("contentBlockDelta", """{"contentBlockIndex":1,"delta":{"text":"SELECT"}}"""),
                ("contentBlockDelta", """{"contentBlockIndex":1,"delta":{"text":" 1"}}"""),
                ("messageStop", """{"stopReason":"max_tokens"}"""),
                ("metadata", """{"usage":{"inputTokens":9,"outputTokens":3,"totalTokens":12},"metrics":{"latencyMs":1}}""")),
            x => sent = x);

        var updates = await LlmProviderStreamTests.ReadAsync(provider);

        updates.Select(x => x.Delta).Should().Equal("SELECT", " 1", string.Empty);
        var completion = updates[^1].Completion!;
        completion.Content.Should().Be("SELECT 1");
        completion.InputTokens.Should().Be(9);
        completion.OutputTokens.Should().Be(3);
        completion.Truncated.Should().BeTrue();
        sent!.System.Single().Text.Should().Be("You are terse.");
        sent.Messages.Should().HaveCount(3);
        sent.InferenceConfig.MaxTokens.Should().Be(256);
    }

    [Test]
    public async Task WithoutUsage_EveryModelFamilyDeliversTheAnswer_WithEstimatedTokensAndTheirCost()
    {
        BedrockProvider[] providers =
        [
            Invoke(
                "anthropic.claude-3-haiku",
                LlmProviderStreamTests.ClaudeEvents[4],
                LlmProviderStreamTests.ClaudeEvents[5],
                LlmProviderStreamTests.ClaudeEvents[7]).Provider,
            Invoke("meta.llama3-1-8b", """{"generation":"SELECT 1","stop_reason":"stop"}""").Provider,
            Converse(Frames(
                ("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"text":"SELECT 1"}}"""),
                ("messageStop", """{"stopReason":"end_turn"}""")))
        ];

        foreach (var provider in providers)
        {
            LlmProviderStreamTests.AssertEstimated((await LlmProviderStreamTests.ReadAsync(provider))[^1].Completion!);
        }
    }

    // Not the answer's text, so the text's own bound never sees it.
    [Test]
    public async Task APayloadOverTheBound_IsRefused_EvenWhenItCarriesNoText()
    {
        var thinking = $$$"""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"{{{new string('x', (int)BedrockProvider.MaxResponseBytes)}}}"}}""";
        var provider = Invoke(
            "anthropic.claude-3-haiku",
            [LlmProviderStreamTests.ClaudeEvents[4], thinking, LlmProviderStreamTests.ClaudeEvents[7]]).Provider;
        var received = new List<LlmStreamUpdate>();

        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, received))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("AWS Bedrock returned a response larger than *");

        received.Select(x => x.Delta).Should().Equal("SELECT");
    }

    [Test]
    public async Task AStreamCutShort_IsTransient_ForEveryModelFamily()
    {
        BedrockProvider[] providers =
        [
            Invoke("anthropic.claude-3-haiku", LlmProviderStreamTests.ClaudeEvents[4]).Provider,
            Invoke("meta.llama3-1-8b", """{"generation":"SELECT"}""").Provider,
            Converse(Frames(("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"text":"SELECT"}}""")))
        ];

        foreach (var provider in providers)
        {
            await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider))
                .Should().ThrowExactlyAsync<LlmTransientException>().WithMessage("AWS Bedrock ended the answer before it was complete.");
        }
    }

    [TestCase("throttlingException", true)]
    [TestCase("modelStreamErrorException", true)]
    [TestCase("validationException", false)]
    public async Task AFailureInsideTheStream_IsJudgedByItsType_AndNeverQuotesTheService(string type, bool transient)
    {
        var provider = Converse(Frames(
            ("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"text":"SELECT"}}"""),
            ($"!{type}", $$"""{"message":"{{ServiceText}}"}""")));
        var received = new List<LlmStreamUpdate>();

        var thrown = await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, received)).Should().ThrowAsync<AiServiceException>();

        received.Should().ContainSingle();
        thrown.Which.Should().BeOfType(transient ? typeof(LlmTransientException) : typeof(AiServiceException));
        thrown.Which.Message.Should().StartWith("AWS Bedrock").And.ContainEquivalentOf(type).And.NotContain(ServiceText);
    }

    [Test]
    public async Task AStreamThatStalls_FailsAtTheStreamTimeout()
    {
        var time = new FakeTimeProvider();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = LlmProviderStreamTests.ReadAsync(Converse(new OpenAiCompatibleProviderTests.StalledStream(reading), time: time));
        await reading.Task;

        time.Advance(BedrockProvider.StreamTimeout);

        await FluentActions.Awaiting(() => read).Should().ThrowExactlyAsync<LlmTransientException>().WithMessage("Bedrock request timed out.*");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ACallerThatCancelsMidStream_GetsACancellation_NotATimeout(bool converse)
    {
        using var cancel = new CancellationTokenSource();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = new OpenAiCompatibleProviderTests.StalledStream(reading);
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.InvokeModelWithResponseStreamAsync(It.IsAny<InvokeModelWithResponseStreamRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new InvokeModelWithResponseStreamResponse { Body = new ResponseStream(body) });
        ILlmProvider provider = converse ? Converse(body) : new BedrockProvider(client.Object, "anthropic.claude-3-haiku");
        await using var stream = provider.StreamAsync(OpenAiCompatibleProviderTests.GoldenRequest(), cancel.Token).GetAsyncEnumerator();
        var next = stream.MoveNextAsync().AsTask();
        await reading.Task;

        await cancel.CancelAsync();

        await FluentActions.Awaiting(() => next.WaitAsync(TimeSpan.FromSeconds(5))).Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task AProviderRetiredWhileItStreams_KeepsItsClientUntilTheStreamEnds()
    {
        var (provider, client) = Invoke("anthropic.claude-3-haiku", LlmProviderStreamTests.ClaudeEvents);
        var stream = ((ILlmProvider)provider).StreamAsync(OpenAiCompatibleProviderTests.GoldenRequest()).GetAsyncEnumerator();
        await stream.MoveNextAsync();

        provider.Dispose();

        client.Verify(x => x.Dispose(), Times.Never);
        await stream.DisposeAsync();
        client.Verify(x => x.Dispose(), Times.Once);
        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider)).Should().ThrowExactlyAsync<LlmProviderRetiredException>();
    }

    internal static (BedrockProvider Provider, Mock<IAmazonBedrockRuntime> Client) Invoke(string model, params string[] chunks)
    {
        var frames = chunks
            .Select(x => ("chunk", JsonSerializer.Serialize(new { bytes = Convert.ToBase64String(Encoding.UTF8.GetBytes(x)) })))
            .ToArray();
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.InvokeModelWithResponseStreamAsync(It.IsAny<InvokeModelWithResponseStreamRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new InvokeModelWithResponseStreamResponse { Body = new ResponseStream(Frames(frames)) });

        return (new BedrockProvider(client.Object, model), client);
    }

    internal static BedrockProvider Converse(Stream body, Action<ConverseStreamRequest>? capture = null, TimeProvider? time = null)
    {
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.ConverseStreamAsync(It.IsAny<ConverseStreamRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ConverseStreamRequest, CancellationToken>((x, _) => capture?.Invoke(x))
            .ReturnsAsync(() => new ConverseStreamResponse { Stream = new ConverseStreamOutput(body) });

        return new BedrockProvider(client.Object, "deepseek.v3.2", time);
    }

    // AWS's event stream encoding, one message per event; a type that starts with '!' is an exception.
    internal static MemoryStream Frames(params (string Type, string Json)[] events)
    {
        return new MemoryStream(events.SelectMany(x => Frame(x.Type, x.Json)).ToArray());
    }

    private static byte[] Frame(string type, string json)
    {
        var failure = type.StartsWith('!');
        var headers = new List<IEventStreamHeader>
        {
            Header(":message-type", failure ? "exception" : "event"),
            Header(failure ? ":exception-type" : ":event-type", type.TrimStart('!')),
            Header(":content-type", "application/json")
        };

        return new EventStreamMessage(headers, Encoding.UTF8.GetBytes(json)).ToByteArray();
    }

    private static EventStreamHeader Header(string name, string value)
    {
        var header = new EventStreamHeader(name);
        header.SetString(value);

        return header;
    }
}
