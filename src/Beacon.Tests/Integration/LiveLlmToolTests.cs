using System.Text.Json;
using Beacon.AI.Models.Configuration;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Ai;
using FluentAssertions;
using NUnit.Framework;
using static Beacon.Tests.Integration.LiveLlmStreamTests;

namespace Beacon.Tests.Integration;

/// <summary>
/// Tool calling against the real services, whole and streamed, through the request queue. The providers and the variables
/// that turn them on are those of <see cref="LiveLlmStreamTests"/>; each is ignored without them. A test sends two short,
/// paid requests. Run it with <c>--filter FullyQualifiedName~LiveLlmTool</c>.
/// </summary>
[TestFixture]
public class LiveLlmToolTests
{
    private const string ToolName = "get_stock_level";

    // Only the tool's result holds it, so an answer that names it has read the result.
    private const string StockLevel = "48213";

    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(2);

    [Test]
    public async Task AToolCall_AndItsResult_ProduceAnAnswer([Values] LiveProvider live, [Values] bool stream)
    {
        var provider = Create(live);
        using var timeout = new CancellationTokenSource(TestTimeout);
        var queue = new LlmRequestQueue(new ProviderLimits { MaxConcurrentRequests = 1, InteractiveQueueWaitSeconds = 5 });
        var request = StockRequest();
        provider.SupportsTools().Should().BeTrue();

        var called = await SendAsync(queue, provider, request, stream, timeout.Token);

        Report(live, stream, "call", called);
        called.Truncated.Should().BeFalse();
        called.ToolCalls.Should().NotBeEmpty();
        foreach (var call in called.ToolCalls)
        {
            call.Id.Should().NotBeNullOrEmpty();
            call.Name.Should().Be(ToolName);
            using var arguments = JsonDocument.Parse(call.ArgumentsJson);
            arguments.RootElement.GetProperty("item").GetString().Should().Contain("A-17");
        }

        AssertReportedUsage(called);

        request.Messages.Add(ChatMessage.FromResponse(called));
        foreach (var call in called.ToolCalls)
        {
            request.Messages.Add(ChatMessage.ForToolResult(call.Id, $"{StockLevel} pieces"));
        }

        var answered = await SendAsync(queue, provider, request, stream, timeout.Token);

        Report(live, stream, "answer", answered);
        answered.Truncated.Should().BeFalse();
        answered.ToolCalls.Should().BeEmpty();

        // A model may write the number with a thousands separator.
        string.Concat(answered.Content.Where(char.IsAsciiDigit)).Should().Contain(StockLevel);
        AssertReportedUsage(answered);
    }

    private static async Task<LlmResponse> SendAsync(
        LlmRequestQueue queue,
        ILlmProvider provider,
        LlmRequest request,
        bool stream,
        CancellationToken cancellationToken)
    {
        if (!stream)
        {
            return await queue.EnqueueRequestAsync(provider, request, cancellationToken);
        }

        var updates = new List<LlmStreamUpdate>();
        await foreach (var update in queue.EnqueueStreamAsync(provider, request, cancellationToken))
        {
            updates.Add(update);
        }

        var completion = updates[^1].Completion;
        completion.Should().NotBeNull();
        completion!.Content.Should().Be(string.Concat(updates.Select(x => x.Delta)));
        completion.ToolCalls.Should().Equal(updates
            .Where(x => x.ToolCall is not null)
            .Select(x => x.ToolCall!));

        return completion;
    }

    private static LlmRequest StockRequest()
    {
        using var schema = JsonDocument.Parse(
            """{"type":"object","properties":{"item":{"type":"string","description":"The item's code."}},"required":["item"],"additionalProperties":false}""");

        return new LlmRequest
        {
            SystemPrompt = "Look stock levels up with the tool, never guess one. Then answer in one short sentence that gives the number in digits.",
            Messages = [new ChatMessage(ConversationRole.User, "How many pieces of item A-17 are in stock?")],
            Tools = [new LlmToolDefinition(ToolName, "Returns how many pieces of an item are in stock.", schema.RootElement)],
            MaxTokens = 1000
        };
    }

    private static void AssertReportedUsage(LlmResponse response)
    {
        response.InputTokens.Should().BePositive();
        response.OutputTokens.Should().BePositive();
        response.UsageEstimated.Should().BeFalse("the service reports its usage");
    }

    private static void Report(LiveProvider live, bool stream, string step, LlmResponse response)
    {
        TestContext.Out.WriteLine(
            $"{live}, {(stream ? "streamed" : "whole")}, {step}: {response.ToolCalls.Count} tool calls, {response.InputTokens} input and {response.OutputTokens} output tokens, estimated: {response.UsageEstimated}, truncated: {response.Truncated}.");
    }
}
