using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using Beacon.Core.Configuration;
using Beacon.Core.Http;
using Beacon.Core.KnowledgeSources;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The knowledge-source deployment lock and site host policy: nothing passes while <c>Beacon:KnowledgeSources:Enabled</c>
/// is off; a site must be an absolute https URL on the default port, without user part, query or fragment, on an ASCII
/// host name listed in <c>AllowedHosts</c> when the list is set; every refusal names the rule and never the URL, host or
/// any other value. The options validator refuses malformed host entries and a page budget out of range by position only,
/// and the regulated profile requires the host list while the feature is on.
/// </summary>
[TestFixture]
public class KnowledgeSourceHostPolicyTests
{
    private const string ListedHost = "acme.atlassian.net";

    [Test]
    public void AListedHttpsSite_IsAccepted_InTheOneFormAClientCalls()
    {
        var site = Policy(ListedHost).EnsureAllowed("  https://ACME.atlassian.net./wiki/  ");

        site.Should().Be(new Uri("https://acme.atlassian.net/wiki"));
        site.IsDefaultPort.Should().BeTrue();
    }

    [TestCase("https://acme.atlassian.net", "https://acme.atlassian.net/")]
    [TestCase("https://acme.atlassian.net:443/wiki", "https://acme.atlassian.net/wiki")]
    [TestCase("https://acme.atlassian.net/a/../wiki", "https://acme.atlassian.net/wiki")]
    public void AListedSite_IsNormalised(string url, string expected)
    {
        Policy(ListedHost).EnsureAllowed(url).Should().Be(new Uri(expected));
    }

