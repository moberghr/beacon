using System.Runtime.CompilerServices;
using Beacon.AI.Models.Configuration;
using Beacon.AI.Services.LlmProviders;
using Beacon.AI.Services.Mcp;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Ai;
using Beacon.Core.Models.Settings;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.Notifications;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// Short classification calls (intent, data-source routing) are tagged <see cref="LlmTier.Fast"/>; the manager builds the
/// configured fast model next to the main provider and the delegating provider sends a fast request to it, falling back
/// to the main provider whenever there is none.
/// </summary>
[TestFixture]
public class FastModelTierTests
{
    [Test]
    public void Manager_WithADifferentFastModel_BuildsAFastProvider()
    {
        var registration = new FakeRegistration();

        var manager = NewManager(registration, Config(fastModel: "small"));

        manager.CurrentProvider.Should().BeSameAs(registration.Main);
        manager.FastProvider.Should().BeSameAs(registration.Fast);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    [TestCase("big")]
    public void Manager_WithoutADistinctFastModel_BuildsNoFastProvider(string? fastModel)
    {
        var registration = new FakeRegistration();

        var manager = NewManager(registration, Config(fastModel));

        manager.CurrentProvider.Should().BeSameAs(registration.Main);
        manager.FastProvider.Should().BeNull();
        registration.FastBuilds.Should().Be(0);
    }

    [Test]
    public void UpdateConfiguration_RebuildsTheFastProvider_AndDropsItWhenTheFastModelIsCleared()
    {
        var registration = new FakeRegistration();
        var manager = NewManager(registration, Config(fastModel: "small"));
        var first = manager.FastProvider;

        manager.UpdateConfiguration(Settings(fastModel: "smaller"));
        var second = manager.FastProvider;
        manager.UpdateConfiguration(Settings(fastModel: null));

        first.Should().NotBeNull();
        second.Should().NotBeNull().And.NotBeSameAs(first);
        manager.FastProvider.Should().BeNull();
        manager.CurrentProvider.Should().NotBeNull();
    }

    [Test]
    public void Manager_WhenTheFastProviderCannotBeBuilt_KeepsTheMainProvider_AndLogsNoValues()
    {
        var registration = new FakeRegistration { FailFast = true };
        var logger = new CapturingLogger<LlmProviderManager>();

        var manager = NewManager(registration, Config(fastModel: "small"), logger);
        manager.UpdateConfiguration(Settings(fastModel: "small"));

        manager.CurrentProvider.Should().NotBeNull();
        manager.FastProvider.Should().BeNull();
        logger.Entries.Should().Contain(x => x.Level == LogLevel.Warning);
        logger.TextAtOrAbove(LogLevel.Trace).Should()
            .Contain("InvalidOperationException")
            .And.NotContain("boom")
            .And.NotContain("small")
            .And.NotContain(TestCredentials.ProviderSecretKey);
    }

    [Test]
    public async Task Delegating_RoutesFastToTheFastProvider_AndDefaultToTheMainProvider()
    {
        var registration = new FakeRegistration();
        var delegating = NewDelegating(registration, Config(fastModel: "small"));

        await delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        await delegating.CompleteAsync(new LlmRequest());

        registration.Fast.Requests.Should().ContainSingle().Which.Tier.Should().Be(LlmTier.Fast);
        registration.Main.Requests.Should().ContainSingle().Which.Tier.Should().Be(LlmTier.Default);
    }

    [Test]
    public async Task Delegating_FastWithoutAFastProvider_UsesTheMainProvider()
    {
        var registration = new FakeRegistration();
        var delegating = NewDelegating(registration, Config(fastModel: null));

        var response = await delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });

