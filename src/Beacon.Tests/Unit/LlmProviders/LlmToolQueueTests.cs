using System.Net;
using System.Text;
using System.Text.Json;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Beacon.AI.Models.Configuration;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;
using Beacon.Tests.Common;
using FluentAssertions;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// A tool call and the result sent back, for each provider family through the request queue: every request callers make goes
/// that way (§6.1), whole or streamed.
/// </summary>
[TestFixture]
[CancelAfter(20_000)]
public class LlmToolQueueTests
{
    private const string Key = TestCredentials.ProviderSecretKey;
    private const string Usage = """{"input_tokens":3,"output_tokens":4}""";
    private const string OpenAiCall = """[{"index":0,"id":"toolu_1","type":"function","function":{"name":"describe","arguments":"{\"name\":\"loans\"}"}}]""";
    private const string ResponsesCall = """{"type":"function_call","id":"fc_1","call_id":"toolu_1","name":"describe","arguments":"{\"name\":\"loans\"}","status":"completed"}""";
    private const string ClaudeCall = """{"type":"tool_use","id":"toolu_1","name":"describe","input":{"name":"loans"}}""";

    private static readonly string[] ClaudeEvents =
    [
        $$$"""{"type":"message_start","message":{"model":"m","usage":{{{Usage}}}}}""",
        """{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"toolu_1","name":"describe","input":{}}}""",
        """{"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":"{\"name\":\"loans\"}"}}""",
        """{"type":"content_block_stop","index":0}""",
        """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":4}}""",
        """{"type":"message_stop"}"""
    ];

    [Test]
    public async Task ACallAndItsResult_GoThroughTheQueue(
        [Values("openai", "openai-responses", "azure", "azure-responses", "claude", "bedrock-claude", "bedrock-converse")] string family,
        [Values] bool stream)
    {
        var sent = new List<string>();
        var provider = Provider(family, sent);
        var queue = Queue();

        var response = await SendAsync(queue, provider, LlmToolCallingTests.ToolRequest(), stream);
        await SendAsync(queue, provider, Answered(response), stream);

        provider.SupportsTools().Should().BeTrue();
        response.ToolCalls.Should().Equal(LlmToolCallingTests.Calls[0]);
        response.Truncated.Should().BeFalse();
        sent.Should().HaveCount(2);
        sent[0].Should().Contain("Describes a table.").And.NotContain("RESULT-9c1");
        sent[1].Split("RESULT-9c1").Should().HaveCount(2, "the result is sent once");
        sent[1].Split("toolu_1").Should().HaveCount(3, "the call and its result name the same id");
    }

    [Test]
    public async Task AModelWithoutTools_IsRefusedByTheQueue_WithNothingSent(
        [Values("openai", "azure", "claude", "bedrock-claude", "bedrock-converse")] string family,
        [Values] bool stream)
    {
        var sent = new List<string>();
        var provider = Provider(family, sent, supported: false);

        await FluentActions.Awaiting(() => SendAsync(Queue(), provider, LlmToolCallingTests.ToolRequest(), stream))
            .Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();

        provider.SupportsTools().Should().BeFalse();
        sent.Should().BeEmpty();
    }

    private static LlmRequest Answered(LlmResponse response)
    {
        var request = LlmToolCallingTests.ToolRequest();

        return request with
        {
            Messages =
            [
                .. request.Messages,
                ChatMessage.FromResponse(response),
                ChatMessage.ForToolResult(response.ToolCalls[0].Id, "RESULT-9c1")
            ]
        };
    }

    private static async Task<LlmResponse> SendAsync(LlmRequestQueue queue, ILlmProvider provider, LlmRequest request, bool stream)
    {
        if (!stream)
        {
            return await queue.EnqueueRequestAsync(provider, request);
        }

        LlmResponse? completion = null;
        await foreach (var update in queue.EnqueueStreamAsync(provider, request))
        {
            completion = update.Completion ?? completion;
        }

        return completion!;
    }

    private static LlmRequestQueue Queue()
    {
        return new LlmRequestQueue(new ProviderLimits(), TimeProvider.System, () => 0, null);
    }

#pragma warning disable CS0618 // The obsolete public wrappers must report and carry tools too.
    private static ILlmProvider Provider(string family, List<string> sent, bool supported = true)
    {
        return family switch
        {
            "openai" => new OpenAiProvider(OpenAiClient(sent), Key, supported ? "gpt-4o" : "o1-mini"),
            "openai-responses" => new OpenAiProvider(ResponsesClient(sent), Key, "gpt-6.2-sol"),
            "azure-responses" => new AzureOpenAiProvider(ResponsesClient(sent), "https://unit.openai.azure.com", Key, "prod-gpt-6.2-sol"),
            "azure" => new AzureOpenAiProvider(OpenAiClient(sent), "https://unit.openai.azure.com", Key, supported ? "prod-chat" : "o1-mini"),
            "claude" => new ClaudeProvider(ClaudeClient(sent), Key, supported ? "claude-sonnet-5-5" : "claude-2.1"),
            "bedrock-claude" => new BedrockProvider(Bedrock(sent), supported ? "eu.anthropic.claude-sonnet-5-5" : "anthropic.claude-v2:1"),
            _ => new BedrockProvider(Bedrock(sent), supported ? "deepseek.v3.2" : "deepseek.r1-v1:0")
        };
    }
#pragma warning restore CS0618

