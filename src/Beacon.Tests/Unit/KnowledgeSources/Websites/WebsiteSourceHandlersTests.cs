using System.Net;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>
/// Creating, changing and testing a website source: behind its own lock and DataSourceAdmin, only on a listed host, and on
/// record without the address or name.
/// </summary>
[TestFixture]
public class WebsiteSourceHandlersTests
{
    private const int ProjectId = 4;
    private const int SourceId = 10;
    private const string CuratorExternalId = "ext-curator-7";

    private ProjectAccessWorld _world = null!;
    private List<ProjectKnowledgeSource> _sources = null!;
    private KnowledgeSourceOptions _options = null!;
    private BeaconPermissionSet _permissions = null!;
    private FakeSite _site = null!;

    [SetUp]
    public void SetUp()
    {
        _world = new ProjectAccessWorld();
        _world.Project(ProjectId);
        _sources = [];
        _world.Serve(_sources);
        _options = new KnowledgeSourceOptions { AllowedHosts = ["*.example.com"], Website = { Enabled = true, RequestIntervalMilliseconds = 0 } };
        _permissions = new BeaconPermissionSet(false, new HashSet<string> { BeaconPermissions.DataSourceAdmin });
        _site = new FakeSite();
    }

    [TearDown]
    public void TearDown() => _site.Dispose();

    [Test]
    public async Task Create_StoresTheAddressAndMode_WithoutCredentials_AndRecordsNeitherNameNorAddress()
    {
        var result = await CreateAsync(" Help pages ", "https://DOCS.example.com/guide/", WebsiteReadMode.StartUrl);

        var source = _world.Saved.OfType<ProjectKnowledgeSource>().Should().ContainSingle().Subject;
        result.KnowledgeSourceId.Should().Be(source.Id);
        source.Type.Should().Be(KnowledgeSourceType.Website);
        source.Name.Should().Be("Help pages");
        source.BaseUrl.Should().Be("https://docs.example.com/guide/");
        source.WebsiteMode.Should().Be(WebsiteReadMode.StartUrl);
        source.EncryptedCredentials.Should().BeNull();
        source.SpaceKeys.Should().BeNull();
        source.CreatedByUserId.Should().Be(CuratorExternalId);
        _world.Audit.Single("example.com", "Help pages", CuratorExternalId).Action.Should().Be(SecurityAuditActions.KnowledgeSourceCreated);
        _site.Requests.Should().BeEmpty("nothing is requested before a test or a sync");
    }

    [TestCase("http://docs.example.com/", KnowledgeSourceHostPolicy.NotAbsoluteHttpsMessage)]
    [TestCase("https://docs.example.com:8443/", null)]
    [TestCase("https://docs.example.com/?a=1", null)]
    [TestCase("https://user:pass@docs.example.com/", KnowledgeSourceHostPolicy.WebsiteUserInfoMessage)]
    [TestCase("https://docs.example.org/", KnowledgeSourceHostPolicy.NotListedMessage)]
    [TestCase("https://127.0.0.1/", null)]
    public async Task Create_RefusesAnAddressTheHostPolicyDoes(string address, string? message)
    {
        var create = () => CreateAsync("Help pages", address, WebsiteReadMode.StartUrl);

        var refusal = (await create.Should().ThrowAsync<KnowledgeSourceRefusedException>()).Which;
        refusal.Message.Should().NotContain("docs.example");
        if (message != null)
        {
            refusal.Message.Should().Be(message);
        }

        _world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task Create_IsRefused_WhileItsOwnLockIsOff_ForAnUnknownMode_AndWithoutThePermission()
    {
        var unknownMode = () => CreateAsync("Help pages", FakeSite.Origin, (WebsiteReadMode)9);
        await unknownMode.Should().ThrowAsync<BeaconValidationException>().WithMessage(KnowledgeSourceInput.WebsiteModeMessage);

        _permissions = BeaconPermissionSet.None;
        var create = () => CreateAsync("Help pages", FakeSite.Origin, WebsiteReadMode.StartUrl);
        await create.Should().ThrowAsync<BeaconForbiddenException>();

        _options.Website.Enabled = false;
        _options.Enabled = true;
        await create.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.WebsiteDisabledMessage);

        _world.Saved.Should().BeEmpty();
    }

    [Test]
    public async Task Update_OfTheAddressOrMode_ResetsTheCursor_AndIsOnRecordAsFlags()
    {
        _sources.Add(Stored());

        var result = await UpdateAsync("Help pages", "https://help.example.com/sitemap.xml", WebsiteReadMode.Sitemap);

        result.Changed.Should().BeTrue();
        var source = _sources.Single();
        source.BaseUrl.Should().Be("https://help.example.com/sitemap.xml");
        source.WebsiteMode.Should().Be(WebsiteReadMode.Sitemap);
        source.LastSyncedTime.Should().BeNull();
        var details = _world.Audit.Single("example.com", "Help pages").DetailsJson;
        details.Should().Contain("\"hostChanged\":true").And.Contain("\"scopeChanged\":true").And.Contain("\"nameChanged\":false");
    }

