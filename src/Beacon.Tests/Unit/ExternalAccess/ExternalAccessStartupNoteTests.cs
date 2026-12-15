using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Api;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization.ExternalAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Mcp;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.ExternalAccess;

/// <summary>What the host is told at startup while the access mappings are on and cannot take their full effect.</summary>
[TestFixture]
public class ExternalAccessStartupNoteTests
{
    [Test]
    public void WhileTheModeIsOff_NothingIsLogged()
    {
        var logs = Note(McpMembershipManagement.Off, audiences: 2, managesMembership: false, configuredMapper: false);

        logs.Entries.Should().BeEmpty();
    }

    [Test]
    public void WhereTheMappingsApplyInFull_NothingIsLogged()
    {
        var logs = Note(McpMembershipManagement.Managed);

        logs.Entries.Should().BeEmpty();
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void UserCallersOff_OrAHostsOwnMapper_WarnsThatTheMappingsAreNotApplied(bool usersEnabled, bool configuredMapper)
    {
        var logs = Note(McpMembershipManagement.Additive, usersEnabled: usersEnabled, configuredMapper: configuredMapper, managesMembership: false, audiences: 2);

        var entry = logs.Entries.Should().ContainSingle("nothing else applies once the mappings are not read").Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.EventId.Id.Should().Be(9126);
        entry.Message.Should().Contain("Beacon:Mcp:Callers:Users:ManageMembership").And.Contain("Beacon:Mcp:Callers:Users:AccessMappings");
    }

    [Test]
    public void WhereBeaconDoesNotManageMembership_WarnsThatOnlyTheGlobalRoleIsApplied()
    {
        var logs = Note(McpMembershipManagement.Additive, managesMembership: false);

        var entry = logs.Entries.Should().ContainSingle().Subject;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.EventId.Id.Should().Be(9127);
        entry.Message.Should().Contain("only GlobalRole is applied");
    }

    [TestCase(McpMembershipManagement.Managed, 1)]
    [TestCase(McpMembershipManagement.Additive, 0)]
    public void SeveralAudiences_WarnUnderManagedOnly(McpMembershipManagement mode, int expected)
    {
        var logs = Note(mode, audiences: 2);

        logs.Entries.Select(x => (x.EventId.Id, x.Level)).Should().Equal(Enumerable.Repeat((9128, LogLevel.Warning), expected));
    }

    [Test]
    public void TheNote_NeverNamesAMappingKey()
    {
        var logs = Note(McpMembershipManagement.Managed, managesMembership: false, audiences: 2);

        logs.Entries.Should().HaveCount(2);
        logs.Entries.Should().NotContain(x => x.FullText.Contains("Beacon.Editors") || x.FullText.Contains("33333333"));
    }

    private static LogRecorder Note(
        McpMembershipManagement mode,
        bool usersEnabled = true,
        bool configuredMapper = true,
        bool managesMembership = true,
        int audiences = 1)
    {
        var options = AccessMappingCallerTests.Options(mode);
        options.Users.Enabled = usersEnabled;
        var reconciler = new Mock<IExternalAccessReconciler>();
        reconciler.SetupGet(x => x.ManagesMembership).Returns(managesMembership);
        var jwt = new JwtAuthenticationOptions
        {
            Validation = new JwtValidationOptions
            {
                ValidAudience = "api://beacon",
                ValidAudiences = audiences > 1 ? ["api://beacon-two"] : []
            }
        };

        var services = new ServiceCollection();
        services.AddSingleton(jwt);
        services.AddScoped(_ => reconciler.Object);
        services.AddScoped(_ => configuredMapper ? AccessMappingCallerTests.Mapper(mode, reconciler) : Mock.Of<IMcpCallerMapper>());

        var logs = new LogRecorder();
        using var provider = services.BuildServiceProvider();
        var note = new ExternalAccessStartupNote(Options.Create(options), provider, logs.For<ExternalAccessStartupNote>());
        note.Configure(_ => { });

        return logs;
    }
}