    private static HttpClient OpenAiClient(List<string> sent)
    {
        return Client(
            sent,
            $$$"""{"choices":[{"message":{"content":null,"tool_calls":{{{OpenAiCall}}}},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":3,"completion_tokens":4}}""",
            [
                $$$"""{"choices":[{"index":0,"delta":{"tool_calls":{{{OpenAiCall}}}},"finish_reason":null}]}""",
                """{"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""",
                """{"choices":[],"usage":{"prompt_tokens":3,"completion_tokens":4}}""",
                "[DONE]"
            ]);
    }

    private static HttpClient ResponsesClient(List<string> sent)
    {
        return Client(
            sent,
            $$$"""{"status":"completed","output":[{{{ResponsesCall}}}],"usage":{{{Usage}}}}""",
            [
                $$$"""{"type":"response.output_item.done","output_index":0,"item":{{{ResponsesCall}}}}""",
                $$$"""{"type":"response.completed","response":{"status":"completed","usage":{{{Usage}}}}}"""
            ]);
    }

    private static HttpClient ClaudeClient(List<string> sent)
    {
        return Client(sent, ClaudeAnswer(), ClaudeEvents);
    }

    private static string ClaudeAnswer()
    {
        return $$"""{"model":"m","content":[{{ClaudeCall}}],"usage":{{Usage}},"stop_reason":"tool_use"}""";
    }

    private static HttpClient Client(List<string> sent, string whole, string[] events)
    {
        return new HttpClient(new AnsweringHandler(sent, whole, events));
    }

    private static IAmazonBedrockRuntime Bedrock(List<string> sent)
    {
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.InvokeModelAsync(It.IsAny<InvokeModelRequest>(), It.IsAny<CancellationToken>()))
            .Callback<InvokeModelRequest, CancellationToken>((x, _) => sent.Add(Encoding.UTF8.GetString(x.Body.ToArray())))
            .ReturnsAsync(() => new InvokeModelResponse { Body = new MemoryStream(Encoding.UTF8.GetBytes(ClaudeAnswer())) });
        client
            .Setup(x => x.InvokeModelWithResponseStreamAsync(It.IsAny<InvokeModelWithResponseStreamRequest>(), It.IsAny<CancellationToken>()))
            .Callback<InvokeModelWithResponseStreamRequest, CancellationToken>((x, _) => sent.Add(Encoding.UTF8.GetString(x.Body.ToArray())))
            .ReturnsAsync(() => new InvokeModelWithResponseStreamResponse
            {
                Body = new ResponseStream(BedrockStreamTests.Frames(ClaudeEvents
                    .Select(x => ("chunk", JsonSerializer.Serialize(new { bytes = Convert.ToBase64String(Encoding.UTF8.GetBytes(x)) })))
                    .ToArray()))
            });
        client
            .Setup(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ConverseRequest, CancellationToken>((x, _) => sent.Add(Printed(x.Messages, x.ToolConfig)))
            .ReturnsAsync(() => BedrockToolCallingTests.CallResponse(StopReason.Tool_use));
        client
            .Setup(x => x.ConverseStreamAsync(It.IsAny<ConverseStreamRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ConverseStreamRequest, CancellationToken>((x, _) => sent.Add(Printed(x.Messages, x.ToolConfig)))
            .ReturnsAsync(() => new ConverseStreamResponse
            {
                Stream = new ConverseStreamOutput(BedrockStreamTests.Frames(
                    ("contentBlockStart", """{"contentBlockIndex":0,"start":{"toolUse":{"toolUseId":"toolu_1","name":"describe"}}}"""),
                    ("contentBlockDelta", """{"contentBlockIndex":0,"delta":{"toolUse":{"input":"{\"name\":\"loans\"}"}}}"""),
                    ("contentBlockStop", """{"contentBlockIndex":0}"""),
                    ("messageStop", """{"stopReason":"tool_use"}""")))
            });

        return client.Object;
    }

    // What Converse was given, as text, for the same checks as the JSON bodies.
    private static string Printed(List<Message> messages, ToolConfiguration tools)
    {
        var blocks = messages
            .SelectMany(x => x.Content)
            .Select(x => $"{x.Text}|{x.ToolUse?.ToolUseId}|{x.ToolResult?.ToolUseId}|{x.ToolResult?.Content[0].Text}");

        return string.Join('\n', blocks) + tools.Tools[0].ToolSpec.Description;
    }

    private sealed class AnsweringHandler(List<string> sent, string whole, string[] events) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            sent.Add(body);
            using var document = JsonDocument.Parse(body);
            var streams = document.RootElement.TryGetProperty("stream", out var stream) && stream.GetBoolean();
            var text = streams ? string.Concat(events.Select(x => $"data: {x}\n\n")) : whole;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(text, Encoding.UTF8, streams ? "text/event-stream" : "application/json")
            };
        }
    }
}