    [Test]
    public void AWildcardEntry_AdmitsHostsBelowItsDomain_NotTheDomainItself()
    {
        var policy = Policy("*.atlassian.net");

        policy.EnsureAllowed("https://acme.atlassian.net/wiki").Host.Should().Be("acme.atlassian.net");

        var bare = () => policy.EnsureAllowed("https://atlassian.net/wiki");

        bare.Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotListedMessage);
    }

    [Test]
    public void AnEmptyHostList_LeavesHostsUnrestricted()
    {
        Policy().EnsureAllowed("https://wiki.example.test/wiki").Should().Be(new Uri("https://wiki.example.test/wiki"));
    }

    [Test]
    public void WhileTheLockIsOff_EverySiteIsRefused_AListedOneIncluded()
    {
        var policy = new KnowledgeSourceHostPolicy(Options.Create(new KnowledgeSourceOptions { Enabled = false, AllowedHosts = [ListedHost] }));

        var act = () => policy.EnsureAllowed("https://acme.atlassian.net/wiki");

        act.Should().Throw<KnowledgeSourceRefusedException>()
            .Which.Message.Should().Be(KnowledgeSourceHostPolicy.DisabledMessage)
            .And.Contain("Beacon:KnowledgeSources:Enabled")
            .And.NotContain("acme");
    }

    [Test]
    public void TheLock_IsOffByDefault()
    {
        new KnowledgeSourceOptions().Enabled.Should().BeFalse();
        new KnowledgeSourceOptions().AllowedHosts.Should().BeEmpty();
        new KnowledgeSourceOptions().MaxPagesPerSync.Should().Be(KnowledgeSourceOptions.DefaultMaxPagesPerSync);
    }

    [TestCase("http://acme.atlassian.net/wiki")]
    [TestCase("ftp://acme.atlassian.net/wiki")]
    [TestCase("acme.atlassian.net/wiki")]
    [TestCase("/wiki")]
    [TestCase("https://acme.atlassian.net\\wiki")]
    public void ASiteThatIsNotAnAbsoluteHttpsUrl_IsRefused_NamingTheRuleOnly(string url)
    {
        var act = () => Policy(ListedHost).EnsureAllowed(url);

        act.Should().Throw<KnowledgeSourceRefusedException>()
            .Which.Message.Should().Be(KnowledgeSourceHostPolicy.NotAbsoluteHttpsMessage)
            .And.NotContain("acme");
    }

    [Test]
    public void AnUnlistedHost_IsRefused_NamingTheSettingAndNoValue()
    {
        var act = () => Policy(ListedHost).EnsureAllowed("https://intranet.secret-corp.example/private-space");

        var message = act.Should().Throw<KnowledgeSourceRefusedException>().Which.Message;

        message.Should().Be(KnowledgeSourceHostPolicy.NotListedMessage);
        message.Should().Contain("Beacon:KnowledgeSources:AllowedHosts");
        message.Should().NotContainAny("intranet", "secret-corp", "private-space", "https://");
    }

    [TestCase("https://reader:atl-token@acme.atlassian.net/wiki", KnowledgeSourceHostPolicy.UserInfoMessage)]
    [TestCase("https://acme.atlassian.net:8443/wiki", KnowledgeSourceHostPolicy.PortMessage)]
    [TestCase("https://acme.atlassian.net/wiki?token=atl-token", KnowledgeSourceHostPolicy.QueryMessage)]
    [TestCase("https://acme.atlassian.net/wiki#atl-token", KnowledgeSourceHostPolicy.QueryMessage)]
    [TestCase("https://10.0.0.5/wiki", KnowledgeSourceHostPolicy.HostNameMessage)]
    [TestCase("https://[::1]/wiki", KnowledgeSourceHostPolicy.HostNameMessage)]
    [TestCase("https://bücher.example/wiki", KnowledgeSourceHostPolicy.HostNameMessage)]
    [TestCase("https://acme.atlassian.net/wi ki", KnowledgeSourceHostPolicy.PathMessage)]
    [TestCase("https://acme.atlassian.net/wiki$atl-token", KnowledgeSourceHostPolicy.PathMessage)]
    [TestCase("https://acme.atlassian.net//wiki", KnowledgeSourceHostPolicy.PathMessage)]
    [TestCase("", KnowledgeSourceHostPolicy.RequiredMessage)]
    [TestCase("   ", KnowledgeSourceHostPolicy.RequiredMessage)]
    public void ASiteBreakingARule_IsRefused_WithThatRulesMessage_AndNoValue(string url, string expected)
    {
        // An empty host list, so each refusal comes from the rule under test, not from the list.
        var act = () => Policy().EnsureAllowed(url);

        act.Should().Throw<KnowledgeSourceRefusedException>()
            .Which.Message.Should().Be(expected)
            .And.NotContainAny("atl-token", "reader", "acme", "10.0.0.5", "bücher");
    }

    [Test]
    public void ASiteUrlLongerThanTheStoredColumn_IsRefused()
    {
        var url = "https://acme.atlassian.net/" + new string('a', 500);

        var act = () => Policy().EnsureAllowed(url);

        act.Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.TooLongMessage);
    }

    [Test]
    public void ANullSiteUrl_IsRefused()
    {
        var act = () => Policy().EnsureAllowed(null);

        act.Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.RequiredMessage);
    }

    // The refusal is an internal enum, passed by its value.
    [TestCase((int)OutboundAddressRefusal.Loopback, "Beacon:DataSources:Outbound:AllowLoopback")]
    [TestCase((int)OutboundAddressRefusal.PrivateNetwork, "Beacon:DataSources:Outbound:AllowPrivateNetworks")]
    [TestCase((int)OutboundAddressRefusal.LinkLocal, "link-local or cloud metadata address, which outbound connections never reach")]
    [TestCase((int)OutboundAddressRefusal.NotRoutable, "unspecified, multicast or reserved address, which outbound connections never reach")]
    public void AnAddressTheClientRefuses_IsTheKnowledgeSourcesOwnError_NamingTheRule(int refusal, string expected)
    {
        var exception = KnowledgeSourceHostPolicy.AddressRefused((OutboundAddressRefusal)refusal);

        exception.Should().BeOfType<KnowledgeSourceRefusedException>();
        exception.Message.Should().StartWith("The knowledge source's site resolves to").And.Contain(expected);
    }

    [Test]
    public void TheHostRegistration_ResolvesThePolicy_BoundFromConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Beacon:KnowledgeSources:Enabled"] = "true",
                ["Beacon:KnowledgeSources:AllowedHosts:0"] = ListedHost
            })
            .Build();
        var services = new ServiceCollection();
        services.AddOptions<KnowledgeSourceOptions>().Bind(configuration.GetSection(KnowledgeSourceOptions.SectionName));
        services.AddSingleton<IKnowledgeSourceHostPolicy, KnowledgeSourceHostPolicy>();
        using var provider = services.BuildServiceProvider();

        var policy = provider.GetRequiredService<IKnowledgeSourceHostPolicy>();

        policy.EnsureAllowed("https://acme.atlassian.net/wiki").Host.Should().Be(ListedHost);
        var unlisted = () => policy.EnsureAllowed("https://other.atlassian.net/wiki");
        unlisted.Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotListedMessage);
    }

    [Test]
    public void TheValidator_AcceptsHostNamesAndWildcards()
    {
        var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions
        {
            AllowedHosts = ["acme.atlassian.net", "*.atlassian.net", "WIKI.Example.Test."],
            MaxPagesPerSync = KnowledgeSourceOptions.MaxAllowedPagesPerSync
        });

        result.Succeeded.Should().BeTrue();
    }

    [Test]
    public void TheValidator_RefusesEntriesThatAreNotSiteHostNames_ByPositionOnly()
    {
        var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions
        {
            AllowedHosts = ["acme.atlassian.net", "https://secret-site.example", "10.1.2.3", "*.net", "", "secret-site.example:443", "*.atlassian.net"]
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Beacon:KnowledgeSources:AllowedHosts entries 1, 2, 3, 4, 5 are not site host names")
            .And.NotContain("secret-site")
            .And.NotContain("10.1.2.3");
    }

    [TestCase(0)]
    [TestCase(KnowledgeSourceOptions.MaxAllowedPagesPerSync + 1)]
    public void TheValidator_RefusesAPageBudgetOutOfRange(int maxPages)
    {
        var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions { MaxPagesPerSync = maxPages });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Beacon:KnowledgeSources:MaxPagesPerSync must be between 1 and 100000");
    }

    [Test]
    public void QuestionAnswers_AreOffByDefault_AndTheirLimitsAreRefusedOutOfRange()
    {
        new KnowledgeSourceOptions().QuestionAnswers.Enabled.Should().BeFalse();

        var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions
        {
            QuestionAnswers = { MaxAnswerLength = 0, MaxPairsPerProject = 10_001 }
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Beacon:KnowledgeSources:QuestionAnswers:MaxAnswerLength")
            .And.Contain("Beacon:KnowledgeSources:QuestionAnswers:MaxPairsPerProject");
    }

    [Test]
    public void Suggestions_AreOffByDefault_NeedQuestionAnswers_AndTheirLimitsAreRefusedOutOfRange()
    {
        new KnowledgeSourceOptions().Suggestions.Enabled.Should().BeFalse();
        var validator = new KnowledgeSourceOptionsValidator();

        var limits = validator.Validate(null, new KnowledgeSourceOptions { Suggestions = { MaxWaitingPerProject = 2_001, MaxPerMinute = 0 } });
        var alone = validator.Validate(null, new KnowledgeSourceOptions { Suggestions = { Enabled = true } });
        var both = validator.Validate(null, new KnowledgeSourceOptions { QuestionAnswers = { Enabled = true }, Suggestions = { Enabled = true } });

        limits.FailureMessage.Should().Contain("Beacon:KnowledgeSources:Suggestions:MaxWaitingPerProject must be between 1 and 2000")
            .And.Contain("Beacon:KnowledgeSources:Suggestions:MaxPerMinute must be between 1 and 1000");
        alone.FailureMessage.Should().Contain("Beacon:KnowledgeSources:Suggestions:Enabled needs Beacon:KnowledgeSources:QuestionAnswers:Enabled");
        both.Succeeded.Should().BeTrue();
    }

    [Test]
    public void Uploads_AreOffByDefault_AndTheirLimitsAreRefusedOutOfRange()
    {
        new KnowledgeSourceOptions().Upload.Enabled.Should().BeFalse();

        var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions
        {
            Upload = { MaxFileBytes = 21 * 1024 * 1024, MaxDocumentBytes = 0, MaxChunksPerDocument = 50_001, MaxDocumentsPerSource = 0, MaxSourceBytes = 0 }
        });

        result.Failed.Should().BeTrue();
        foreach (var key in new[] { "MaxFileBytes", "MaxDocumentBytes", "MaxChunksPerDocument", "MaxDocumentsPerSource", "MaxSourceBytes" })
        {
            result.FailureMessage.Should().Contain($"Beacon:KnowledgeSources:Upload:{key}");
        }
    }

    [Test]
    public void Websites_AreOffByDefault_AndTheirPaceIsRefusedOutOfRange()
    {
        var defaults = new KnowledgeSourceOptions();
        defaults.Website.Enabled.Should().BeFalse();
        defaults.ReachesSites.Should().BeFalse();

        foreach (var interval in new[] { 0, 99, 60_001 })
        {
            var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions { Website = { RequestIntervalMilliseconds = interval } });

            result.Failed.Should().BeTrue();
            result.FailureMessage.Should().Contain("Beacon:KnowledgeSources:Website:RequestIntervalMilliseconds");
        }
    }

    // Each kind of site has its own lock: neither lets the other's address through.
    [Test]
    public void AWebsiteAddress_PassesOnlyItsOwnLock_AndKeepsItsTrailingSlash()
    {
        var websites = new KnowledgeSourceHostPolicy(Options.Create(new KnowledgeSourceOptions { AllowedHosts = [ListedHost], Website = { Enabled = true } }));
        var confluence = new KnowledgeSourceHostPolicy(Options.Create(new KnowledgeSourceOptions { AllowedHosts = [ListedHost], Enabled = true }));

        websites.EnsureWebsiteAllowed($"https://{ListedHost}/guide/").AbsoluteUri.Should().Be($"https://{ListedHost}/guide/");
        ((Action)(() => websites.EnsureAllowed($"https://{ListedHost}/wiki"))).Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.DisabledMessage);
        ((Action)(() => confluence.EnsureWebsiteAllowed($"https://{ListedHost}/"))).Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.WebsiteDisabledMessage);
        ((Action)(() => websites.EnsureWebsiteAllowed("https://other.example.com/"))).Should().Throw<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotListedMessage);
    }

    [Test]
    public void ThePushApi_IsOffByDefault_AndItsLimitsAreRefusedOutOfRange()
    {
        var defaults = new KnowledgeSourceOptions();
        defaults.Push.Enabled.Should().BeFalse();
        defaults.AnyEnabled.Should().BeFalse();
        new KnowledgeSourceOptionsValidator().Validate(null, defaults).Succeeded.Should().BeTrue();

        var result = new KnowledgeSourceOptionsValidator().Validate(null, new KnowledgeSourceOptions
        {
            Push = { MaxDocumentBytes = 0, MaxChunksPerDocument = 50_001, MaxDocumentsPerSource = 100_001, MaxSourceBytes = long.MaxValue }
        });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("Beacon:KnowledgeSources:Push:MaxDocumentBytes")
            .And.Contain("Beacon:KnowledgeSources:Push:MaxChunksPerDocument")
            .And.Contain("Beacon:KnowledgeSources:Push:MaxDocumentsPerSource")
            .And.Contain("Beacon:KnowledgeSources:Push:MaxSourceBytes");
    }

    [TestCase("Beacon:KnowledgeSources:Enabled")]
    [TestCase("Beacon:KnowledgeSources:Website:Enabled")]
    public void TheRegulatedProfile_RequiresAHostList_WhileKnowledgeSourcesAreOn(string key)
    {
        var findings = RegulatedProfile.Assess(Settings(new Dictionary<string, string?> { [key] = "true" }));

        findings.Should().ContainSingle(x => x.Setting == "Beacon:KnowledgeSources:AllowedHosts")
            .Which.Requirement.Should().StartWith("must list the sites knowledge sources may reach while Beacon:KnowledgeSources:Enabled or Website:Enabled is true");
    }

    [Test]
    public void TheRegulatedProfile_IsMet_WhenKnowledgeSourcesAreOff_OrListTheirHosts()
    {
        var off = RegulatedProfile.Assess(Settings([]));
        var listed = RegulatedProfile.Assess(Settings(new Dictionary<string, string?>
        {
            ["Beacon:KnowledgeSources:Enabled"] = "true",
            ["Beacon:KnowledgeSources:AllowedHosts:0"] = ListedHost
        }));

        off.Should().NotContain(x => x.Setting == "Beacon:KnowledgeSources:AllowedHosts");
        listed.Should().NotContain(x => x.Setting == "Beacon:KnowledgeSources:AllowedHosts");
    }

    // A host that turned the feature on in code, with no configuration key, is judged on the bound options.
    [Test]
    public void TheRegulatedProfile_JudgesTheBoundOptions_SoALockTurnedOnInCodeCounts()
    {
        var onInCode = new RegulatedProfileSettings
        {
            BoundSettings = [new KnowledgeSourceProfileSettings(Options.Create(new KnowledgeSourceOptions { Enabled = true }))]
        };
        var listedInCode = new RegulatedProfileSettings
        {
            BoundSettings = [new KnowledgeSourceProfileSettings(Options.Create(new KnowledgeSourceOptions { Enabled = true, AllowedHosts = [ListedHost] }))]
        };

        RegulatedProfile.Assess(onInCode).Should().Contain(x => x.Setting == "Beacon:KnowledgeSources:AllowedHosts");
        RegulatedProfile.Assess(listedInCode).Should().NotContain(x => x.Setting == "Beacon:KnowledgeSources:AllowedHosts");
    }

    private static KnowledgeSourceHostPolicy Policy(params string[] allowedHosts)
    {
        return new KnowledgeSourceHostPolicy(Options.Create(new KnowledgeSourceOptions { Enabled = true, AllowedHosts = [.. allowedHosts] }));
    }

    private static RegulatedProfileSettings Settings(Dictionary<string, string?> values)
    {
        return new RegulatedProfileSettings
        {
            Configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(values)
                .Build()
        };
    }
}
