using Beacon.Api;
using Beacon.Core.Configuration;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>Knowledge sources on with no host list warn once at startup, by configuration names only, and nothing else does.</summary>
[TestFixture]
public class KnowledgeSourceStartupWarningTests
{
    [Test]
    public void EnabledWithAnEmptyHostList_WarnsOnce_NamingTheKeys()
    {
        var logs = new LogRecorder();
        var options = new KnowledgeSourceOptions { Enabled = true };
        Action<IApplicationBuilder> next = _ => { };

        var configured = new KnowledgeSourceStartupWarning(Options.Create(options), logs.For<KnowledgeSourceStartupWarning>()).Configure(next);

        configured.Should().BeSameAs(next);
        var entry = logs.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain("Beacon:KnowledgeSources:Enabled").And.Contain("Beacon:KnowledgeSources:AllowedHosts").And.Contain("any https host");
    }

    [Test]
    public void OnlyWebsitesOnWithAnEmptyHostList_WarnsWithTheirKey()
    {
        var logs = new LogRecorder();
        var options = new KnowledgeSourceOptions { Website = { Enabled = true } };

        new KnowledgeSourceStartupWarning(Options.Create(options), logs.For<KnowledgeSourceStartupWarning>()).Configure(_ => { });

        logs.Entries.Should().ContainSingle().Which.Message.Should().Contain("Beacon:KnowledgeSources:Website:Enabled");
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void WhileOffOrWithAHostList_NothingIsLogged(bool enabled, bool hostList)
    {
        var logs = new LogRecorder();
        var options = new KnowledgeSourceOptions { Enabled = enabled, AllowedHosts = hostList ? ["acme.atlassian.net"] : [] };

        new KnowledgeSourceStartupWarning(Options.Create(options), logs.For<KnowledgeSourceStartupWarning>()).Configure(_ => { });

        logs.Entries.Should().BeEmpty();
    }
}
