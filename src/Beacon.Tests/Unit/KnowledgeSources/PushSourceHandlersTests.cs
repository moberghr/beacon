using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Creating, changing, disabling and removing a push source: the push lock and the DataSourceAdmin permission refuse
/// first, only keys that could write to the source can be named, and every change of the key list is one event with the
/// key ids only.
/// </summary>
[TestFixture]
public class PushSourceHandlersTests
{
    private const int ProjectId = 1;
    private const string CuratorExternalId = "ext-curator-7";

    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    private ProjectAccessWorld _world = null!;
    private List<ProjectKnowledgeSource> _sources = null!;
    private List<ProjectKnowledgeSourceApiKey> _links = null!;
    private List<ApiKeyCredential> _keys = null!;
    private KnowledgeSourceOptions _options = null!;
    private BeaconPermissionSet _permissions = null!;

    [SetUp]
    public void SetUp()
    {
        _world = new ProjectAccessWorld();
        _world.Project(ProjectId);
        _sources = [];
        _links = [];
        _keys = [ApiKey(40), ApiKey(41), ApiKey(42)];
        _world.Serve(_sources);
        _world.Serve(_links);
        _world.Serve(_keys);
        _world.Serve(new List<ProjectDocumentUpload>());
        _options = new KnowledgeSourceOptions { Push = { Enabled = true } };
        _permissions = new BeaconPermissionSet(false, new HashSet<string> { BeaconPermissions.DataSourceAdmin });
    }

    [Test]
    public async Task Create_StoresTheSourceWithItsKeys_AndRecordsTheKeyIdsOnly()
    {
        var result = await CreateAsync(name: "  Sentinel CRM ", key: "sentinel-crm", apiKeyIds: [41, 40, 41]);

        var source = _world.Saved.OfType<ProjectKnowledgeSource>().Should().ContainSingle().Subject;
        result.KnowledgeSourceId.Should().Be(source.Id);
        source.Type.Should().Be(KnowledgeSourceType.Push);
        source.ProjectId.Should().Be(ProjectId);
        source.Name.Should().Be("Sentinel CRM");
        source.PushKey.Should().Be("sentinel-crm");
        source.CreatedByUserId.Should().Be(CuratorExternalId);
        source.ApiKeys.Select(x => x.ApiKeyId).Should().Equal(40, 41);
        source.BaseUrl.Should().BeNull();
        source.EncryptedCredentials.Should().BeNull();

        var auditEvent = _world.Audit.Single("sentinel", CuratorExternalId);
        auditEvent.Action.Should().Be(SecurityAuditActions.PushSourceCreated);
        auditEvent.ProjectId.Should().Be(ProjectId);
        auditEvent.DetailsJson.Should().Contain("\"apiKeysAdded\":[40,41]");
    }

    [Test]
    public async Task Create_WithoutKeys_IsAccepted_AndNothingCanWriteYet()
    {
        await CreateAsync(apiKeyIds: null);

        _world.Saved.OfType<ProjectKnowledgeSource>().Single().ApiKeys.Should().BeEmpty();
    }