        response.Content.Should().Be("main");
        registration.Main.Requests.Should().ContainSingle();
    }

    [TestCase("BIG")]
    [TestCase("  big ")]
    public void Manager_WithAFastModelEqualToTheModelIgnoringCaseAndWhitespace_BuildsNoFastProvider(string fastModel)
    {
        var registration = new FakeRegistration();

        var manager = NewManager(registration, Config(fastModel));

        manager.FastProvider.Should().BeNull();
        registration.FastBuilds.Should().Be(0);
    }

    [Test]
    public void UpdateConfiguration_ToABlankApiKey_LeavesNeitherAMainNorAFastProvider()
    {
        var manager = NewManager(new FakeRegistration(), Config(fastModel: "small"));

        manager.UpdateConfiguration(Settings(fastModel: "small", apiKey: ""));

        manager.CurrentProvider.Should().BeNull();
        manager.FastProvider.Should().BeNull();
    }

    [Test]
    public void UpdateConfiguration_ToAnUnregisteredProvider_LeavesNeitherAMainNorAFastProvider()
    {
        var manager = NewManager(new FakeRegistration(), Config(fastModel: "small"));

        manager.UpdateConfiguration(Settings(fastModel: "small", provider: AiProvider.Claude));

        manager.CurrentProvider.Should().BeNull();
        manager.FastProvider.Should().BeNull();
    }

    [Test]
    public void UpdateConfiguration_WithAChangedApiKeyAndTheSameFastModel_BuildsANewFastProvider()
    {
        var manager = NewManager(new FakeRegistration(), Config(fastModel: "small"));
        var first = manager.FastProvider;

        manager.UpdateConfiguration(Settings(fastModel: "small", apiKey: TestCredentials.ProviderSecretKey + "2"));

        first.Should().NotBeNull();
        manager.FastProvider.Should().NotBeNull().And.NotBeSameAs(first);
    }

    [Test]
    public void ActiveProvidersSnapshot_ReturnsTheMainAndFastProviderOfOneConfiguration()
    {
        var registration = new FakeRegistration();
        var manager = NewManager(registration, Config(fastModel: "small"));
        var oldMain = registration.Main;
        var oldFast = registration.Fast;

        manager.UpdateConfiguration(Settings(fastModel: "smaller"));
        var (main, fast) = manager.ActiveProvidersSnapshot;

        main.Should().BeSameAs(registration.Main).And.NotBeSameAs(oldMain);
        fast.Should().BeSameAs(registration.Fast).And.NotBeSameAs(oldFast);
        main.Should().BeSameAs(manager.CurrentProvider);
        fast.Should().BeSameAs(manager.FastProvider);
    }

    [Test]
    public async Task Delegating_WhenTheFastProviderFails_ServesTheRequestOnTheMainProvider_AndLogsFailureCodesOnly()
    {
        var registration = new FakeRegistration { FastSetup = x => x.Failure = new InvalidOperationException("boom small") };
        var logger = new CapturingLogger<DelegatingLlmProvider>();
        var delegating = NewDelegating(registration, Config(fastModel: "small"), logger);

        var response = await delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });

        response.Content.Should().Be("main");
        registration.Fast.Requests.Should().ContainSingle();
        registration.Main.Requests.Should().ContainSingle();
        logger.Entries.Should().ContainSingle(x => x.Level == LogLevel.Warning);
        logger.TextAtOrAbove(LogLevel.Trace).Should()
            .Contain("InvalidOperationException")
            .And.NotContain("boom")
            .And.NotContain("small");
    }

    [Test]
    public async Task Delegating_WhenTheConfigurationChangesDuringAFailingFastCall_FallsBackOnTheProviderActiveNow()
    {
        var gate = new TaskCompletionSource();
        var registration = new FakeRegistration
        {
            FastSetup = x =>
            {
                x.Gate = gate.Task;
                x.Failure = new InvalidOperationException("x");
            }
        };
        var manager = NewManager(registration, Config(fastModel: "small"));
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(1, 1));
        var retiredMain = registration.Main;

        var call = delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        manager.UpdateConfiguration(Settings(fastModel: "small", apiKey: TestCredentials.ProviderSecretKey + "2"));
        gate.SetResult();
        var response = await call;

        response.Content.Should().Be("main");
        retiredMain.Requests.Should().BeEmpty();
        registration.Main.Should().NotBeSameAs(retiredMain);
        registration.Main.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task Delegating_WhenTheProviderIsRemovedDuringAFailingFastCall_DoesNotFallBackOnTheRetiredProvider()
    {
        var gate = new TaskCompletionSource();
        var registration = new FakeRegistration
        {
            FastSetup = x =>
            {
                x.Gate = gate.Task;
                x.Failure = new InvalidOperationException("x");
            }
        };
        var manager = NewManager(registration, Config(fastModel: "small"));
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(1, 1));
        var retiredMain = registration.Main;

        var call = delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        manager.UpdateConfiguration(Settings(fastModel: "small", apiKey: ""));
        gate.SetResult();
        var act = () => call;

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not configured*");
        retiredMain.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task Delegating_WhenTheCallerCancelsDuringTheFastCall_DoesNotRetryOnTheMainProvider()
    {
        using var cts = new CancellationTokenSource();
        var registration = new FakeRegistration
        {
            FastSetup = x =>
            {
                x.OnCall = () => cts.Cancel();
                x.CancelWhenTokenCancelled = true;
            }
        };
        var delegating = NewDelegating(registration, Config(fastModel: "small"));

        var act = () => delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast }, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        registration.Main.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task Delegating_SendsFastRequestsThroughTheQueue_AndItsConcurrencyLimitApplies()
    {
        var gate = new TaskCompletionSource();
        var registration = new FakeRegistration { FastSetup = x => x.Gate = gate.Task };
        var delegating = NewDelegating(registration, Config(fastModel: "small"));

        var first = delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        var second = delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        await Task.Delay(200);
        var startedWhileGated = registration.Fast.Requests.Count;
        gate.SetResult();
        await Task.WhenAll(first, second);

        startedWhileGated.Should().Be(1);
        registration.Fast.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task Delegating_TheFallbackRequestAlsoGoesThroughTheQueue()
    {
        var gate = new TaskCompletionSource();
        var registration = new FakeRegistration
        {
            FastSetup = x => x.Failure = new InvalidOperationException("x"),
            MainSetup = x => x.Gate = gate.Task
        };
        var delegating = NewDelegating(registration, Config(fastModel: "small"));

        var first = delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        var second = delegating.CompleteAsync(new LlmRequest());
        await Task.Delay(200);
        var startedWhileGated = registration.Main.Requests.Count;
        gate.SetResult();
        await Task.WhenAll(first, second);

        startedWhileGated.Should().Be(1);
        registration.Main.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task IntentClassifier_SendsAFastTierRequest()
    {
        var llm = CapturingLlm("KNOWLEDGE");

        await new IntentClassifier().ClassifyAsync(llm.Object, "How do notifications work?", CancellationToken.None);

        llm.Invocations.Select(x => x.Arguments[0]).OfType<LlmRequest>()
            .Should().ContainSingle().Which.Tier.Should().Be(LlmTier.Fast);
    }

    [Test]
    public async Task DataSourceRouter_SendsAFastTierRequest()
    {
        var llm = CapturingLlm("""{ "sources": [] }""");
        var sources = new[] { 1, 2 }
            .Select(x => new Beacon.AI.Services.Knowledge.DataSourceKnowledge { DataSourceId = x, Name = $"Source {x}" })
            .ToList();

        await new DataSourceRouter(Microsoft.Extensions.Logging.Abstractions.NullLogger<DataSourceRouter>.Instance).RouteAsync(llm.Object, sources, "which orders shipped late?", CancellationToken.None);

        llm.Invocations.Select(x => x.Arguments[0]).OfType<LlmRequest>()
            .Should().ContainSingle().Which.Tier.Should().Be(LlmTier.Fast);
    }

    private static Mock<ILlmProvider> CapturingLlm(string content)
    {
        var llm = new Mock<ILlmProvider>();
        llm
            .Setup(x => x.CompleteAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse { Content = content });

        return llm;
    }

    private static LlmConfiguration Config(string? fastModel)
    {
        return new LlmConfiguration
        {
            Provider = AiProvider.OpenAI,
            ApiKey = TestCredentials.ProviderSecretKey,
            Model = "big",
            FastModel = fastModel,
        };
    }

    private static AppSettingsData Settings(string? fastModel, string? apiKey = TestCredentials.ProviderSecretKey, AiProvider provider = AiProvider.OpenAI)
    {
        return new AppSettingsData
        {
            LlmProvider = provider,
            LlmApiKey = apiKey,
            LlmModel = "big",
            LlmFastModel = fastModel,
        };
    }

    private static LlmProviderManager NewManager(FakeRegistration registration, LlmConfiguration config, ILogger<LlmProviderManager>? logger = null)
    {
        LlmProviderManager? manager = null;
        var factory = new LlmProviderFactory(() => manager?.CurrentConfiguration ?? config, [registration]);
        manager = new LlmProviderManager(config, factory, logger ?? new CapturingLogger<LlmProviderManager>());

        return manager;
    }

    private static DelegatingLlmProvider NewDelegating(FakeRegistration registration, LlmConfiguration config, ILogger<DelegatingLlmProvider>? logger = null)
    {
        return new DelegatingLlmProvider(NewManager(registration, config), new LlmRequestQueue(1, 1), logger);
    }

    [Test]
    public async Task AFastStreamThatFailsBeforeAnyText_IsServedByTheMainModel()
    {
        var registration = new FakeRegistration { FastSetup = x => x.Failure = new AiServiceException("down") };

        var updates = await ReadFastStreamAsync(NewDelegating(registration, Config("small")));

        updates.Select(x => x.Delta).Should().Equal("main", string.Empty);
        registration.Fast.Requests.Should().ContainSingle();
        registration.Main.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task AFastStreamThatFailsAfterText_IsNotStartedAgainOnTheMainModel()
    {
        var registration = new FakeRegistration { FastSetup = x => x.FailsAfterText = true };
        var received = new List<LlmStreamUpdate>();

        await FluentActions.Awaiting(() => ReadFastStreamAsync(NewDelegating(registration, Config("small")), received))
            .Should().ThrowExactlyAsync<AiServiceException>();

        received.Select(x => x.Delta).Should().Equal("fast");
        registration.Main.Requests.Should().BeEmpty();
    }

    [TestCase(true, true, true, true, "fast")]
    [TestCase(true, false, true, true, "main")]
    [TestCase(false, true, false, true, "fast")]
    [TestCase(false, false, false, false, null)]
    public async Task ToolSupport_IsReportedPerTier_AndAFastRequestWithToolsGoesToAModelThatTakesThem(
        bool main,
        bool fast,
        bool expectedDefault,
        bool expectedFast,
        string? servedBy)
    {
        var registration = new FakeRegistration { MainSetup = x => x.TakesTools = main, FastSetup = x => x.TakesTools = fast };
        var delegating = NewDelegating(registration, Config("small"));
        var request = LlmProviders.LlmToolCallingTests.ToolRequest() with { Tier = LlmTier.Fast };

        delegating.SupportsTools().Should().Be(expectedDefault);
        delegating.SupportsTools(LlmTier.Fast).Should().Be(expectedFast);
        if (servedBy is null)
        {
            await FluentActions.Awaiting(() => delegating.CompleteAsync(request)).Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();

            return;
        }

        (await delegating.CompleteAsync(request)).Content.Should().Be(servedBy);
    }

    [Test]
    public async Task AFastCallWithToolsThatFails_ReportsItsOwnFailure_WhenTheMainModelTakesNoTools()
    {
        var registration = new FakeRegistration
        {
            FastSetup = x =>
            {
                x.TakesTools = true;
                x.Failure = new AiServiceException("down");
            }
        };
        var request = LlmProviders.LlmToolCallingTests.ToolRequest() with { Tier = LlmTier.Fast };

        await FluentActions.Awaiting(() => NewDelegating(registration, Config("small")).CompleteAsync(request))
            .Should().ThrowExactlyAsync<AiServiceException>().WithMessage("down");

        registration.Main.Requests.Should().BeEmpty();
    }

    // A host's own provider may answer per tier: what it is asked is what the queue then checks.
    [TestCase(LlmTier.Default, false)]
    [TestCase(LlmTier.Fast, true)]
    public async Task TheMainModel_IsAskedForTheRequestedTier(LlmTier takes, bool served)
    {
        var registration = new FakeRegistration
        {
            MainSetup = x =>
            {
                x.TakesTools = true;
                x.OnlyTier = takes;
            }
        };
        var delegating = NewDelegating(registration, Config(fastModel: null));

        delegating.SupportsTools(LlmTier.Fast).Should().Be(served);
        var send = () => delegating.CompleteAsync(LlmProviders.LlmToolCallingTests.ToolRequest() with { Tier = LlmTier.Fast });
        if (served)
        {
            (await send()).Content.Should().Be("main");

            return;
        }

        await send.Should().ThrowExactlyAsync<LlmToolsNotSupportedException>();
    }

    [Test]
    public async Task AReplacedFastModel_HandsItsUnsentRequestToTheNewOne([Values] bool tools)
    {
        var gate = new TaskCompletionSource();
        var built = 0;
        var registration = new FakeRegistration
        {
            FastSetup = x =>
            {
                x.TakesTools = true;
                if (built++ == 0)
                {
                    x.Gate = gate.Task;
                    x.Failure = new LlmProviderRetiredException("replaced");
                }
            }
        };
        var manager = NewManager(registration, Config("small"));
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(1, 1));
        var request = (tools ? LlmProviders.LlmToolCallingTests.ToolRequest() : new LlmRequest()) with { Tier = LlmTier.Fast };

        var call = delegating.CompleteAsync(request);
        manager.UpdateConfiguration(Settings(fastModel: "small", apiKey: TestCredentials.ProviderSecretKey + "2"));
        gate.SetResult();

        (await call).Content.Should().Be("fast");
        registration.Fast.Requests.Should().ContainSingle();
        registration.Main.Requests.Should().BeEmpty();
    }

    // The replacement is tried once; without one the main model serves the request, as after any other failure.
    [TestCase("small", 2)]
    [TestCase(null, 1)]
    public async Task AFastModelThatStaysReplaced_FallsBackOnTheMainModel(string? newFastModel, int fastBuilt)
    {
        var gate = new TaskCompletionSource();
        var built = 0;
        var registration = new FakeRegistration
        {
            FastSetup = x =>
            {
                built++;
                x.Gate = gate.Task;
                x.Failure = new LlmProviderRetiredException("replaced");
            }
        };
        var manager = NewManager(registration, Config("small"));
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(1, 1));

        var call = delegating.CompleteAsync(new LlmRequest { Tier = LlmTier.Fast });
        manager.UpdateConfiguration(Settings(newFastModel, apiKey: TestCredentials.ProviderSecretKey + "2"));
        gate.SetResult();

        (await call).Content.Should().Be("main");
        built.Should().Be(fastBuilt);
        registration.Main.Requests.Should().ContainSingle();
    }

    // Waiting on the main model, because the old fast one takes no tools.
    [Test]
    public async Task AReplacedMainModel_HandsItsUnsentRequestToTheNewFastModel_WhenOnlyThatTakesTools([Values] bool stream)
    {
        var gate = new TaskCompletionSource();
        var mains = new List<RecordingProvider>();
        var fastBuilt = 0;
        var registration = new FakeRegistration
        {
            FastSetup = x => x.TakesTools = fastBuilt++ > 0,
            MainSetup = x =>
            {
                mains.Add(x);
                if (mains.Count == 1)
                {
                    x.TakesTools = true;
                    x.Gate = gate.Task;
                    x.Failure = new LlmProviderRetiredException("replaced");
                }
            }
        };
        var manager = NewManager(registration, Config("small"));
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(1, 1));
        var request = LlmProviders.LlmToolCallingTests.ToolRequest() with { Tier = LlmTier.Fast };

        var call = stream
            ? ContentOfStreamAsync(delegating, request)
            : ContentAsync(delegating, request);
        manager.UpdateConfiguration(Settings(fastModel: "small", apiKey: TestCredentials.ProviderSecretKey + "2"));
        gate.SetResult();

        (await call).Should().Be("fast");
        mains[0].Requests.Should().ContainSingle();
        mains[^1].Requests.Should().BeEmpty();
    }

    // The configuration changes again and again: the request is routed twice, never a third time.
    [Test]
    public async Task AProviderReplacedAgainAfterTheSecondRouting_EndsInItsFailure([Values] bool stream)
    {
        LlmProviderManager? manager = null;
        var changes = 0;
        var mains = new List<RecordingProvider>();
        var registration = new FakeRegistration
        {
            MainSetup = x =>
            {
                mains.Add(x);
                x.Failure = new LlmProviderRetiredException("replaced");
                x.OnCall = () => manager!.UpdateConfiguration(Settings(fastModel: null, apiKey: TestCredentials.ProviderSecretKey + (++changes + 1)));
            }
        };
        manager = NewManager(registration, Config(null));
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(1, 1));

        await FluentActions.Awaiting(() => stream ? ContentOfStreamAsync(delegating, new LlmRequest()) : ContentAsync(delegating, new LlmRequest()))
            .Should().ThrowExactlyAsync<LlmProviderRetiredException>();

        mains.Should().HaveCount(3, "the configuration changed during both attempts");
        mains.Select(x => x.Requests.Count).Should().Equal(1, 1, 0);
    }

    private static async Task<string> ContentAsync(ILlmProvider provider, LlmRequest request)
    {
        return (await provider.CompleteAsync(request)).Content;
    }

    private static async Task<string> ContentOfStreamAsync(ILlmProvider provider, LlmRequest request)
    {
        return (await LlmProviders.LlmProviderStreamTests.ReadAsync(provider, null, request))[^1].Completion!.Content;
    }

    private static Task<List<LlmStreamUpdate>> ReadFastStreamAsync(ILlmProvider provider, List<LlmStreamUpdate>? into = null)
    {
        return LlmProviders.LlmProviderStreamTests.ReadAsync(provider, into, new LlmRequest { Tier = LlmTier.Fast });
    }

    private sealed class RecordingProvider(string name) : ILlmProvider
    {
        public bool FailsAfterText { get; set; }

        public bool TakesTools { get; set; }

        public LlmTier? OnlyTier { get; set; }

        public bool SupportsTools(LlmTier tier = LlmTier.Default)
        {
            return TakesTools && (OnlyTier ?? tier) == tier;
        }

        public async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var response = await CompleteAsync(request, cancellationToken);

            yield return new LlmStreamUpdate { Delta = response.Content };

            if (FailsAfterText)
            {
                throw new AiServiceException("cut");
            }

            yield return new LlmStreamUpdate { Completion = response };
        }

        public List<LlmRequest> Requests { get; } = [];

        public Exception? Failure { get; set; }

        public Task? Gate { get; set; }

        public Action? OnCall { get; set; }

        public bool CancelWhenTokenCancelled { get; set; }

        public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            OnCall?.Invoke();
            if (CancelWhenTokenCancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (Gate is not null)
            {
                await Gate;
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            return new LlmResponse { Content = name };
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(1));
        }
    }

    private sealed class FakeRegistration : ILlmProviderRegistration
    {
        public AiProvider Provider => AiProvider.OpenAI;

        public bool RequiresApiKey => true;

        public bool FailFast { get; init; }

        public Action<RecordingProvider>? MainSetup { get; init; }

        public Action<RecordingProvider>? FastSetup { get; init; }

        public int FastBuilds { get; private set; }

        public RecordingProvider Main { get; private set; } = new("main");

        public RecordingProvider Fast { get; private set; } = new("fast");

        public ILlmProvider Create(LlmConfiguration configuration, bool fast)
        {
            if (!fast)
            {
                Main = new RecordingProvider("main");
                MainSetup?.Invoke(Main);

                return Main;
            }

            FastBuilds++;
            if (FailFast)
            {
                throw new InvalidOperationException("boom small");
            }

            Fast = new RecordingProvider("fast");
            FastSetup?.Invoke(Fast);

            return Fast;
        }
    }
}
