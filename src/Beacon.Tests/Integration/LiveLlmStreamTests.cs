using System.Diagnostics;
using System.Text.RegularExpressions;
using Beacon.AI.Models.Configuration;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Ai;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Integration;

/// <summary>
/// Streaming against the real services: the provider its registration builds, through the request queue, with nothing
/// stubbed. Each provider is ignored unless its own variables are set, and CI sets none; a run sends a few short, paid
/// requests. Run it with <c>--filter FullyQualifiedName~LiveLlm</c>:
/// <list type="bullet">
/// <item>Azure OpenAI: <see cref="AzureEndpointEnvVar"/>, <see cref="AzureKeyEnvVar"/>, <see cref="AzureDeploymentEnvVar"/>
/// and, for the fast model too, <see cref="AzureFastDeploymentEnvVar"/>.</item>
/// <item>OpenAI: <see cref="OpenAiKeyEnvVar"/>; Claude: <see cref="ClaudeKeyEnvVar"/>; both on Beacon's default fast model.</item>
/// <item>Bedrock: <see cref="BedrockModelEnvVar"/> with the default AWS credentials and <c>AWS_REGION</c>.</item>
/// </list>
/// A key is read inside the test that sends it. It is never part of a test's name, output or assertion message.
/// </summary>
[TestFixture]
public class LiveLlmStreamTests
{
    public const string AzureEndpointEnvVar = "BEACON_LIVE_LLM_AZURE_ENDPOINT";
    public const string AzureKeyEnvVar = "BEACON_LIVE_LLM_AZURE_KEY";
    public const string AzureDeploymentEnvVar = "BEACON_LIVE_LLM_AZURE_DEPLOYMENT";
    public const string AzureFastDeploymentEnvVar = "BEACON_LIVE_LLM_AZURE_FAST_DEPLOYMENT";
    public const string OpenAiKeyEnvVar = "BEACON_LIVE_LLM_OPENAI_KEY";
    public const string ClaudeKeyEnvVar = "BEACON_LIVE_LLM_CLAUDE_KEY";
    public const string BedrockModelEnvVar = "BEACON_LIVE_LLM_BEDROCK_MODEL";
    public const string BedrockRegionEnvVar = "AWS_REGION";

    private const string WrongKey = "beacon-live-test-wrong-key";

    // Room for a reasoning model, whose thinking counts as output too.
    private const int MaxTokens = 1000;

    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Promptly = TimeSpan.FromSeconds(5);

    public enum LiveProvider
    {
        AzureOpenAi,
        AzureOpenAiFast,
        OpenAi,
        Claude,
        Bedrock
    }

    [Test]
    public async Task AStream_ArrivesInParts_AndEndsWithItsReportedUsage([Values] LiveProvider live)
    {
        var provider = Create(live);
        using var timeout = new CancellationTokenSource(TestTimeout);
        var updates = new List<LlmStreamUpdate>();

        await foreach (var update in Queue().EnqueueStreamAsync(provider, Counting(to: 30), timeout.Token))
        {
            updates.Add(update);
        }

        var completion = updates[^1].Completion;
        TestContext.Out.WriteLine(
            $"{live}: {updates.Count} updates, {completion?.InputTokens} input and {completion?.OutputTokens} output tokens, estimated: {completion?.UsageEstimated}, truncated: {completion?.Truncated}.");
        updates.Count(x => x.Delta.Length > 0).Should().BeGreaterThan(1, "the answer is streamed, not delivered whole");
        updates.SkipLast(1).Should().OnlyContain(x => x.Completion == null);
        completion.Should().NotBeNull();
        completion!.Content.Should().NotBeNullOrWhiteSpace();
        completion.Content.Should().Be(string.Concat(updates.Select(x => x.Delta)));
        completion.InputTokens.Should().BePositive();
        completion.OutputTokens.Should().BePositive();
        completion.UsageEstimated.Should().BeFalse("the service reports its usage");
    }

    [Test]
    public async Task AWholeCompletion_OfTheSamePrompt_StillWorks([Values] LiveProvider live)
    {
        var provider = Create(live);
        using var timeout = new CancellationTokenSource(TestTimeout);

        var response = await Queue().EnqueueRequestAsync(provider, Counting(to: 30), timeout.Token);

        TestContext.Out.WriteLine($"{live}: {response.InputTokens} input and {response.OutputTokens} output tokens, truncated: {response.Truncated}.");
        response.Content.Should().NotBeNullOrWhiteSpace();
        response.InputTokens.Should().BePositive();
        response.OutputTokens.Should().BePositive();
    }

    [Test]
    public async Task ACancelledStream_EndsPromptly_AndFreesItsSlot([Values] LiveProvider live)
    {
        var provider = Create(live);
        var queue = Queue();
        using var timeout = new CancellationTokenSource(TestTimeout);
        using var reader = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var sinceCancelled = new Stopwatch();

        // Long enough that most of the answer is still to come at its first text.
        var reading = async () =>
        {
            await foreach (var update in queue.EnqueueStreamAsync(provider, Counting(to: 300), reader.Token))
            {
                if (update.Delta.Length > 0 && !sinceCancelled.IsRunning)
                {
                    sinceCancelled.Start();
                    await reader.CancelAsync();
                }
            }
        };

        await reading.Should().ThrowAsync<OperationCanceledException>();
        sinceCancelled.Stop();
        timeout.IsCancellationRequested.Should().BeFalse("the reader cancelled the stream, not the test's own timeout");
        TestContext.Out.WriteLine($"{live}: the stream ended {sinceCancelled.ElapsedMilliseconds} ms after it was cancelled.");
        sinceCancelled.Elapsed.Should().BePositive().And.BeLessThan(Promptly);

        // The queue has one slot and fails a request as busy when none comes free within its wait.
        var next = await queue.EnqueueRequestAsync(provider, Counting(to: 3), timeout.Token);
        next.Content.Should().NotBeNullOrWhiteSpace();
    }

