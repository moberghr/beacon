using System.Text;
using System.Text.Json;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime.Documents;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;
using FluentAssertions;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// Tool calling on Bedrock: Claude in its own format, the Converse models through Converse's tool blocks, whole and
/// streamed, and Llama and unlisted models, which take no tools.
/// </summary>
[TestFixture]
[CancelAfter(20_000)]
public class BedrockToolCallingTests
{
    private const string Claude = "eu.anthropic.claude-sonnet-5-5";
    private const string Nova = "eu.amazon.nova-2-lite-v1:0";
    private const string DeepSeek = "deepseek.v3.2";
    private const string Llama = "meta.llama3-1-8b";

    private const string ClaudeContent =
        """[{"type":"thinking","thinking":"","signature":"SIG=="},{"type":"tool_use","id":"toolu_1","name":"describe","input":{"name":"loans"}},{"type":"tool_use","id":"toolu_2","name":"now","input":{}}]""";

    private static readonly LlmToolCall Call = LlmToolCallingTests.Calls[0];

    [Test]
    public async Task Claude_SendsTheTools_ReturnsTheCall_AndTakesItsResult()
    {
        var bodies = new List<string>();
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.InvokeModelAsync(It.IsAny<InvokeModelRequest>(), It.IsAny<CancellationToken>()))
            .Callback<InvokeModelRequest, CancellationToken>((x, _) => bodies.Add(Encoding.UTF8.GetString(x.Body.ToArray())))
            .ReturnsAsync(() => new InvokeModelResponse
            {
                Body = new MemoryStream(Encoding.UTF8.GetBytes(
                    $$"""{"content":{{ClaudeContent}},"usage":{"input_tokens":3,"output_tokens":4},"stop_reason":"tool_use"}"""))
            });
        var provider = new BedrockProvider(client.Object, Claude);

        var response = await provider.CompleteAsync(LlmToolCallingTests.ToolRequest());
        var next = LlmToolCallingTests.RoundTrip(response);
        next.Messages.Add(new ChatMessage(Beacon.Core.Data.Enums.ConversationRole.User, "Go on.") { CacheBreakpoint = true });
        await provider.CompleteAsync(next);