    [Test]
    public async Task Update_ThatChangesNothing_RecordsNothing_AndOneOfTheNameKeepsTheCursor()
    {
        _sources.Add(Stored());

        (await UpdateAsync("Help pages", FakeSite.Origin + "/", WebsiteReadMode.StartUrl)).Changed.Should().BeFalse();
        _world.Audit.Events.Should().BeEmpty();

        (await UpdateAsync("Handbook", FakeSite.Origin + "/", WebsiteReadMode.StartUrl)).Changed.Should().BeTrue();
        _sources.Single().LastSyncedTime.Should().NotBeNull();
    }

    [Test]
    public async Task Update_AndTest_RefuseASourceOfAnotherType()
    {
        var source = Stored();
        source.Type = KnowledgeSourceType.Confluence;
        _sources.Add(source);

        var update = () => UpdateAsync("Help pages", FakeSite.Origin, WebsiteReadMode.StartUrl);
        var test = () => TestAsync();

        await update.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NotWebsiteMessage);
        await test.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NotWebsiteMessage);
        _site.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task Test_AnswersACodeOnly_AndIsOnRecord()
    {
        _sources.Add(Stored());
        _site.Page("/", "<p>Text</p>");

        (await TestAsync()).Should().Be(new TestKnowledgeSourceResult(true, KnowledgeSourceConnectionCodes.Ok));
        _world.Audit.Single("example.com").DetailsJson.Should().Contain("\"status\":\"ok\"");

        _site.Robots("User-agent: *\nDisallow: /");
        (await TestAsync()).Should().Be(new TestKnowledgeSourceResult(false, "robots_disallowed"));

        _site.Robots(string.Empty).Status("/", HttpStatusCode.NotFound);
        (await TestAsync()).Success.Should().BeFalse();
    }

    [Test]
    public void TheRequests_NeverPrintTheirAddress()
    {
        const string address = "https://docs.example.com/guide";

        new CreateWebsiteSourceCommand(ProjectId, "n", address, WebsiteReadMode.StartUrl).ToString().Should().NotContain("example.com");
        new UpdateWebsiteSourceCommand(SourceId, "n", address, WebsiteReadMode.StartUrl).ToString().Should().NotContain("example.com");
        new TestWebsiteSourceCommand(SourceId, address, null).ToString().Should().NotContain("example.com");
    }

    private Task<CreateWebsiteSourceResult> CreateAsync(string name, string address, WebsiteReadMode mode)
        => new CreateWebsiteSourceHandler(_world.Factory(), Policy(), Actors(), Permissions(), Options.Create(_options), _world.Audit, NullLogger<CreateWebsiteSourceHandler>.Instance)
            .HandleAsync(new CreateWebsiteSourceCommand(ProjectId, name, address, mode), CancellationToken.None);

    private Task<UpdateWebsiteSourceResult> UpdateAsync(string name, string address, WebsiteReadMode mode)
        => new UpdateWebsiteSourceHandler(_world.Factory(), Policy(), Actors(), Permissions(), Options.Create(_options), _world.Audit, NullLogger<UpdateWebsiteSourceHandler>.Instance)
            .HandleAsync(new UpdateWebsiteSourceCommand(SourceId, name, address, mode), CancellationToken.None);

    private Task<TestKnowledgeSourceResult> TestAsync()
    {
        var time = new FakeTimeProvider();
        var reader = new WebsiteReader(new WebsiteClient(_site, new WebsiteRequestPacer(time), time), Options.Create(_options), time);

        return new TestWebsiteSourceHandler(_world.Factory(), Policy(), reader, Actors(), Permissions(), Options.Create(_options), _world.Audit, NullLogger<TestWebsiteSourceHandler>.Instance)
            .HandleAsync(new TestWebsiteSourceCommand(SourceId, null, null), CancellationToken.None);
    }

    private KnowledgeSourceHostPolicy Policy() => new(Options.Create(_options));

    private static IBeaconActorAccessor Actors() => RecordingSecurityAudit.Accessor(RecordingSecurityAudit.User(7, CuratorExternalId));

    private IBeaconPermissionAccessor Permissions()
    {
        var permissions = new Mock<IBeaconPermissionAccessor>();
        permissions
            .Setup(x => x.GetCurrentAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _permissions);

        return permissions.Object;
    }

    private static ProjectKnowledgeSource Stored()
    {
        return new ProjectKnowledgeSource
        {
            Id = SourceId,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Website,
            Name = "Help pages",
            BaseUrl = FakeSite.Origin + "/",
            WebsiteMode = WebsiteReadMode.StartUrl,
            LastSyncedTime = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc),
            LastFullPassTime = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc)
        };
    }
}
