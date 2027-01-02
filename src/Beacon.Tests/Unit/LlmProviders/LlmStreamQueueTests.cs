using System.Runtime.CompilerServices;
using Beacon.AI.Models.Configuration;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// A streamed completion through the request queue: it takes a slot and reserves its request and token estimate as a
/// whole completion does, holds the slot until the stream ends or is left, gives back what a cancelled, abandoned or
/// failed stream never used, and is retried only before its first update.
/// </summary>
[TestFixture]
[CancelAfter(10_000)]
public class LlmStreamQueueTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [Test]
    public async Task AStream_DeliversItsUpdatesInOrder_EndingWithTheCompletion()
    {
        var queue = CreateQueue(new ProviderLimits());

        var updates = await ReadAsync(queue.EnqueueStreamAsync(Streaming("SELECT", " 1"), new LlmRequest()));

        updates.Select(x => x.Delta).Should().Equal("SELECT", " 1", string.Empty);
        updates.Select(x => x.Completion?.Content).Should().Equal(null, null, "SELECT 1");
    }

    [Test]
    public async Task AStream_HoldsItsSlot_UntilItEnds()
    {
        var queue = CreateQueue(new ProviderLimits { MaxConcurrentRequests = 1 });
        await using var stream = queue.EnqueueStreamAsync(Streaming("a", "b"), new LlmRequest()).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).Should().BeTrue();

        var waiting = queue.EnqueueRequestAsync(Streaming(), new LlmRequest());

        waiting.IsCompleted.Should().BeFalse("the stream still holds the only slot");
        while (await stream.MoveNextAsync())
        {
        }

        (await waiting.WaitAsync(Guard)).Content.Should().Be("whole");
    }

    [Test]
    public async Task AnAbandonedBackgroundStream_GivesBothItsSlotsBack_AndEndsTheProvidersCall()
    {
        var queue = CreateQueue(new ProviderLimits { MaxConcurrentRequests = 1 });
        var provider = Streaming("a", "b");
        var background = new LlmRequest { Priority = LlmRequestPriority.Background };

        await ReadFirstAsync(queue.EnqueueStreamAsync(provider, background));

        provider.Ended.Should().Be(1);
        var next = queue.EnqueueRequestAsync(Streaming(), background);
        next.IsCompleted.Should().BeTrue();
        await next;
    }

    [Test]
    public async Task AStream_ReservesItsEstimate_WhileItRuns_AndSettlesWithTheReportedUsage()
    {
        var queue = CreateQueue(TokensPerMinute(1000));
        var provider = Streaming("a");
        provider.Usage = (50, 50);
        await using var stream = queue.EnqueueStreamAsync(provider, Estimated(600)).GetAsyncEnumerator();
        await stream.MoveNextAsync();

        var second = queue.EnqueueRequestAsync(Streaming(), Estimated(600));
        second.IsCompleted.Should().BeFalse("the running stream holds 600 of the 1000 tokens");
        while (await stream.MoveNextAsync())
        {
        }

        (await second.WaitAsync(Guard)).Content.Should().Be("whole", "the stream used 100 tokens, which leaves 900");
    }

    [Test]
    public async Task ACompletedStreamWithoutUsage_IsChargedItsPromptAndText_AndMarkedEstimated()
    {
        var log = new LogRecorder();
        var queue = CreateQueue(TokensPerMinute(1000), log);

        var updates = await ReadAsync(queue.EnqueueStreamAsync(Streaming(new string('x', 400)), Prompted(400, maxTokens: 800)));

        var completion = updates[^1].Completion!;
        completion.Content.Should().HaveLength(400);
        completion.InputTokens.Should().Be(100);
        completion.OutputTokens.Should().Be(100);
        completion.UsageEstimated.Should().BeTrue();
        log.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning)
            .Which.Message.Should().Be("An LLM stream completed without reporting its usage: its tokens are estimated.");
        await AssertTokensLeftAsync(queue, 800);
    }

    [Test]
    public async Task ACompletedStreamThatReportsItsUsage_IsPassedOnUnchanged()
    {
        var log = new LogRecorder();
        var provider = Streaming("a");
        provider.Usage = (50, 60);

        var updates = await ReadAsync(CreateQueue(TokensPerMinute(1000), log).EnqueueStreamAsync(provider, Estimated(600)));

        updates[^1].Completion.Should().Be(new LlmResponse { Content = "a", InputTokens = 50, OutputTokens = 60 });
        log.Entries.Should().NotContain(x => x.Level == LogLevel.Warning);
    }

    [Test]
    public async Task AModelWithoutAPrice_IsWarnedAboutOnce_WholeAndStreamed()
    {
        var log = new LogRecorder();
        var queue = CreateQueue(TokensPerMinute(1000), log);
        foreach (var model in new[] { "next-model", "next-model", "other-model" })
        {
            var provider = Streaming("a");
            provider.Usage = (5, 5);
            provider.ModelWithoutPrice = model;
            await queue.EnqueueRequestAsync(provider, Estimated(10));
            await ReadAsync(queue.EnqueueStreamAsync(provider, Estimated(10)));
        }

        log.Entries
            .Where(x => x.Level == LogLevel.Warning)
            .Select(x => x.Message)
            .Should().Equal(
                "Beacon has no price for the model next-model: the cost of its calls is recorded at a default rate and is only an estimate.",
                "Beacon has no price for the model other-model: the cost of its calls is recorded at a default rate and is only an estimate.");
    }

    // A prompt served whole from the provider's cache reports no input tokens beside its cached ones: that is its usage.
    [TestCase(300, 0)]
    [TestCase(0, 300)]
    [TestCase(200, 100)]
    public async Task ACompletedStreamWithAFullyCachedPrompt_SettlesWithEveryReportedCategory(int cacheRead, int cacheWrite)
    {
        var queue = CreateQueue(TokensPerMinute(1000));
        var provider = Streaming("a");
        provider.Usage = (0, 50);
        provider.Cached = (cacheRead, cacheWrite);

        var updates = await ReadAsync(queue.EnqueueStreamAsync(provider, Estimated(600)));

        updates[^1].Completion!.InputTokens.Should().Be(0);
        updates[^1].Completion!.UsageEstimated.Should().BeFalse();
        await AssertTokensLeftAsync(queue, 650);
    }

    [Test]
    public async Task ACancelledStream_GivesBackWhatItDidNotUse()
    {
        var queue = CreateQueue(TokensPerMinute(1000));
        using var cancel = new CancellationTokenSource();
        var provider = Streaming(new string('x', 400), "never read");
        provider.BeforeUpdate = (index, token) => index == 1 ? Task.Delay(Timeout.InfiniteTimeSpan, token) : Task.CompletedTask;
        await using var stream = queue.EnqueueStreamAsync(provider, Prompted(400, maxTokens: 800), cancel.Token).GetAsyncEnumerator();
        await stream.MoveNextAsync();
        var next = stream.MoveNextAsync().AsTask();

        await cancel.CancelAsync();

        await FluentActions.Awaiting(() => next.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
        provider.Calls.Should().Be(1, "a cancelled stream is never retried");
        await AssertTokensLeftAsync(queue, 800);
    }

    [Test]
    public async Task AnAbandonedStream_GivesBackWhatItDidNotUse()
    {
        var queue = CreateQueue(TokensPerMinute(1000));

        await ReadFirstAsync(queue.EnqueueStreamAsync(Streaming(new string('x', 400), "b"), Prompted(400, maxTokens: 800)));

        await AssertTokensLeftAsync(queue, 800);
    }

    [Test]
    public async Task AFailedStream_GivesBackWhatItDidNotUse_AndIsNotRetriedOnceTextWasDelivered()
    {
        var queue = CreateQueue(TokensPerMinute(1000) with { MaxConcurrentRequests = 1 });
        var provider = Streaming(new string('x', 400), "b");
        provider.BeforeUpdate = (index, _) => index == 1 ? throw new LlmTransientException("gone") : Task.CompletedTask;
        var received = new List<LlmStreamUpdate>();

        await FluentActions.Awaiting(() => ReadAsync(queue.EnqueueStreamAsync(provider, Prompted(400, maxTokens: 800)), received))
            .Should().ThrowExactlyAsync<LlmTransientException>();

        received.Should().ContainSingle("a second attempt would repeat the text");
        provider.Calls.Should().Be(1);
        await AssertTokensLeftAsync(queue, 800);
    }

    [Test]
    public async Task AStreamThatFailsBeforeItsFirstUpdate_IsRetried_WithTheFailedAttemptsReservationGivenBack()
    {
        var queue = CreateQueue(TokensPerMinute(1000) with { MaxConcurrentRequests = 1 });
        var provider = Streaming("a");
        provider.Usage = (100, 100);
        provider.BeforeUpdate = (_, _) => provider.Calls == 1 ? throw new LlmTransientException("busy") : Task.CompletedTask;

        var updates = await ReadAsync(queue.EnqueueStreamAsync(provider, Prompted(400, maxTokens: 800)));

        updates[^1].Completion!.Content.Should().Be("a");
        provider.Calls.Should().Be(2, "the first attempt kept 100 of its 900 tokens, so the second found its 900");
        provider.Ended.Should().Be(2);
        await AssertTokensLeftAsync(queue, 700);
    }

    // A provider that is no async iterator throws from StreamAsync itself, before there is anything to read.
    [Test]
    public async Task AProviderThatThrowsWhileOpeningItsStream_IsRetried()
    {
        var queue = CreateQueue(TokensPerMinute(1000));
        var provider = new ThrowingOnOpenProvider(new LlmTransientException("busy"), failures: 1);

        var updates = await ReadAsync(queue.EnqueueStreamAsync(provider, Estimated(600)));

        updates[^1].Completion!.Content.Should().Be("whole");
        provider.Calls.Should().Be(2);
    }

    [Test]
    public async Task AToolRequest_IsRetriedToo_WhenItsStreamThrowsWhileOpening()
    {
        var provider = new ThrowingOnOpenProvider(new LlmTransientException("busy"), failures: 1);

        var updates = await ReadAsync(CreateQueue(TokensPerMinute(1000)).EnqueueStreamAsync(provider, LlmToolCallingTests.ToolRequest()));

        updates[^1].Completion!.Content.Should().Be("whole");
        provider.Calls.Should().Be(2);
    }

    [Test]
    public async Task ARetiredProviderThatThrowsWhileOpeningItsStream_GivesItsRequestBack()
    {
        var queue = CreateQueue(new ProviderLimits { RateLimitsEnabled = true, RequestsPerMinute = 1, TokensPerMinute = 0 });
        var provider = new ThrowingOnOpenProvider(new LlmProviderRetiredException("retired"), failures: 1);

        await FluentActions.Awaiting(() => ReadAsync(queue.EnqueueStreamAsync(provider, Estimated(1))))
            .Should().ThrowExactlyAsync<LlmProviderRetiredException>();

        var next = queue.EnqueueRequestAsync(Streaming(), Estimated(1));
        next.IsCompleted.Should().BeTrue("the refused request was never sent, so the minute's one request is still there");
        await next;
    }

    [Test]
    public async Task AStreamThatKeepsFailing_StopsAfterThreeAttempts_AndFreesItsSlot()
    {
        var queue = CreateQueue(new ProviderLimits { MaxConcurrentRequests = 1 });
        var provider = Streaming("a");
        provider.BeforeUpdate = (_, _) => throw new LlmTransientException("busy");

        await FluentActions.Awaiting(() => ReadAsync(queue.EnqueueStreamAsync(provider, new LlmRequest())))
            .Should().ThrowExactlyAsync<LlmTransientException>();

        provider.Calls.Should().Be(3);
        (await queue.EnqueueRequestAsync(Streaming(), new LlmRequest()).WaitAsync(Guard)).Content.Should().Be("whole");
    }

    [Test]
    public async Task AStreamARetiredProviderRefuses_WasNeverSent_AndGivesItsWholeReservationBack()
    {
        var queue = CreateQueue(TokensPerMinute(1000) with { RequestsPerMinute = 1 });
        var provider = Streaming("a");
        provider.BeforeUpdate = (_, _) => throw new LlmProviderRetiredException("replaced");

        await FluentActions.Awaiting(() => ReadAsync(queue.EnqueueStreamAsync(provider, Prompted(400, maxTokens: 800))))
            .Should().ThrowExactlyAsync<LlmProviderRetiredException>();

        provider.Calls.Should().Be(1);
        var next = queue.EnqueueRequestAsync(Streaming(), Estimated(1000));
        next.IsCompleted.Should().BeTrue("neither the request nor its tokens were used");
        await next;
    }

    [Test]
    public async Task ACompletionARetiredProviderRefuses_WasNeverSent_AndGivesItsWholeReservationBack()
    {
        var queue = CreateQueue(TokensPerMinute(1000) with { RequestsPerMinute = 1 });
        var retired = new Mock<ILlmProvider>();
        retired
            .Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new LlmProviderRetiredException("replaced"));

        await FluentActions.Awaiting(() => queue.EnqueueRequestAsync(retired.Object, Estimated(1000)))
            .Should().ThrowExactlyAsync<LlmProviderRetiredException>();

        var next = queue.EnqueueRequestAsync(Streaming(), Estimated(1000));
        next.IsCompleted.Should().BeTrue("neither the request nor its tokens were used");
        await next;
    }

    [Test]
    public async Task AStreamCancelledWhileItWaitsForASlot_NeverReachesTheProvider_AndGivesItsReservationBack()
    {
        var queue = CreateQueue(TokensPerMinute(1000) with { MaxConcurrentRequests = 1 });
        var running = queue.EnqueueStreamAsync(Streaming("abcd", "b"), Estimated(100)).GetAsyncEnumerator();
        await running.MoveNextAsync();
        using var cancel = new CancellationTokenSource();
        var refused = Streaming("a");
        var waiting = ReadAsync(queue.EnqueueStreamAsync(refused, Estimated(900), cancel.Token));

        await cancel.CancelAsync();

        await FluentActions.Awaiting(() => waiting.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
        refused.Calls.Should().Be(0);
        await running.DisposeAsync();
        await AssertTokensLeftAsync(queue, 999);
    }

    [Test]
    public async Task AStreamThatEndsWithoutItsCompletion_Fails()
    {
        var queue = CreateQueue(new ProviderLimits());
        var provider = Streaming("half an ans");
        provider.CutShort = true;

        await FluentActions.Awaiting(() => ReadAsync(queue.EnqueueStreamAsync(provider, new LlmRequest())))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("The LLM's answer ended before it was complete.");
    }

    [Test]
    public async Task AProviderThatCannotStream_DeliversItsWholeAnswerAsOneDelta_AndSettlesItsUsage()
    {
        var queue = CreateQueue(TokensPerMinute(1000));
        var provider = new WholeAnswerProvider(new LlmResponse { Content = "SELECT 1", InputTokens = 60, OutputTokens = 40 });

        var updates = await ReadAsync(queue.EnqueueStreamAsync(provider, Estimated(600)));

        updates.Should().HaveCount(2);
        updates[0].Should().Be(new LlmStreamUpdate { Delta = "SELECT 1" });
        updates[1].Completion.Should().BeSameAs(provider.Response);
        await AssertTokensLeftAsync(queue, 900);
    }

    [Test]
    public async Task ARequestWithTools_IsRefusedBeforeItWaits_WhenTheProviderTakesNone()
    {
        var queue = CreateQueue(TokensPerMinute(100_000));
        var provider = new ToolProvider(supportsTools: false);

        await FluentActions.Awaiting(() => queue.EnqueueRequestAsync(provider, LlmToolCallingTests.ToolRequest()))
            .Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();
        await FluentActions.Awaiting(() => ReadAsync(queue.EnqueueStreamAsync(provider, LlmToolCallingTests.ToolRequest())))
            .Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();

        provider.Calls.Should().Be(0);

        // A full bucket admits any request, so one ordinary request makes what is left measurable.
        await queue.EnqueueRequestAsync(Streaming(), Estimated(100));
        await AssertTokensLeftAsync(queue, 99_900);
    }

    [Test]
    public async Task AProviderThatCannotStream_StillStreamsItsToolCalls()
    {
        var updates = await ReadAsync(CreateQueue(new ProviderLimits())
            .EnqueueStreamAsync(new ToolProvider(supportsTools: true), LlmToolCallingTests.ToolRequest()));

        updates.Select(x => x.ToolCall).Should().Equal(LlmToolCallingTests.Calls[0], LlmToolCallingTests.Calls[1], null);
        updates[^1].Completion!.ToolCalls.Should().Equal(LlmToolCallingTests.Calls);
    }

    // The bucket holds what the prompt, the tools and the calls received come to at four characters a token.
    [Test]
    public async Task AStreamLeftAfterAToolCall_IsChargedForTheToolsAndTheCall()
    {
        var queue = CreateQueue(TokensPerMinute(10_000));
        var request = LlmToolCallingTests.ToolRequest();
        var tool = request.Tools[0];
        var prompt = request.SystemPrompt!.Length + request.Messages.Sum(x => x.Content.Length)
            + tool.Name.Length + tool.Description.Length + tool.ParametersSchema.GetRawText().Length;
        var received = LlmToolCallingTests.Calls[0].Name.Length + LlmToolCallingTests.Calls[0].ArgumentsJson.Length;

        await ReadFirstAsync(queue.EnqueueStreamAsync(new ToolProvider(supportsTools: true), request));

        await AssertTokensLeftAsync(queue, 10_000 - ((prompt + 3) / 4) - ((received + 3) / 4));
    }

    [Test]
    public void TheEstimate_CountsAToolRoundTrip()
    {
        var turn = new LlmResponse { Content = string.Empty, ToolCalls = [new LlmToolCall("a", "now", new string('x', 397))] };
        var without = LlmToolCallingTests.RoundTrip(new LlmResponse { Content = string.Empty });

        var added = LlmRequestQueue.EstimateTokens(LlmToolCallingTests.RoundTrip(turn)) - LlmRequestQueue.EstimateTokens(without);

        added.Should().Be(100);
    }

    // Exactly the given tokens are left in the bucket: a request for one more waits, one for that many runs at once.
    private static async Task AssertTokensLeftAsync(LlmRequestQueue queue, int tokens)
    {
        using var cancel = new CancellationTokenSource();
        var over = queue.EnqueueRequestAsync(Streaming(), Estimated(tokens + 1), cancel.Token);
        over.IsCompleted.Should().BeFalse("at most {0} tokens are left", tokens);
        await cancel.CancelAsync();
        await FluentActions.Awaiting(() => over.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();

        var within = queue.EnqueueRequestAsync(Streaming(), Estimated(tokens));
        within.IsCompleted.Should().BeTrue("at least {0} tokens are left", tokens);
        await within;
    }

    private static LlmRequestQueue CreateQueue(ProviderLimits limits, LogRecorder? log = null)
    {
        return new LlmRequestQueue(limits, new FakeTimeProvider(), () => 0, log?.For<LlmRequestQueue>());
    }

    private static ProviderLimits TokensPerMinute(int tokens)
    {
        return new ProviderLimits { RateLimitsEnabled = true, RequestsPerMinute = 0, TokensPerMinute = tokens };
    }

    private static LlmRequest Estimated(int maxTokens)
    {
        return new LlmRequest { MaxTokens = maxTokens };
    }

    private static LlmRequest Prompted(int characters, int maxTokens)
    {
        return new LlmRequest
        {
            Messages = [new ChatMessage(ConversationRole.User, new string('p', characters))],
            MaxTokens = maxTokens
        };
    }

    private static ScriptedProvider Streaming(params string[] deltas)
    {
        return new ScriptedProvider(deltas);
    }

    private static async Task ReadFirstAsync(IAsyncEnumerable<LlmStreamUpdate> stream)
    {
        await using var updates = stream.GetAsyncEnumerator();
        (await updates.MoveNextAsync()).Should().BeTrue();
    }

    // Guarded: a wait on the test clock, which nothing advances, must fail the test and not hang it.
    private static Task<List<LlmStreamUpdate>> ReadAsync(IAsyncEnumerable<LlmStreamUpdate> stream, List<LlmStreamUpdate>? into = null)
    {
        return ReadAllAsync(stream, into).WaitAsync(Guard);
    }

    private static async Task<List<LlmStreamUpdate>> ReadAllAsync(IAsyncEnumerable<LlmStreamUpdate> stream, List<LlmStreamUpdate>? into)
    {
        var updates = into ?? [];
        await foreach (var update in stream)
        {
            updates.Add(update);
        }

        return updates;
    }

    // Streams its deltas and then the completion; CompleteAsync answers at once and reports no usage.
    private sealed class ScriptedProvider(string[] deltas) : ILlmProvider
    {
        public int Calls { get; private set; }

        public int Ended { get; private set; }

        public (int Input, int Output) Usage { get; set; }

        public (int Read, int Write) Cached { get; set; }

        public bool CutShort { get; set; }

        public string? ModelWithoutPrice { get; set; }

        public Func<int, CancellationToken, Task> BeforeUpdate { get; set; } = (_, _) => Task.CompletedTask;

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new LlmResponse { Content = "whole", Model = ModelWithoutPrice!, PriceEstimated = ModelWithoutPrice is not null });
        }

        public async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            try
            {
                for (var i = 0; i < deltas.Length; i++)
                {
                    await BeforeUpdate(i, cancellationToken);

                    yield return new LlmStreamUpdate { Delta = deltas[i] };
                }

                if (CutShort)
                {
                    yield break;
                }

                yield return new LlmStreamUpdate
                {
                    Completion = new LlmResponse
                    {
                        Content = string.Concat(deltas),
                        Model = ModelWithoutPrice!,
                        PriceEstimated = ModelWithoutPrice is not null,
                        InputTokens = Usage.Input,
                        OutputTokens = Usage.Output,
                        CacheReadInputTokens = Cached.Read,
                        CacheWriteInputTokens = Cached.Write
                    }
                };
            }
            finally
            {
                Ended++;
            }
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(0));
        }
    }

    private sealed class ThrowingOnOpenProvider(Exception failure, int failures) : ILlmProvider
    {
        public int Calls { get; private set; }

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("A streamed request must not be completed whole.");
        }

        public bool SupportsTools(LlmTier tier = LlmTier.Default)
        {
            return true;
        }

        public IAsyncEnumerable<LlmStreamUpdate> StreamAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Calls <= failures)
            {
                throw failure;
            }

            ILlmProvider answering = new WholeAnswerProvider(new LlmResponse { Content = "whole", InputTokens = 1, OutputTokens = 1 });

            return answering.StreamAsync(request, cancellationToken);
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(0));
        }
    }

    private sealed class ToolProvider(bool supportsTools) : ILlmProvider
    {
        public int Calls { get; private set; }

        public bool SupportsTools(LlmTier tier = LlmTier.Default)
        {
            return supportsTools;
        }

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult(new LlmResponse { Content = string.Empty, ToolCalls = LlmToolCallingTests.Calls });
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(0));
        }
    }

    // Implements no StreamAsync, as a provider written before streaming.
    private sealed class WholeAnswerProvider(LlmResponse response) : ILlmProvider
    {
        public LlmResponse Response => response;

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(response);
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(0));
        }
    }
}