        provider.SupportsTools().Should().BeTrue();
        bodies[1].Should().NotContain("cache_control", "Bedrock requests ask for no caching");
        response.ToolCalls.Should().Equal(LlmToolCallingTests.Calls);
        response.Truncated.Should().BeFalse();
        using var first = JsonDocument.Parse(bodies[0]);
        first.RootElement.GetProperty("tools")[0].GetProperty("name").GetString().Should().Be("describe");
        using var second = JsonDocument.Parse(bodies[1]);
        var messages = second.RootElement.GetProperty("messages");
        messages.GetArrayLength().Should().Be(3);
        LlmToolCallingTests.AssertSameJson(messages[1].GetProperty("content").GetRawText(), ClaudeContent);
        messages[2].GetProperty("role").GetString().Should().Be("user");
        messages[2].GetProperty("content")[0].GetProperty("type").GetString().Should().Be("tool_result");
        messages[2].GetProperty("content")[1].GetProperty("is_error").GetBoolean().Should().BeTrue();
        second.RootElement.GetProperty("system").GetString().Should().Be("You are terse.");
    }

    [Test]
    public async Task Claude_StreamsTheCall()
    {
        var provider = BedrockStreamTests.Invoke(
            Claude,
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"SIG=="}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_1","name":"describe","input":{}}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"name\":\"loans\"}"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_2","name":"now","input":{}}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"input_tokens":3,"output_tokens":4}}""",
            """{"type":"message_stop"}""").Provider;

        var updates = await LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest());

        updates.Select(x => x.ToolCall).Should().Equal(LlmToolCallingTests.Calls[0], LlmToolCallingTests.Calls[1], null);
        updates[^1].Completion!.ToolCalls.Should().Equal(LlmToolCallingTests.Calls);
        LlmToolCallingTests.AssertSameJson(updates[^1].Completion!.ProviderContent!.Json, ClaudeContent);
    }

    // One payload over the bound is refused before it is copied; no call reaches the reader.
    [Test]
    public async Task Claude_AnArgumentsPayloadOverTheBound_IsRefused()
    {
        var provider = BedrockStreamTests.Invoke(
            Claude,
            """{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"toolu_1","name":"describe","input":{}}}""",
            $$$$"""{"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{{{{new string('x', (int)BedrockProvider.MaxResponseBytes)}}}}"}}""").Provider;
        var received = new List<LlmStreamUpdate>();

        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, received, LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("AWS Bedrock returned a response larger than *");

        received.Should().BeEmpty();
    }

    [Test]
    public async Task Converse_SendsTheTools_AndReturnsTheCall()
    {
        ConverseRequest? sent = null;
        var client = ConverseClient(x => sent = x, StopReason.Tool_use);

        var response = await new BedrockProvider(client.Object, DeepSeek).CompleteAsync(LlmToolCallingTests.ToolRequest());

        response.ToolCalls.Should().Equal(Call);
        response.Content.Should().BeEmpty();
        response.Truncated.Should().BeFalse();
        var tool = sent!.ToolConfig.Tools.Single().ToolSpec;
        tool.Name.Should().Be("describe");
        tool.Description.Should().Be("Describes a table.");
        LlmToolCallingTests.AssertSameJson(
            BedrockTools.ToJson(tool.InputSchema.Json),
            LlmToolCallingTests.ToolRequest().Tools[0].ParametersSchema.GetRawText());
    }

    // Only Amazon Nova takes a status on a result; another model would refuse the request.
    [TestCase(Nova, "error")]
    [TestCase(DeepSeek, null)]
    public async Task Converse_SendsTheResults_AsToolResultBlocks(string model, string? status)
    {
        ConverseRequest? sent = null;
        var client = ConverseClient(x => sent = x, StopReason.End_turn);
        var request = LlmToolCallingTests.RoundTrip(new LlmResponse { Content = " ", ToolCalls = LlmToolCallingTests.Calls });
        request.Messages[2] = ChatMessage.ForToolResult("toolu_1", string.Empty);

        await new BedrockProvider(client.Object, model).CompleteAsync(request);

        sent!.System.Single().Text.Should().Be("You are terse.");
        sent.Messages.Select(x => x.Role.Value).Should().Equal("user", "assistant", "user");
        var uses = sent.Messages[1].Content.Select(x => x.ToolUse).ToList();
        uses.Select(x => x.ToolUseId).Should().Equal("toolu_1", "toolu_2");
        BedrockTools.ToJson(uses[0].Input).Should().Be(Call.ArgumentsJson);
        var results = sent.Messages[2].Content.Select(x => x.ToolResult).ToList();
        results.Select(x => x.ToolUseId).Should().Equal("toolu_1", "toolu_2");
        results.Select(x => x.Content.Single().Text).Should().Equal("(no output)", "failed");
        results[0].Status.Should().BeNull();
        results[1].Status?.Value.Should().Be(status);
        (results[1].Status is null).Should().Be(status is null);
    }

    [Test]
    public async Task Converse_StreamsTheCalls()
    {
        ConverseStreamRequest? sent = null;
        var provider = BedrockStreamTests.Converse(
            BedrockStreamTests.Frames(
                ("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"text":"Looking."}}"""),
                ("contentBlockStop", """{"contentBlockIndex":0}"""),
                ("contentBlockStart", """{"contentBlockIndex":1,"start":{"toolUse":{"toolUseId":"toolu_1","name":"describe"}}}"""),
                ("contentBlockDelta", """{"contentBlockIndex":1,"delta":{"toolUse":{"input":"{\"name\":"}}}"""),
                ("contentBlockDelta", """{"contentBlockIndex":1,"delta":{"toolUse":{"input":"\"loans\"}"}}}"""),
                ("contentBlockStop", """{"contentBlockIndex":1}"""),
                ("contentBlockStart", """{"contentBlockIndex":2,"start":{"toolUse":{"toolUseId":"toolu_2","name":"now"}}}"""),
                ("contentBlockStop", """{"contentBlockIndex":2}"""),
                ("messageStop", """{"stopReason":"tool_use"}"""),
                ("metadata", """{"usage":{"inputTokens":9,"outputTokens":3,"totalTokens":12},"metrics":{"latencyMs":1}}""")),
            x => sent = x);

        var updates = await LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest());

        sent!.ToolConfig.Tools.Should().ContainSingle();
        updates.Select(x => x.Delta).Should().Equal("Looking.", string.Empty, string.Empty, string.Empty);
        updates.Select(x => x.ToolCall).Should().Equal(null, LlmToolCallingTests.Calls[0], LlmToolCallingTests.Calls[1], null);
        updates[^1].Completion!.ToolCalls.Should().Equal(LlmToolCallingTests.Calls);
        updates[^1].Completion!.Truncated.Should().BeFalse();
    }

    [Test]
    public async Task Converse_ACallThatNeverEnds_IsAStreamCutShort()
    {
        var provider = BedrockStreamTests.Converse(BedrockStreamTests.Frames(
            ("contentBlockStart", """{"contentBlockIndex":0,"start":{"toolUse":{"toolUseId":"toolu_1","name":"describe"}}}"""),
            ("messageStop", """{"stopReason":"tool_use"}""")));

        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<LlmTransientException>();
    }

    // AWS refuses an empty tool configuration, so a request without tools must carry none.
    [Test]
    public async Task Converse_ARequestWithoutTools_CarriesNoToolConfiguration()
    {
        ConverseRequest? whole = null;
        ConverseStreamRequest? streamed = null;
        var client = ConverseClient(x => whole = x, StopReason.End_turn);
        var stream = BedrockStreamTests.Converse(
            BedrockStreamTests.Frames(("messageStop", """{"stopReason":"end_turn"}""")),
            x => streamed = x);

        await new BedrockProvider(client.Object, DeepSeek).CompleteAsync(OpenAiCompatibleProviderTests.GoldenRequest());
        await LlmProviderStreamTests.ReadAsync(stream);

        whole!.ToolConfig.Should().BeNull();
        streamed!.ToolConfig.Should().BeNull();
    }

    [TestCase("max_tokens", true)]
    [TestCase("tool_use", false)]
    public async Task Converse_AStreamedCall_IsMarkedTruncatedWhenCutOff_AndCountedWithoutUsage(string reason, bool truncated)
    {
        var provider = BedrockStreamTests.Converse(BedrockStreamTests.Frames(
            ("contentBlockStart", """{"contentBlockIndex":0,"start":{"toolUse":{"toolUseId":"toolu_1","name":"describe"}}}"""),
            ("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"toolUse":{"input":"{\"name\":\"loans\"}"}}}"""),
            ("contentBlockStop", """{"contentBlockIndex":0}"""),
            ("messageStop", $$"""{"stopReason":"{{reason}}"}""")));

        var completion = (await LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest()))[^1].Completion!;

        completion.Truncated.Should().Be(truncated);
        completion.UsageEstimated.Should().BeTrue();
        completion.OutputTokens.Should().Be(6, "the call is 24 characters");
    }

    [Test]
    public async Task Converse_ArgumentsLargerThanTheCap_FailTheStream()
    {
        var piece = $$$$"""{"contentBlockIndex":0,"delta":{"toolUse":{"input":"{{{{new string('x', 1024 * 1024)}}}}"}}}""";
        var provider = BedrockStreamTests.Converse(BedrockStreamTests.Frames(
            Enumerable
                .Repeat(("contentBlockDelta", piece), 9)
                .Prepend(("contentBlockStart", """{"contentBlockIndex":0,"start":{"toolUse":{"toolUseId":"a","name":"now"}}}"""))
                .ToArray()));

        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("*larger than*");
    }

    // The limit is on the JSON as written: a backslash takes two bytes and the last character twelve.
    [TestCase("\\", 2)]
    [TestCase("a", 1)]
    [TestCase("\"", 6)]
    [TestCase("č", 6)]
    [TestCase("😀", 12)]
    public void TheCap_CountsWhatIsWritten_InNamesAndValues(string character, int bytes)
    {
        var text = string.Concat(Enumerable.Repeat(character, 1000));
        foreach (var (document, overhead) in new[]
        {
            (new Document(text), 2),
            (new Document(new Dictionary<string, Document> { [text] = new(true) }), 9)
        })
        {
            var size = (bytes * 1000) + overhead;

            BedrockTools.ToJson(document, size, () => new AiServiceException("limit")).Should().HaveLength(size);
            FluentActions.Invoking(() => BedrockTools.ToJson(document, (bytes * 1000) - 1, () => new AiServiceException("limit")))
                .Should().ThrowExactly<AiServiceException>();
        }
    }

    [Test]
    public async Task Converse_CallsThatOnlyBegin_AreHeldToTheCapToo()
    {
        var provider = BedrockStreamTests.Converse(BedrockStreamTests.Frames(
            Enumerable
                .Range(0, 40_000)
                .Select(x => ("contentBlockStart", $$$$"""{"contentBlockIndex":{{{{x}}}},"start":{"toolUse":{"toolUseId":"","name":""}}}"""))
                .ToArray()));

        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("*larger than*");
    }

    [Test]
    public async Task Converse_ARepeatedPropertyInACallSentBack_KeepsItsLastValue()
    {
        ConverseRequest? sent = null;
        var client = ConverseClient(x => sent = x, StopReason.End_turn);
        var request = LlmToolCallingTests.ToolRequest();
        var call = new LlmToolCall("a", "now", """{"a":1,"b":{"c":1,"c":[2]},"a":"x"}""");
        request.Messages.Add(ChatMessage.FromResponse(new LlmResponse { Content = string.Empty, ToolCalls = [call] }));
        request.Messages.Add(ChatMessage.ForToolResult("a", "ok"));

        await new BedrockProvider(client.Object, DeepSeek).CompleteAsync(request);

        LlmToolCallingTests.AssertSameJson(BedrockTools.ToJson(sent!.Messages[^2].Content.Single().ToolUse.Input), """{"a":"x","b":{"c":[2]}}""");
    }

    [Test]
    public async Task Converse_ACallAFilterCutOff_IsMarkedTruncated()
    {
        var client = ConverseClient(_ => { }, StopReason.Content_filtered);

        var response = await new BedrockProvider(client.Object, DeepSeek).CompleteAsync(LlmToolCallingTests.ToolRequest());

        response.ToolCalls.Should().ContainSingle();
        response.Truncated.Should().BeTrue();
    }

    // AWS: "This model doesn't support tool use in streaming mode". Such a model answers whole.
    [Test]
    public async Task AModelThatStreamsNoTools_AnswersWhole()
    {
        var client = ConverseClient(_ => { }, StopReason.Tool_use);
        var provider = new BedrockProvider(client.Object, "mistral.mistral-large-2402-v1:0");

        var updates = await LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest());

        updates.Select(x => x.ToolCall).Should().Equal(Call, null);
        updates[^1].Completion!.ToolCalls.Should().Equal(Call);
        client.Verify(x => x.ConverseStreamAsync(It.IsAny<ConverseStreamRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task AWholeAnswerWithoutUsage_IsEstimatedAndPriced_WhenItIsStreamed()
    {
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var response = CallResponse(StopReason.Tool_use);
                response.Usage = null;

                return response;
            });
        var provider = new BedrockProvider(client.Object, "mistral.mistral-large-2402-v1:0");

        var completion = (await LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest()))[^1].Completion!;

        completion.UsageEstimated.Should().BeTrue();
        completion.InputTokens.Should().BePositive();
        completion.OutputTokens.Should().Be(6, "the call is 24 characters");
        completion.Cost.Should().BePositive();
        completion.ToolCalls.Should().Equal(Call);
        completion.Truncated.Should().BeFalse();
    }

    // 6 MiB of arguments: with 1 Mi characters of three bytes each the answer passes 8 MiB, though not 8 Mi characters.
    [TestCase(1, false)]
    [TestCase(1024 * 1024, true)]
    public async Task Converse_AnAnswerIsHeldToTheCap_InBytes(int characters, bool refused)
    {
        var client = AnsweringClient(new string('中', characters), new Document(new Dictionary<string, Document> { ["a"] = new(new string('x', 6 * 1024 * 1024)) }));

        var answer = () => new BedrockProvider(client.Object, DeepSeek).CompleteAsync(LlmToolCallingTests.ToolRequest());

        if (refused)
        {
            await answer.Should().ThrowExactlyAsync<AiServiceException>().WithMessage("*larger than*");

            return;
        }

        (await answer()).ToolCalls.Should().ContainSingle();
    }

    [Test]
    public void ArgumentsPastTheirLimit_StopBeforeTheyAreWrittenWhole()
    {
        var item = new Document(new string('x', 100));
        var document = new Document(Enumerable.Repeat(item, 1000).ToList());

        FluentActions.Invoking(() => BedrockTools.ToJson(document, 1000, () => new AiServiceException("limit")))
            .Should().ThrowExactly<AiServiceException>().WithMessage("limit");
        BedrockTools.ToJson(document, 200_000, () => new AiServiceException("limit")).Length.Should().Be(103_001);
    }

    [TestCase(Llama)]
    [TestCase("anthropic.claude-v2:1")]
    [TestCase("anthropic.claude-instant-v1")]
    [TestCase("deepseek.r1-v1:0")]
    [TestCase("mistral.mistral-7b-instruct-v0:2")]
    [TestCase("arn:aws:bedrock:eu-west-1:123456789012:application-inference-profile/abc123")]
    public async Task AModelWithoutTools_SaysSo_AndRefusesTheRequestUnsent(string model)
    {
        var client = new Mock<IAmazonBedrockRuntime>(MockBehavior.Strict);
        var provider = new BedrockProvider(client.Object, model);

        provider.SupportsTools().Should().BeFalse();
        await FluentActions.Awaiting(() => provider.CompleteAsync(LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();
        await FluentActions.Awaiting(() => LlmProviderStreamTests.ReadAsync(provider, null, LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();
    }

    [Test]
    public void AJsonDocument_KeepsItsValues_ThroughBedrocksForm()
    {
        const string json = """{"text":"č\"","whole":9007199254740993,"part":0.25,"yes":true,"no":false,"none":null,"list":[1,[],{}]}""";
        using var document = JsonDocument.Parse(json);

        LlmToolCallingTests.AssertSameJson(BedrockTools.ToJson(BedrockTools.ToDocument(document.RootElement)), json);
    }

    // The SDK holds a number as a long or a double: what neither holds exactly is sent back as text, never rounded.
    [TestCase("9223372036854775807", "9223372036854775807")]
    [TestCase("1234567890.12", "1234567890.12")]
    [TestCase("1.0", "1")]
    [TestCase("9007199254740993.0", "9007199254740993")]
    [TestCase("-9.007199254740993e15", "-9007199254740993")]
    [TestCase("9223372036854775808", "\"9223372036854775808\"")]
    [TestCase("1.00000000000000000000000000000001", "\"1.00000000000000000000000000000001\"")]
    [TestCase("10000000000000000001", "\"10000000000000000001\"")]
    [TestCase("0.12345678901234567890", "\"0.12345678901234567890\"")]
    [TestCase("1e400", "\"1e400\"")]
    [TestCase("1e-99999999999", "\"1e-99999999999\"")]
    public async Task Converse_ANumberInACallSentBack_KeepsItsValue(string written, string sentBack)
    {
        ConverseRequest? sent = null;
        var client = ConverseClient(x => sent = x, StopReason.End_turn);
        var call = new LlmToolCall("toolu_1", "describe", $$$"""{"v":[{{{written}}}]}""");
        var request = LlmToolCallingTests.ToolRequest();
        request.Messages.Add(ChatMessage.FromResponse(new LlmResponse { Content = string.Empty, ToolCalls = [call] }));
        request.Messages.Add(ChatMessage.ForToolResult(call.Id, "ok"));

        await new BedrockProvider(client.Object, DeepSeek).CompleteAsync(request);

        BedrockTools.ToJson(sent!.Messages[^2].Content.Single().ToolUse.Input).Should().Be($$$"""{"v":[{{{sentBack}}}]}""");
    }

    [TestCase("9007199254740993.0", 9007199254740993)]
    [TestCase("9.007199254740993e15", 9007199254740993)]
    [TestCase("-9007199254740993.00", -9007199254740993)]
    public void AWholeNumberInDecimalNotation_GoesToTheSdkAsAnInteger_AlsoInASchema(string number, long expected)
    {
        using var schema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"amount\":{\"maximum\":" + number + "}}}");
        var tool = new LlmToolDefinition("pay", "Pays.", schema.RootElement);

        var maximum = BedrockTools.ToDocument(tool.ParametersSchema).AsDictionary()["properties"].AsDictionary()["amount"].AsDictionary()["maximum"];

        maximum.IsLong().Should().BeTrue();
        maximum.AsLong().Should().Be(expected);
    }

    internal static ConverseResponse CallResponse(StopReason stopReason)
    {
        using var input = JsonDocument.Parse(Call.ArgumentsJson);

        return new ConverseResponse
        {
            Output = new ConverseOutput
            {
                Message = new Message
                {
                    Role = ConversationRole.Assistant,
                    Content =
                    [
                        new ContentBlock
                        {
                            ToolUse = new ToolUseBlock { ToolUseId = Call.Id, Name = Call.Name, Input = BedrockTools.ToDocument(input.RootElement) }
                        }
                    ]
                }
            },
            StopReason = stopReason,
            Usage = new TokenUsage { InputTokens = 3, OutputTokens = 4, TotalTokens = 7 }
        };
    }

    private static Mock<IAmazonBedrockRuntime> AnsweringClient(string text, Document input)
    {
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var response = CallResponse(StopReason.Tool_use);
                response.Output.Message.Content[0].ToolUse.Input = input;
                response.Output.Message.Content.Insert(0, new ContentBlock { Text = text });

                return response;
            });

        return client;
    }

    private static Mock<IAmazonBedrockRuntime> ConverseClient(Action<ConverseRequest> capture, StopReason stopReason)
    {
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ConverseRequest, CancellationToken>((x, _) => capture(x))
            .ReturnsAsync(() => CallResponse(stopReason));

        return client;
    }
}
