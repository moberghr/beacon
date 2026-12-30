using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Beacon.AI.Handlers.AdminSettings;
using Beacon.AI.Models.Configuration;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.Models.Settings;
using Beacon.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using AiLlmResponse = Beacon.Core.Models.Ai.LlmResponse;

namespace Beacon.Tests.Unit.LlmProviders;

/// <summary>
/// A provider that holds a client of its own (Bedrock) is disposed when a new configuration replaces it and after a
/// connection test: its client is disposed once the calls already sending on it have ended, and it sends no new call.
/// </summary>
[TestFixture]
public class LlmProviderDisposalTests
{
    private static readonly LlmConfiguration Host = new()
    {
        Provider = AiProvider.OpenAI,
        ApiKey = "host-key",
        Model = "model-a",
        FastModel = "model-a-mini",
        Limits = new ProviderLimits { MaxConcurrentRequests = 4 }
    };

    [Test]
    public async Task Bedrock_DisposedWhileIdle_DisposesItsClient_AndSendsNoFurtherCall()
    {
        var client = Client(Task.FromResult(Response()));
        var provider = new BedrockProvider(client.Object, "deepseek.v3.2");

        provider.Dispose();
        var act = () => provider.CompleteAsync(Request());

        client.Verify(x => x.Dispose(), Times.Once);
        await act.Should().ThrowExactlyAsync<LlmProviderRetiredException>().WithMessage(BedrockProvider.RetiredMessage);
        client.Verify(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task Bedrock_DisposedDuringACall_DisposesItsClientOnceTheCallEnds()
    {
        var answer = new TaskCompletionSource<ConverseResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = Client(answer.Task);
        var provider = new BedrockProvider(client.Object, "deepseek.v3.2");

        var call = provider.CompleteAsync(Request());
        provider.Dispose();
        provider.Dispose();

        client.Verify(x => x.Dispose(), Times.Never, "the call already sending keeps its client");
        answer.SetResult(Response());
        var response = await call;

        response.Content.Should().Be("OK");
        client.Verify(x => x.Dispose(), Times.Once);
    }

    [Test]
    public async Task Bedrock_DisposedDuringACall_RefusesANewCall_WhileTheFirstKeepsItsClient()
    {
        var answer = new TaskCompletionSource<ConverseResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = Client(answer.Task);
        var provider = new BedrockProvider(client.Object, "deepseek.v3.2");

        var call = provider.CompleteAsync(Request());
        provider.Dispose();
        var late = () => provider.CompleteAsync(Request());

        await late.Should().ThrowExactlyAsync<LlmProviderRetiredException>().WithMessage(BedrockProvider.RetiredMessage);
        client.Verify(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        client.Verify(x => x.Dispose(), Times.Never, "the call already sending keeps its client");
        answer.SetResult(Response());
        (await call).Content.Should().Be("OK");
        client.Verify(x => x.Dispose(), Times.Once);
    }

    [Test]
    public async Task Delegating_AProviderReplacedWhileTheRequestWaited_SendsItOnceToTheNewProvider()
    {
        var registration = new RetiringRegistration();
        var manager = Manager(registration);
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(Host.Limits));
        var replaced = (RetiringProvider)manager.CurrentProvider!;
        registration.BeforeFirstCall = () => manager.UpdateConfiguration(
            new AppSettingsData { LlmProvider = AiProvider.OpenAI, LlmApiKey = "stored-key", LlmModel = "model-b", LlmFastModel = "model-b-mini" });

        var response = await delegating.CompleteAsync(Request());

        response.Content.Should().Be("OK");
        replaced.Disposed.Should().BeTrue();
        replaced.Calls.Should().Be(1, "the queue does not retry a retired provider");
        var current = (RetiringProvider)manager.CurrentProvider!;
        current.Should().NotBeSameAs(replaced);
        current.Calls.Should().Be(1);
    }

    [Test]
    public async Task Delegating_AProviderReplacedWhileAStreamWaited_StreamsOnceFromTheNewProvider()
    {
        var registration = new RetiringRegistration();
        var manager = Manager(registration);
        ILlmProvider delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(Host.Limits));
        var replaced = (RetiringProvider)manager.CurrentProvider!;
        registration.BeforeFirstCall = () => manager.UpdateConfiguration(
            new AppSettingsData { LlmProvider = AiProvider.OpenAI, LlmApiKey = "stored-key", LlmModel = "model-b", LlmFastModel = "model-b-mini" });

        var updates = await LlmProviderStreamTests.ReadAsync(delegating);

        updates.Select(x => x.Delta).Should().Equal("OK", string.Empty);
        updates[^1].Completion!.Content.Should().Be("OK");
        replaced.Calls.Should().Be(1);
        ((RetiringProvider)manager.CurrentProvider!).Calls.Should().Be(1);
    }

    [Test]
    public async Task Delegating_TheActiveProviderRetired_PassesTheRefusalOn()
    {
        var registration = new RetiringRegistration();
        var manager = Manager(registration);
        var delegating = new DelegatingLlmProvider(manager, new LlmRequestQueue(Host.Limits));
        var active = (RetiringProvider)manager.CurrentProvider!;
        active.Dispose();

        var act = () => delegating.CompleteAsync(Request());

        await act.Should().ThrowExactlyAsync<LlmProviderRetiredException>();
        active.Calls.Should().Be(1);
    }

    [Test]
    public void Manager_ANewConfiguration_DisposesTheProvidersItReplaces()
    {
        var registration = new DisposableRegistration();
        var manager = Manager(registration);
        var main = (DisposableProvider)manager.CurrentProvider!;
        var fast = (DisposableProvider)manager.FastProvider!;

        manager.UpdateConfiguration(new AppSettingsData { LlmProvider = AiProvider.OpenAI, LlmApiKey = "stored-key", LlmModel = "model-b", LlmFastModel = "model-b-mini" });

        main.Disposed.Should().BeTrue();
        fast.Disposed.Should().BeTrue();
        ((DisposableProvider)manager.CurrentProvider!).Disposed.Should().BeFalse();
        ((DisposableProvider)manager.FastProvider!).Disposed.Should().BeFalse();
    }

    [Test]
    public void Manager_ASaveThatKeepsTheProviders_DisposesNothing()
    {
        var registration = new DisposableRegistration();
        var manager = Manager(registration);
        var main = (DisposableProvider)manager.CurrentProvider!;

        manager.UpdateConfiguration(new AppSettingsData { LlmMaxConcurrentRequests = 3 });

        manager.CurrentProvider.Should().BeSameAs(main);
        registration.Created.Should().OnlyContain(x => !x.Disposed);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ConnectionTest_DisposesItsProvider_AfterTheTest(bool succeeds)
    {
        var registration = new DisposableRegistration { Fails = !succeeds };
        var tester = new LlmConnectionTester(new LlmRequestQueue(1, 0), [registration]);

        var result = await tester.TestAsync(
            new LlmConnectionTestParameters(
                Provider: AiProvider.OpenAI,
                Model: "model-a",
                Region: null,
                BedrockAuthMode: BedrockAuthMode.IamRole,
                ApiKey: "key",
                Endpoint: null,
                SessionToken: null,
                AwsAccessKeyId: null,
                AwsSecretAccessKey: null),
            CancellationToken.None);

        result.Ok.Should().Be(succeeds);
        registration.Created.Should().ContainSingle().Which.Disposed.Should().BeTrue();
    }

    private static LlmProviderManager Manager(ILlmProviderRegistration registration)
    {
        LlmProviderManager? manager = null;
        manager = new LlmProviderManager(
            Host,
            new LlmProviderFactory(() => manager?.CurrentConfiguration ?? Host, [registration]),
            new LlmRequestQueue(Host.Limits),
            NullLogger<LlmProviderManager>.Instance);

        return manager;
    }

    private static Mock<IAmazonBedrockRuntime> Client(Task<ConverseResponse> answer)
    {
        var client = new Mock<IAmazonBedrockRuntime>();
        client
            .Setup(x => x.ConverseAsync(It.IsAny<ConverseRequest>(), It.IsAny<CancellationToken>()))
            .Returns(answer);

        return client;
    }

    private static ConverseResponse Response()
    {
        return new ConverseResponse
        {
            Output = new ConverseOutput { Message = new Message { Role = Amazon.BedrockRuntime.ConversationRole.Assistant, Content = [new ContentBlock { Text = "OK" }] } },
            StopReason = StopReason.End_turn,
            Usage = new TokenUsage { InputTokens = 1, OutputTokens = 1, TotalTokens = 2 }
        };
    }

    private static LlmRequest Request()
    {
        return new LlmRequest { Messages = [new ChatMessage(Beacon.Core.Data.Enums.ConversationRole.User, "ping")], MaxTokens = 16, Temperature = 0m };
    }

    // Providers that refuse unsent once disposed, as Bedrock does; BeforeFirstCall runs inside the first call of any of them.
    private sealed class RetiringRegistration : ILlmProviderRegistration
    {
        public Action? BeforeFirstCall { get; set; }

        public AiProvider Provider => AiProvider.OpenAI;

        public bool RequiresApiKey => true;

        public ILlmProvider Create(LlmConfiguration configuration, bool fast)
        {
            return new RetiringProvider(this);
        }
    }

    private sealed class RetiringProvider(RetiringRegistration owner) : ILlmProvider, IDisposable
    {
        public int Calls { get; private set; }

        public bool Disposed { get; private set; }

        public Task<AiLlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            var beforeFirstCall = owner.BeforeFirstCall;
            owner.BeforeFirstCall = null;
            beforeFirstCall?.Invoke();

            return Disposed
                ? Task.FromException<AiLlmResponse>(new LlmProviderRetiredException("retired"))
                : Task.FromResult(new AiLlmResponse { Content = "OK", Model = "model-b" });
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(1));
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    private sealed class DisposableRegistration : ILlmProviderRegistration
    {
        public bool Fails { get; init; }

        public List<DisposableProvider> Created { get; } = [];

        public AiProvider Provider => AiProvider.OpenAI;

        public bool RequiresApiKey => true;

        public ILlmProvider Create(LlmConfiguration configuration, bool fast)
        {
            var provider = new DisposableProvider(Fails);
            Created.Add(provider);

            return provider;
        }
    }

    private sealed class DisposableProvider(bool fails) : ILlmProvider, IDisposable
    {
        public bool Disposed { get; private set; }

        public Task<AiLlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        {
            return fails
                ? Task.FromException<AiLlmResponse>(new AiServiceException("refused"))
                : Task.FromResult(new AiLlmResponse { Content = "OK", Model = "model-a" });
        }

        public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TokenCount(1));
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }
}