    [Test]
    public async Task CreateAndUpdate_AreRefused_WhileThePushLockIsOff_AndWithoutDataSourceAdmin()
    {
        Stored(10);
        _options.Push.Enabled = false;
        _options.Enabled = true;
        var create = () => CreateAsync();
        var update = () => UpdateAsync(10, "Renamed");

        await create.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.PushDisabledMessage);
        await update.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.PushDisabledMessage);

        _options.Push.Enabled = true;
        _permissions = BeaconPermissionSet.None;
        await create.Should().ThrowAsync<BeaconForbiddenException>();
        await update.Should().ThrowAsync<BeaconForbiddenException>();
        AssertNothingWritten();
    }

    [TestCase("")]
    [TestCase("CRM")]
    [TestCase("-crm")]
    [TestCase("a/b")]
    [TestCase("a b")]
    [TestCase("push:4")]
    [TestCase("crm\n")]
    public async Task Create_IsRefused_ForAKeyThatIsNoPlainSegment(string key)
    {
        var create = () => CreateAsync(key: key);

        await create.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.KeyMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForAKeyOrNameTheProjectAlreadyHas_ButNotForAnotherProjects()
    {
        Stored(10, name: "CRM", key: "crm");

        var sameKey = () => CreateAsync(name: "Other", key: "crm");
        var sameName = () => CreateAsync(name: "CRM", key: "other");
        await sameKey.Should().ThrowAsync<InvalidOperationException>().WithMessage(PushSourceInput.KeyTakenMessage);
        await sameName.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NameTakenMessage);

        _sources[0].ProjectId = ProjectId + 1;
        await CreateAsync(name: "CRM", key: "crm");
        _world.Saved.OfType<ProjectKnowledgeSource>().Should().ContainSingle();
    }

    [TestCase("revoked")]
    [TestCase("expired")]
    [TestCase("read only")]
    [TestCase("unreadable scopes")]
    [TestCase("every project")]
    [TestCase("another project too")]
    [TestCase("another project")]
    [TestCase("served signed-in documents only")]
    [TestCase("served public documents only")]
    [TestCase("missing")]
    public async Task NamingAKeyThatCouldNotWrite_IsRefused_WithOneAnswerForAll(string flaw)
    {
        Stored(10);
        var key = _keys[1];
        switch (flaw)
        {
            case "revoked":
                key.IsRevoked = true;
                break;
            case "expired":
                key.ExpiresAt = Now;
                break;
            case "read only":
                key.Scopes = "[\"Read\"]";
                break;
            case "unreadable scopes":
                key.Scopes = "not json";
                break;
            case "every project":
                key.AllowedProjectIds = null;
                break;
            case "another project too":
                key.AllowedProjectIds = "[1,2]";
                break;
            case "served signed-in documents only":
                key.MaxDocumentAudience = DocumentAudience.SignedIn;
                break;
            case "served public documents only":
                key.MaxDocumentAudience = DocumentAudience.Public;
                break;
            case "another project":
                key.AllowedProjectIds = "[2]";
                break;
            default:
                _keys.Remove(key);
                break;
        }

        var create = () => CreateAsync(name: "Other", key: "other", apiKeyIds: [40, 41]);
        var update = () => UpdateAsync(10, "Source 10", 40, 41);

        await create.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.ApiKeysMessage);
        await update.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.ApiKeysMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForTooManyKeys()
    {
        var create = () => CreateAsync(apiKeyIds: Enumerable.Range(1, PushSourceInput.MaxApiKeys + 1).ToList());

        await create.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.TooManyApiKeysMessage);
    }

    [Test]
    public async Task Create_MapsAUniqueViolationAtTheSave_ToARefusal()
    {
        _world.SaveFailure = new DbUpdateException("duplicate key", new Npgsql.PostgresException("duplicate key", "ERROR", "ERROR", "23505"));

        var create = () => CreateAsync();

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("Another knowledge source of this project already has this name or key.");
    }

    [Test]
    public async Task Create_InAProjectThatDoesNotExist_IsNotFound()
    {
        var create = () => CreateHandler().HandleAsync(new CreatePushSourceCommand(99, "CRM", "crm", null), CancellationToken.None);

        await create.Should().ThrowAsync<BeaconNotFoundException>();
    }

    [Test]
    public async Task Update_TakesTheWholeKeyList_AndRecordsWhatWasAddedAndRemoved()
    {
        Stored(10, apiKeyIds: [40, 41]);

        // A key named earlier and revoked since does not stand in the way of another change.
        _keys.Single(x => x.Id == 41).IsRevoked = true;
        var result = await UpdateAsync(10, "Sentinel name", 41, 42);

        result.Changed.Should().BeTrue();
        _sources.Single().Name.Should().Be("Sentinel name");
        _sources.Single().PushKey.Should().Be("key-10", "the key names the source in the routes and never changes");
        _links.Select(x => x.ApiKeyId).Should().NotContain(40);
        _world.Saved.OfType<ProjectKnowledgeSourceApiKey>().Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { KnowledgeSourceId = 10, ApiKeyId = 42 });
        _world.Transactions.Commits.Should().Be(1);

        var auditEvent = _world.Audit.Single("sentinel");
        auditEvent.Action.Should().Be(SecurityAuditActions.PushSourceUpdated);
        auditEvent.DetailsJson.Should().Contain("\"nameChanged\":true")
            .And.Contain("\"apiKeysAdded\":[42]")
            .And.Contain("\"apiKeysRemoved\":[40]");
    }

    [Test]
    public async Task Update_ThatChangesNothing_SavesAndRecordsNothing()
    {
        Stored(10, apiKeyIds: [40]);

        var result = await UpdateAsync(10, "Source 10", 40);

        result.Changed.Should().BeFalse();
        AssertNothingWritten();
    }

    [Test]
    public async Task Update_WithoutAKeyList_IsRefused_AndAnEmptyListTakesEveryKeyOff()
    {
        Stored(10, apiKeyIds: [40]);

        var nameOnly = () => UpdateHandler().HandleAsync(new UpdatePushSourceCommand(10, "Renamed", null), CancellationToken.None);

        await nameOnly.Should().ThrowAsync<BeaconValidationException>().WithMessage(PushSourceInput.ApiKeysMissingMessage);
        AssertNothingWritten();
        _links.Should().ContainSingle();

        (await UpdateAsync(10, "Source 10")).Changed.Should().BeTrue();
        _links.Should().BeEmpty();
    }

    [Test]
    public async Task Update_OfARemovedAConfluenceOrAMissingSource_IsNotFound()
    {
        Stored(10).ArchivedTime = Now;
        Stored(11).Type = KnowledgeSourceType.Confluence;

        foreach (var id in new[] { 10, 11, 99 })
        {
            var update = () => UpdateAsync(id, "Renamed");

            await update.Should().ThrowAsync<BeaconNotFoundException>($"source {id}");
        }

        AssertNothingWritten();
    }

    // ---- the shared writes, each under the lock of the source's own type ----

    [Test]
    public async Task ThePushLockAlone_DisablesAPushSource_ButNoConfluenceSource()
    {
        Stored(10);
        Stored(11).Type = KnowledgeSourceType.Confluence;

        await StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(10, false), CancellationToken.None);
        var confluence = () => StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(11, false), CancellationToken.None);

        _sources[0].DisabledTime.Should().NotBeNull();
        await confluence.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.DisabledMessage);
        _sources[1].DisabledTime.Should().BeNull();
    }

    [Test]
    public async Task TheConfluenceLockAlone_ChangesNoPushSource()
    {
        Stored(10);
        _options.Push.Enabled = false;
        _options.Enabled = true;

        var disable = () => StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(10, false), CancellationToken.None);
        var remove = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);

        await disable.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.PushDisabledMessage);
        await remove.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.PushDisabledMessage);
        _sources[0].DisabledTime.Should().BeNull();
        _sources[0].ArchivedTime.Should().BeNull();
    }

    [Test]
    public async Task Remove_WipesTheDocumentsTheirPathsIncluded_WithChunksAndVectors_AndDropsTheKeyList()
    {
        Stored(10, apiKeyIds: [40]);
        _links.Add(new ProjectKnowledgeSourceApiKey { KnowledgeSourceId = 11, ApiKeyId = 40 });
        var documents = new List<ProjectImportedDocument>
        {
            Document(100, 10, archivedTime: null),
            Document(101, 10, archivedTime: Now),
            Document(102, 11, archivedTime: null)
        };
        var chunks = new List<McpDocChunk>
        {
            new() { Id = 200, ProjectId = ProjectId, ImportedDocumentId = 100, ChunkText = "sentinel" },
            new() { Id = 201, ProjectId = ProjectId, ImportedDocumentId = 102, ChunkText = "kept" }
        };
        var embeddings = chunks
            .Select(x =>
                new McpEmbedding
                {
                    Id = x.Id + 1000,
                    ProjectId = ProjectId,
                    OwnerType = McpEmbeddingOwnerType.DocChunk,
                    OwnerId = x.Id,
                    EmbeddingBytes = [1, 2, 3, 4],
                    Model = "test-model",
                    Dimensions = 1
                })
            .ToList();
        _world.Serve(documents);
        _world.Serve(chunks);
        _world.Serve(embeddings);

        await RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);

        _sources.Single().ArchivedTime.Should().NotBeNull();
        _sources.Single().EncryptedCredentials.Should().BeNull();
        _links.Should().ContainSingle("another source keeps its keys").Which.KnowledgeSourceId.Should().Be(11);
        foreach (var document in documents.Take(2))
        {
            document.ArchivedTime.Should().NotBeNull();
            document.Path.Should().Be($"/removed/{document.Id}", "a pushed path is text the pushing system chose");
            document.CanonicalPath.Should().Be(ImportedDocumentPath.Canonical(document.Path), "the path is kept in no other form");
            document.Title.Should().NotContain("sentinel");
            document.Content.Should().BeEmpty();
            document.SourceUrl.Should().BeNull();
            document.ContentBytes.Should().BeNull();
        }

        documents[2].Path.Should().Be("sentinel-102.md");
        chunks.Select(x => x.Id).Should().Equal(201);
        embeddings.Select(x => x.Id).Should().Equal(1201);
        _world.Audit.Single("sentinel").DetailsJson.Should().Contain("\"documents\":2")
            .And.Contain("\"apiKeysRemoved\":[40]");
    }

    [Test]
    public void ARemovedDocumentsPath_IsNoPathAPushMayUse()
    {
        var push = () => PushSourceInput.Path(KnowledgeSourceRemoval.RemovedPathPrefix + "1");

        push.Should().Throw<BeaconValidationException>("a pushed document at that path would make the removal's update fail on the unique index");
    }

    [Test]
    public void TheSourceKeys_NeverReadAsAnotherTypesOrAHosts()
    {
        KnowledgeSourceKeys.Of(KnowledgeSourceType.Push, 12).Should().Be("push:12");
        KnowledgeSourceKeys.Of(KnowledgeSourceType.Confluence, 12).Should().Be("confluence:12");
        KnowledgeSourceKeys.Of(KnowledgeSourceType.QuestionAnswers, 12).Should().Be("qa:12");
        KnowledgeSourceKeys.KnowledgeSourceIdOf("push:12").Should().Be(12);
        KnowledgeSourceKeys.Of(KnowledgeSourceType.Upload, 12).Should().Be("upload:12");
        KnowledgeSourceKeys.KnowledgeSourceIdOf("qa:12").Should().Be(12);
        KnowledgeSourceKeys.KnowledgeSourceIdOf("upload:12").Should().Be(12);
        KnowledgeSourceKeys.ReservedPrefixOf("Upload:x").Should().Be("upload:");
        KnowledgeSourceKeys.KnowledgeSourceIdOf("docs:dir:push:12").Should().BeNull();
        KnowledgeSourceKeys.ReservedPrefixOf("PUSH:x").Should().Be(KnowledgeSourceKeys.PushPrefix);
        KnowledgeSourceKeys.ReservedPrefixOf("docs:dir:wiki").Should().BeNull();
    }

    private static ProjectImportedDocument Document(int id, int sourceId, DateTime? archivedTime)
    {
        return new ProjectImportedDocument
        {
            Id = id,
            ProjectId = ProjectId,
            SourceKey = $"push:{sourceId}",
            Path = $"sentinel-{id}.md",
            Title = "sentinel title",
            Content = "sentinel body",
            ContentBytes = 13,
            ContentHash = "hash",
            KnowledgeSourceId = sourceId,
            SourceUrl = "https://sentinel.example.com",
            ArchivedTime = archivedTime
        };
    }

    private static ApiKeyCredential ApiKey(int id)
    {
        return new ApiKeyCredential
        {
            Id = id,
            Name = $"key {id}",
            KeyHash = $"hash-{id}",
            KeyPrefix = "sk-sem_",
            Scopes = "[\"Execute\"]",
            AllowedProjectIds = $"[{ProjectId}]"
        };
    }

    private ProjectKnowledgeSource Stored(int id, string? name = null, string? key = null, int[]? apiKeyIds = null)
    {
        var source = new ProjectKnowledgeSource
        {
            Id = id,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Push,
            Name = name ?? $"Source {id}",
            PushKey = key ?? $"key-{id}"
        };
        _sources.Add(source);
        _links.AddRange((apiKeyIds ?? []).Select(x => new ProjectKnowledgeSourceApiKey { KnowledgeSourceId = id, ApiKeyId = x }));

        return source;
    }

    private Task<CreatePushSourceResult> CreateAsync(string name = "CRM", string key = "crm", List<int>? apiKeyIds = null)
    {
        return CreateHandler().HandleAsync(new CreatePushSourceCommand(ProjectId, name, key, apiKeyIds), CancellationToken.None);
    }

    private Task<UpdatePushSourceResult> UpdateAsync(int id, string name, params int[] apiKeyIds)
    {
        return UpdateHandler().HandleAsync(new UpdatePushSourceCommand(id, name, apiKeyIds.ToList()), CancellationToken.None);
    }

    private UpdatePushSourceHandler UpdateHandler()
    {
        return new UpdatePushSourceHandler(
            _world.Factory(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            Clock(),
            NullLogger<UpdatePushSourceHandler>.Instance);
    }

    private CreatePushSourceHandler CreateHandler()
    {
        return new CreatePushSourceHandler(
            _world.Factory(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            Clock(),
            NullLogger<CreatePushSourceHandler>.Instance);
    }

    private SetKnowledgeSourceStateHandler StateHandler()
    {
        return new SetKnowledgeSourceStateHandler(
            _world.Factory(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            Clock(),
            NullLogger<SetKnowledgeSourceStateHandler>.Instance);
    }

    private RemoveKnowledgeSourceHandler RemoveHandler()
    {
        return new RemoveKnowledgeSourceHandler(
            _world.Factory(),
            Mock.Of<IBackgroundTaskService>(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<RemoveKnowledgeSourceHandler>.Instance);
    }

    private static TimeProvider Clock()
    {
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(new DateTimeOffset(Now));

        return clock.Object;
    }

    private static IBeaconActorAccessor Actors()
    {
        return RecordingSecurityAudit.Accessor(RecordingSecurityAudit.User(7, CuratorExternalId));
    }

    private IBeaconPermissionAccessor Permissions()
    {
        var permissions = new Mock<IBeaconPermissionAccessor>();
        permissions
            .Setup(x => x.GetCurrentAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _permissions);

        return permissions.Object;
    }

    private void AssertNothingWritten()
    {
        _world.Saved.Should().BeEmpty();
        _world.Audit.Events.Should().BeEmpty();
    }
}