    [Test]
    public async Task AWrongKey_FailsInBeaconsWords([Values] LiveProvider live)
    {
        var provider = Create(live, wrongKey: true);
        using var timeout = new CancellationTokenSource(TestTimeout);
        Exception? failure = null;

        try
        {
            await foreach (var update in Queue().EnqueueStreamAsync(provider, Counting(to: 3), timeout.Token))
            {
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        // Compared here, so that a failed assertion quotes neither the message nor the key.
        var type = failure?.GetType().Name ?? "no exception";
        var inBeaconsWords = failure is not null && Regex.IsMatch(failure.Message, RefusalPattern(live), RegexOptions.None, TimeSpan.FromSeconds(1));
        var quotesTheKey = failure is not null && failure.ToString().Contains(WrongKey, StringComparison.OrdinalIgnoreCase);
        inBeaconsWords.Should().BeTrue($"the refusal ({type}) carries Beacon's wording only");
        quotesTheKey.Should().BeFalse($"the refusal ({type}) never quotes the key");
    }

    private static LlmRequestQueue Queue()
    {
        return new LlmRequestQueue(new ProviderLimits { MaxConcurrentRequests = 1, InteractiveQueueWaitSeconds = 5 });
    }

    private static LlmRequest Counting(int to)
    {
        return new LlmRequest
        {
            SystemPrompt = "Answer with the numbers only.",
            Messages = [new ChatMessage(ConversationRole.User, $"Count from 1 to {to}, separated by commas.")],
            MaxTokens = MaxTokens
        };
    }

    // The whole message: Beacon's sentence with the status and, at most, the service's error code.
    private static string RefusalPattern(LiveProvider live)
    {
        return live switch
        {
            LiveProvider.AzureOpenAi or LiveProvider.AzureOpenAiFast => @"\AAzure OpenAI returned HTTP 401( \([a-z0-9_.\-]{1,64}\))?\.\z",
            LiveProvider.OpenAi => @"\AOpenAI returned HTTP 401( \([a-z0-9_.\-]{1,64}\))?\.\z",
            LiveProvider.Claude => @"\AClaude API returned HTTP 401\.\z",
            LiveProvider.Bedrock => $@"\A{Regex.Escape(BedrockProvider.ExpiredCredentialsMessage)} \([A-Za-z]+\)\z",
            _ => throw new ArgumentOutOfRangeException(nameof(live))
        };
    }

    // Built as the provider manager builds it. Ignores the test when the provider's variables are not set.
    internal static ILlmProvider Create(LiveProvider live, bool wrongKey = false)
    {
        switch (live)
        {
            case LiveProvider.AzureOpenAi:
            case LiveProvider.AzureOpenAiFast:
                {
                    var fast = live == LiveProvider.AzureOpenAiFast;
                    var configuration = new LlmConfiguration
                    {
                        Provider = AiProvider.AzureOpenAI,
                        Endpoint = Required(AzureEndpointEnvVar),
                        ApiKey = Key(AzureKeyEnvVar, wrongKey),
                        Model = Required(AzureDeploymentEnvVar),
                        FastModel = fast ? Required(AzureFastDeploymentEnvVar) : null
                    };

                    return new AzureOpenAiProviderRegistration().Create(configuration, fast);
                }

            case LiveProvider.OpenAi:
                return new OpenAiProviderRegistration().Create(
                    new LlmConfiguration { Provider = AiProvider.OpenAI, ApiKey = Key(OpenAiKeyEnvVar, wrongKey) },
                    fast: true);

            case LiveProvider.Claude:
                return new ClaudeProviderRegistration().Create(
                    new LlmConfiguration { Provider = AiProvider.Claude, ApiKey = Key(ClaudeKeyEnvVar, wrongKey) },
                    fast: true);

            case LiveProvider.Bedrock:
                {
                    var configuration = new LlmConfiguration
                    {
                        Provider = AiProvider.Bedrock,
                        Model = Required(BedrockModelEnvVar),
                        Region = Required(BedrockRegionEnvVar),
                        BedrockAuthMode = wrongKey ? BedrockAuthMode.AccessKey : BedrockAuthMode.IamRole,
                        AwsAccessKeyId = wrongKey ? WrongKey : null,
                        AwsSecretAccessKey = wrongKey ? WrongKey : null
                    };

                    return new BedrockRegistration().Create(configuration, fast: false);
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(live));
        }
    }

    // The real key is required for the wrong-key test too: without it the provider is not under test.
    private static string Key(string variable, bool wrongKey)
    {
        var key = Required(variable);

        return wrongKey ? WrongKey : key;
    }

    private static string Required(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable)?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            Assert.Ignore($"{variable} is not set.");
        }

        return value!;
    }
}
