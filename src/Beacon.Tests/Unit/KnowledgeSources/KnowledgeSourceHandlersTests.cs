using FluentAssertions;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;
using Beacon.Api;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core;
using Beacon.Core.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Helpers;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The knowledge-source write handlers: the deployment lock and the DataSourceAdmin permission refuse first; the input is
/// stored in the form a sync reads it, with the credentials encrypted and kept when an update leaves them out; a change
/// of site or scope clears the sync cursors; and every change records one event that carries ids and flags only. The
/// list query never selects the credentials, on either provider. A connection test and a sync start pass the same checks;
/// a test answers a status code only and never sends stored credentials to another host. The routes exist only while the
/// deployment lock is on, the writes behind the DataSourceAdmin permission.
/// </summary>
[TestFixture]
public class KnowledgeSourceHandlersTests
{
    private const int ProjectId = 1;
    private const string CuratorExternalId = "ext-curator-7";
    private const string Email = "ops@acme.example";
    private const string ApiToken = "atl-token-1234567890";
    private const string StoredCipher = "stored-cipher";

    private static readonly Dictionary<string, (string Name, bool DataSourceAdmin)> ExpectedRoutes = new()
    {
        ["GET /beacon/api/projects/{projectId:int}/knowledge-sources/"] = ("GetKnowledgeSources", false),
        ["POST /beacon/api/projects/{projectId:int}/knowledge-sources/"] = ("CreateKnowledgeSource", true),
        ["PUT /beacon/api/knowledge-sources/{id:int}"] = ("UpdateKnowledgeSource", true),
        ["PUT /beacon/api/knowledge-sources/{id:int}/enabled"] = ("SetKnowledgeSourceState", true),
        ["PUT /beacon/api/knowledge-sources/{id:int}/audience"] = ("SetKnowledgeSourceAudience", true),
        ["DELETE /beacon/api/knowledge-sources/{id:int}"] = ("RemoveKnowledgeSource", true),
        ["POST /beacon/api/knowledge-sources/{id:int}/test"] = ("TestKnowledgeSource", true),
        ["POST /beacon/api/knowledge-sources/{id:int}/syncs"] = ("StartKnowledgeSourceSync", true),
        ["GET /beacon/api/knowledge-sources/{id:int}/syncs/{taskId:int}"] = ("GetKnowledgeSourceSync", false)
    };

    private ProjectAccessWorld _world = null!;
    private List<ProjectKnowledgeSource> _sources = null!;
    private KnowledgeSourceOptions _options = null!;
    private BeaconPermissionSet _permissions = null!;
    private List<string> _encrypted = null!;
    private RecordingConfluenceClient _client = null!;
    private Mock<IBackgroundTaskService> _tasks = null!;
    private string _storedCredentialsJson = null!;

    [SetUp]
    public void SetUp()
    {
        _world = new ProjectAccessWorld();
        _world.Project(ProjectId);
        _sources = [];
        _world.Serve(_sources);
        _world.Serve(new List<ProjectKnowledgeSourceApiKey>());
        _world.Serve(new List<ProjectDocumentUpload>());
        _options = new KnowledgeSourceOptions { Enabled = true, AllowedHosts = ["acme.atlassian.net", "other.atlassian.net"] };
        _permissions = new BeaconPermissionSet(false, new HashSet<string> { BeaconPermissions.DataSourceAdmin });
        _encrypted = [];
        _storedCredentialsJson = KnowledgeSourceCredentialsJson.Write(new ConfluenceCredentials(Email, ApiToken));
        _client = new RecordingConfluenceClient();
        _tasks = new Mock<IBackgroundTaskService>();
    }

    [Test]
    public async Task Create_StoresTheSourceWithEncryptedCredentials_AndRecordsOneEventWithoutNamesOrSecrets()
    {
        var result = await CreateHandler().HandleAsync(
            new CreateKnowledgeSourceCommand(ProjectId, "  Engineering wiki ", "https://ACME.atlassian.net/wiki/", [" ENG", "OPS", "ENG"], ["runbook"], "12345", Email, ApiToken),
            CancellationToken.None);

        var source = _world.Saved.OfType<ProjectKnowledgeSource>().Should().ContainSingle().Subject;
        result.KnowledgeSourceId.Should().Be(source.Id);
        source.ProjectId.Should().Be(ProjectId);
        source.Type.Should().Be(KnowledgeSourceType.Confluence);
        source.Name.Should().Be("Engineering wiki");
        source.BaseUrl.Should().Be("https://acme.atlassian.net/wiki");
        source.SpaceKeys.Should().Be("ENG,OPS");
        source.LabelFilter.Should().Be("runbook");
        source.RootPageId.Should().Be("12345");
        source.CreatedByUserId.Should().Be(CuratorExternalId);
        source.EncryptedCredentials.Should().Be("cipher-1");
        var credentials = KnowledgeSourceCredentialsJson.Read(_encrypted.Should().ContainSingle().Subject);
        credentials!.Email.Should().Be(Email);
        credentials.ApiToken.Should().Be(ApiToken);

        var auditEvent = _world.Audit.Single(Email, ApiToken, "acme.atlassian.net", "Engineering wiki", "runbook", "ENG", CuratorExternalId);
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeSourceCreated);
        auditEvent.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        auditEvent.ProjectId.Should().Be(ProjectId);
        auditEvent.DetailsJson.Should().Contain("\"spaceKeyCount\":2").And.Contain("\"labelCount\":1");
    }

    [Test]
    public async Task Create_IsRefused_WhileKnowledgeSourcesAreTurnedOff()
    {
        _options.Enabled = false;

        var act = () => CreateHandler().HandleAsync(NewSource(), CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.DisabledMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_WithoutTheDataSourceAdminPermission()
    {
        _permissions = BeaconPermissionSet.None;

        var act = () => CreateHandler().HandleAsync(NewSource(), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconForbiddenException>();
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsAllowed_ForAnAdmin()
    {
        _permissions = BeaconPermissionSet.Admin;

        await CreateHandler().HandleAsync(NewSource(), CancellationToken.None);

        _world.Saved.OfType<ProjectKnowledgeSource>().Should().ContainSingle();
    }

    [Test]
    public async Task Create_IsRefused_ForASiteOutsideTheAllowedHosts()
    {
        var act = () => CreateHandler().HandleAsync(NewSource(baseUrl: "https://evil.example.com/wiki"), CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>();
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForASpaceKeyOrLabelASyncWouldRefuse()
    {
        var badKey = () => CreateHandler().HandleAsync(NewSource(spaceKeys: ["ENG' OR 1=1"]), CancellationToken.None);
        var labelWithComma = () => CreateHandler().HandleAsync(NewSource(labels: ["a,b"]), CancellationToken.None);
        var noKeys = () => CreateHandler().HandleAsync(NewSource(spaceKeys: []), CancellationToken.None);

        await badKey.Should().ThrowAsync<KnowledgeSourceRefusedException>();
        await labelWithComma.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceInput.LabelCommaMessage);
        await noKeys.Should().ThrowAsync<KnowledgeSourceRefusedException>();
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForANameAnotherSourceOfTheProjectCarries()
    {
        _sources.Add(Stored(10));

        var act = () => CreateHandler().HandleAsync(NewSource(name: "Wiki"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NameTakenMessage);
        _world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task Create_IsRefused_ForAMissingProject()
    {
        var act = () => CreateHandler().HandleAsync(NewSource() with { ProjectId = 99 }, CancellationToken.None);

        await act.Should().ThrowAsync<BeaconNotFoundException>();
        AssertNothingWritten();
    }

    [Test]
    public async Task Update_WithoutCredentials_KeepsTheStoredOnes_AndAScopeChangeClearsTheSyncCursors()
    {
        var source = Stored(10);
        _sources.Add(source);

        var result = await UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG", "OPS"], null, null, null, ""),
            CancellationToken.None);

        result.Changed.Should().BeTrue();
        source.EncryptedCredentials.Should().Be(StoredCipher);
        _encrypted.Should().BeEmpty();
        source.SpaceKeys.Should().Be("ENG,OPS");
        source.LastSyncedTime.Should().BeNull();
        source.LastFullPassTime.Should().BeNull();
        var auditEvent = _world.Audit.Single(Email, ApiToken, "acme.atlassian.net", "Wiki");
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeSourceUpdated);
        auditEvent.ResourceId.Should().Be("10");
        auditEvent.DetailsJson.Should()
            .Contain("\"scopeChanged\":true")
            .And.Contain("\"credentialsChanged\":false")
            .And.Contain("\"cursorReset\":true");
    }

    [Test]
    public async Task Update_WithBothCredentials_ReplacesThem()
    {
        var source = Stored(10);
        _sources.Add(source);

        await UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], null, null, Email, ApiToken),
            CancellationToken.None);

        source.EncryptedCredentials.Should().Be("cipher-1");
        source.LastSyncedTime.Should().NotBeNull("new credentials alone keep the sync cursors");
        _world.Audit.Single(Email, ApiToken).DetailsJson.Should().Contain("\"credentialsChanged\":true").And.Contain("\"cursorReset\":false");
    }

    [Test]
    public async Task Update_IsRefused_WhenOnlyOneOfTheCredentialsIsGiven()
    {
        _sources.Add(Stored(10));

        var act = () => UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], null, null, null, ApiToken),
            CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceInput.PartialCredentialsMessage);
        _world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task Update_ToAnotherHost_NeedsTheCredentialsAgain()
    {
        var source = Stored(10);
        _sources.Add(source);

        var withoutCredentials = () => UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://other.atlassian.net/wiki", ["ENG"], null, null, null, null),
            CancellationToken.None);

        await withoutCredentials.Should().ThrowAsync<KnowledgeSourceRefusedException>()
            .WithMessage(KnowledgeSourceInput.SiteChangeNeedsCredentialsMessage);
        source.BaseUrl.Should().Be("https://acme.atlassian.net/wiki");

        await UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://other.atlassian.net/wiki", ["ENG"], null, null, Email, ApiToken),
            CancellationToken.None);

        source.BaseUrl.Should().Be("https://other.atlassian.net/wiki");
        source.EncryptedCredentials.Should().Be("cipher-1");
        source.LastFullPassTime.Should().BeNull();
        _world.Audit.Single(Email, ApiToken, "other.atlassian.net").DetailsJson.Should().Contain("\"hostChanged\":true");
    }

    [Test]
    public async Task Update_OfTheNameOnly_KeepsTheSyncCursors()
    {
        var source = Stored(10);
        _sources.Add(source);

        await UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Handbook", "https://acme.atlassian.net/wiki/", ["ENG"], null, null, null, null),
            CancellationToken.None);

        source.Name.Should().Be("Handbook");
        source.LastSyncedTime.Should().NotBeNull();
        source.LastFullPassTime.Should().NotBeNull();
        _world.Audit.Single("Handbook").DetailsJson.Should().Contain("\"nameChanged\":true").And.Contain("\"cursorReset\":false");
    }

    [Test]
    public async Task Update_ThatChangesNothing_RecordsNothing()
    {
        _sources.Add(Stored(10));

        var result = await UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], [], " ", null, null),
            CancellationToken.None);

        result.Changed.Should().BeFalse();
        _world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task Update_OfAMissingSource_IsNotFound_AndWithoutThePermission_IsForbidden()
    {
        var missing = () => UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], null, null, null, null),
            CancellationToken.None);
        await missing.Should().ThrowAsync<BeaconNotFoundException>();

        _sources.Add(Stored(10));
        _permissions = BeaconPermissionSet.None;
        var forbidden = () => UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Other", "https://acme.atlassian.net/wiki", ["ENG"], null, null, null, null),
            CancellationToken.None);
        await forbidden.Should().ThrowAsync<BeaconForbiddenException>();
        _world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task SetState_DisablesAndEnables_RecordingOneEventForEachChange()
    {
        var source = Stored(10);
        _sources.Add(source);

        var disabled = await StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(10, false), CancellationToken.None);
        var again = await StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(10, false), CancellationToken.None);

        disabled.DisabledTime.Should().NotBeNull();
        again.DisabledTime.Should().Be(disabled.DisabledTime);
        _world.Audit.Single().Action.Should().Be(SecurityAuditActions.KnowledgeSourceDisabled);

        var enabled = await StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(10, true), CancellationToken.None);

        enabled.DisabledTime.Should().BeNull();
        source.DisabledTime.Should().BeNull();
        _world.Audit.Of(SecurityAuditActions.KnowledgeSourceEnabled).Should().ContainSingle()
            .Which.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
    }

    [Test]
    public async Task SetState_IsRefused_WhileKnowledgeSourcesAreTurnedOff()
    {
        _sources.Add(Stored(10));
        _options.Enabled = false;

        var act = () => StateHandler().HandleAsync(new SetKnowledgeSourceStateCommand(10, false), CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>();
        _sources[0].DisabledTime.Should().BeNull();
    }

    [Test]
    public async Task SetAudience_ChangesTheSource_AndRecordsTheTwoAudiencesOnly()
    {
        var source = Stored(10);
        _sources.Add(source);

        var changed = await AudienceHandler().HandleAsync(new SetKnowledgeSourceAudienceCommand(10, DocumentAudience.Public, DocumentAudience.Project), CancellationToken.None);
        await AudienceHandler().HandleAsync(new SetKnowledgeSourceAudienceCommand(10, DocumentAudience.Public, DocumentAudience.Public), CancellationToken.None);

        changed.Should().Be(new SetKnowledgeSourceAudienceResult(10, DocumentAudience.Public));
        source.Audience.Should().Be(DocumentAudience.Public);
        var auditEvent = _world.Audit.Single(source.Name, "acme.atlassian.net", CuratorExternalId);
        auditEvent.Action.Should().Be("knowledge_sources.audience_changed");
        auditEvent.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        auditEvent.ResourceId.Should().Be("10");
        auditEvent.ProjectId.Should().Be(ProjectId);
        auditEvent.DetailsJson.Should().Be("""{"previousAudience":"Project","audience":"Public"}""");
    }

    // The page showed Public, someone else restricted the source, and the page then asks for SignedIn: that would open it again.
    [Test]
    public async Task SetAudience_IsAConflict_WhenTheSourceIsNoLongerAsTheCallerSawIt()
    {
        var source = Stored(10);
        source.Audience = DocumentAudience.Project;
        _sources.Add(source);

        var stale = () => AudienceHandler().HandleAsync(new SetKnowledgeSourceAudienceCommand(10, DocumentAudience.SignedIn, DocumentAudience.Public), CancellationToken.None);
        var unstated = () => AudienceHandler().HandleAsync(new SetKnowledgeSourceAudienceCommand(10, DocumentAudience.SignedIn, null), CancellationToken.None);

        (await stale.Should().ThrowAsync<BeaconConflictException>()).Which.Message.Should().Be(SetKnowledgeSourceAudienceHandler.AudienceChangedMessage);
        await unstated.Should().ThrowAsync<BeaconValidationException>();
        source.Audience.Should().Be(DocumentAudience.Project);
        _world.Audit.Events.Should().BeEmpty();
    }

    // The check is part of the update itself, so a change that lands between the read and the write is not overwritten.
    [Test]
    public async Task SetAudience_ChecksTheExpectedAudience_InTheUpdateItself([Values] bool sqlServer)
    {
        var capture = sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture();
        capture
            .ThenRow(10, ProjectId, (int)KnowledgeSourceType.Confluence, (int)DocumentAudience.Public)
            .ThenRowsAffected(0);
        var handler = new SetKnowledgeSourceAudienceHandler(
            capture.Factory(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<SetKnowledgeSourceAudienceHandler>.Instance);

        var act = () => handler.HandleAsync(new SetKnowledgeSourceAudienceCommand(10, DocumentAudience.SignedIn, DocumentAudience.Public), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconConflictException>("the row changed after it was read");
        var update = capture.Commands[^1];
        update.Should().StartWith("UPDATE").And.MatchRegex(sqlServer ? @"\[Audience\] = @\w+" : @"\.audience = @\w+");
        _world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task SetAudience_IsRefused_WithoutDataSourceAdmin_WhileTheTypeIsOff_AndForNoOrAnUnknownAudience()
    {
        _sources.Add(Stored(10));
        var change = (DocumentAudience? audience) => () => AudienceHandler().HandleAsync(new SetKnowledgeSourceAudienceCommand(10, audience, DocumentAudience.Project), CancellationToken.None);

        await change(null).Should().ThrowAsync<BeaconValidationException>();
        await change((DocumentAudience)3).Should().ThrowAsync<BeaconValidationException>();
        _permissions = BeaconPermissionSet.None;
        await change(DocumentAudience.Public).Should().ThrowAsync<BeaconForbiddenException>();
        _permissions = BeaconPermissionSet.Admin;
        _options.Enabled = false;
        await change(DocumentAudience.Public).Should().ThrowAsync<KnowledgeSourceRefusedException>();
        _options.Push.Enabled = true;
        await change(DocumentAudience.Public).Should().ThrowAsync<KnowledgeSourceRefusedException>("the lock of the source's own type is off");

        _sources[0].Audience.Should().Be(DocumentAudience.Project);
        _world.Audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task Remove_ArchivesTheSource_ReplacesItsCredentials_AndWipesEveryDocumentWithItsChunksAndVectors()
    {
        _sources.Add(Stored(10));
        _sources.Add(Stored(11));
        var earlier = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var documents = new List<ProjectImportedDocument>
        {
            Document(100, 10, "Runbook"),
            Document(101, 10, "Old page", archivedTime: earlier),
            Document(102, null, "Host handbook"),
            Document(103, 11, "Other source page")
        };
        var chunks = new List<McpDocChunk>
        {
            Chunk(200, 100),
            Chunk(201, 101),
            Chunk(202, 102),
            Chunk(203, null),
            Chunk(204, 103)
        };
        var embeddings = chunks
            .Select(x => Vector(x.Id + 1000, McpEmbeddingOwnerType.DocChunk, x.Id))
            .Append(Vector(2000, McpEmbeddingOwnerType.GlossaryTerm, 200))
            .ToList();
        _world.Serve(documents);
        _world.Serve(chunks);
        _world.Serve(embeddings);

        await RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);

        var source = _sources.Single(x => x.Id == 10);
        source.ArchivedTime.Should().NotBeNull();
        source.EncryptedCredentials.Should().Be(KnowledgeSourceRemoval.RemovedCredentials);
        _sources.Single(x => x.Id == 11).ArchivedTime.Should().BeNull();
        _sources.Single(x => x.Id == 11).EncryptedCredentials.Should().Be(StoredCipher);

        var wiped = documents
            .Where(x => x.KnowledgeSourceId == 10)
            .ToList();
        wiped.Should().HaveCount(2).And.OnlyContain(x =>
            x.ArchivedTime != null
            && x.Title == KnowledgeSourceRemoval.RemovedTitle
            && x.Content == string.Empty
            && x.ContentHash == string.Empty
            && x.FrontmatterJson == null
            && x.SourceUrl == null);
        documents.Single(x => x.Id == 100).ArchivedTime.Should().Be(source.ArchivedTime);
        documents.Single(x => x.Id == 101).ArchivedTime.Should().Be(earlier, "an already archived document keeps when it was archived");
        documents.Single(x => x.Id == 102).Title.Should().Be("Host handbook");
        documents.Single(x => x.Id == 103).Content.Should().Be("Other source page body");

        chunks.Select(x => x.Id).Should().BeEquivalentTo([202, 203, 204]);
        embeddings
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .Select(x => x.OwnerId)
            .Should().BeEquivalentTo([202, 203, 204]);
        embeddings.Should().Contain(x => x.OwnerType == McpEmbeddingOwnerType.GlossaryTerm, "only doc-chunk vectors of the wiped chunks go");

        var auditEvent = _world.Audit.Single(Email, ApiToken, "acme.atlassian.net", "Wiki", "Runbook", "Old page", CuratorExternalId);
        auditEvent.Action.Should().Be(SecurityAuditActions.KnowledgeSourceRemoved);
        auditEvent.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        auditEvent.ProjectId.Should().Be(ProjectId);
        auditEvent.DetailsJson.Should().Contain("\"knowledgeSourceId\":10")
            .And.Contain("\"projectId\":1")
            .And.Contain("\"documents\":2");
        _world.Transactions.Commits.Should().Be(1);
    }

    [Test]
    public async Task Remove_OfAnUploadSource_WipesFileNamesAndTheWaitingFile_ButNotWhileAFileIsRead()
    {
        _options.Upload.Enabled = true;
        var source = Stored(10);
        source.Type = KnowledgeSourceType.Upload;
        source.EncryptedCredentials = null;
        _sources.Add(source);
        var document = Document(100, 10, "Runbook");
        document.Path = "sentinel terms.docx";
        _world.Serve(new List<ProjectImportedDocument> { document });
        _world.Serve(new List<McpDocChunk>());
        _world.Serve(new List<McpEmbedding>());
        var waiting = new List<ProjectDocumentUpload>
        {
            new() { Id = 1, KnowledgeSourceId = 10, Payload = "enc:one" },
            new() { Id = 2, KnowledgeSourceId = 11, Payload = "enc:two" }
        };
        _world.Serve(waiting);
        var reading = true;
        _tasks
            .Setup(x => x.IsActiveAsync(BackgroundTaskKind.DocumentUpload, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => reading);
        var remove = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);

        await remove.Should().ThrowAsync<BeaconConflictException>().WithMessage(KnowledgeSourceInput.UploadActiveMessage);
        waiting.Should().HaveCount(2);
        source.ArchivedTime.Should().BeNull();

        reading = false;
        await remove();

        source.ArchivedTime.Should().NotBeNull();
        waiting.Should().ContainSingle("another source keeps its file").Which.KnowledgeSourceId.Should().Be(11);
        document.Path.Should().Be("/removed/100", "a file name is text the uploader chose");
        document.Content.Should().BeEmpty();
        _world.Audit.Single("sentinel", "Runbook", "enc:").Action.Should().Be(SecurityAuditActions.KnowledgeSourceRemoved);
    }

    [Test]
    public async Task Remove_WhileASyncOfTheSourceIsQueuedOrRunning_IsAConflict_AndChangesNothing()
    {
        _sources.Add(Stored(10));
        var documents = new List<ProjectImportedDocument> { Document(100, 10, "Runbook") };
        _world.Serve(documents);
        _tasks
            .Setup(x => x.IsActiveAsync(BackgroundTaskKind.KnowledgeSourceSync, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var act = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconConflictException>().WithMessage(KnowledgeSourceInput.SyncActiveMessage);
        _sources[0].ArchivedTime.Should().BeNull();
        _sources[0].EncryptedCredentials.Should().Be(StoredCipher);
        documents[0].Title.Should().Be("Runbook");
        _world.Audit.Events.Should().BeEmpty();
        _world.Transactions.Commits.Should().Be(0);
    }

    [Test]
    public async Task Remove_IsRefused_WhileKnowledgeSourcesAreTurnedOff_AndWithoutTheDataSourceAdminPermission()
    {
        _sources.Add(Stored(10));
        _options.Enabled = false;

        var off = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);
        await off.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.DisabledMessage);

        _options.Enabled = true;
        _permissions = BeaconPermissionSet.None;
        var forbidden = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);
        await forbidden.Should().ThrowAsync<BeaconForbiddenException>();

        _sources[0].ArchivedTime.Should().BeNull();
        _sources[0].EncryptedCredentials.Should().Be(StoredCipher);
        _world.Audit.Events.Should().BeEmpty();
        _tasks.Verify(x => x.IsActiveAsync(It.IsAny<BackgroundTaskKind>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task Remove_OfARemovedSource_AndOfAMissingOne_IsNotFound()
    {
        _sources.Add(Stored(10));
        _world.Serve(new List<ProjectImportedDocument>());
        await RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);

        var again = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(10), CancellationToken.None);
        var missing = () => RemoveHandler().HandleAsync(new RemoveKnowledgeSourceCommand(99), CancellationToken.None);

        await again.Should().ThrowAsync<BeaconNotFoundException>();
        await missing.Should().ThrowAsync<BeaconNotFoundException>();
        _world.Audit.Of(SecurityAuditActions.KnowledgeSourceRemoved).Should().ContainSingle()
            .Which.DetailsJson.Should().Contain("\"documents\":0");
    }

    [Test]
    public async Task CreateAndUpdate_MapAUniqueNameViolationAtTheSave_ToTheNameTakenMessage()
    {
        _sources.Add(Stored(10));
        _world.SaveFailure = new DbUpdateException(
            "duplicate key",
            new Npgsql.PostgresException("duplicate key", "ERROR", "ERROR", "23505"));

        var create = () => CreateHandler().HandleAsync(NewSource(name: "Taken meanwhile"), CancellationToken.None);
        var update = () => UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Taken meanwhile", "https://acme.atlassian.net/wiki", ["ENG"], null, null, null, null),
            CancellationToken.None);

        (await create.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NameTakenMessage))
            .Which.InnerException.Should().BeOfType<DbUpdateException>();
        (await update.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NameTakenMessage))
            .Which.InnerException.Should().BeOfType<DbUpdateException>();
    }

    [Test]
    public async Task Test_OfAStoredSource_SendsTheStoredCredentialsToTheStoredSite_AndRecordsTheStatusCodeOnly()
    {
        _sources.Add(Stored(10));

        var result = await TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, null, null, null, null), CancellationToken.None);

        result.Should().Be(new TestKnowledgeSourceResult(true, KnowledgeSourceConnectionCodes.Ok));
        _client.Calls.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new ConnectionTest("https://acme.atlassian.net/wiki", new ConfluenceCredentials(Email, ApiToken), ["ENG"]));
        var tested = _world.Audit.Single(Email, ApiToken, "acme.atlassian.net", "Wiki", "ENG", CuratorExternalId);
        tested.Action.Should().Be(SecurityAuditActions.KnowledgeSourceConnectionTested);
        tested.Outcome.Should().Be(SecurityAuditOutcomes.Success);
        tested.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        tested.ResourceId.Should().Be("10");
        tested.ProjectId.Should().Be(ProjectId);
        tested.DetailsJson.Should().Be("{\"status\":\"ok\"}");
        _world.Saved.Should().BeEmpty("a test saves nothing");
    }

    [TestCase(ConfluenceConnectionStatus.Unauthorized, KnowledgeSourceConnectionCodes.Unauthorized)]
    [TestCase(ConfluenceConnectionStatus.Forbidden, KnowledgeSourceConnectionCodes.Forbidden)]
    [TestCase(ConfluenceConnectionStatus.NotFound, KnowledgeSourceConnectionCodes.NotFound)]
    [TestCase(ConfluenceConnectionStatus.Unreachable, KnowledgeSourceConnectionCodes.Unreachable)]
    [TestCase(ConfluenceConnectionStatus.UnexpectedResponse, KnowledgeSourceConnectionCodes.UnexpectedResponse)]
    public async Task Test_AnswersTheSitesRefusal_AsAStatusCodeOnly(ConfluenceConnectionStatus status, string code)
    {
        _sources.Add(Stored(10));
        _client.Answer = new ConfluenceConnectionTestResult(status, 401);

        var result = await TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, null, null, null, null), CancellationToken.None);

        result.Should().Be(new TestKnowledgeSourceResult(false, code));
        var tested = _world.Audit.Single();
        tested.Outcome.Should().Be(SecurityAuditOutcomes.Failure);
        tested.DetailsJson.Should().Be($"{{\"status\":\"{code}\"}}");
    }

    [Test]
    public async Task Test_WithEditedValues_TestsThem_WithNewCredentialsOnAnotherHost_AndNeverReadsTheStoredOnes()
    {
        _sources.Add(Stored(10));
        // Stored credentials that cannot be read: had the test read them, it would have sent nothing.
        _storedCredentialsJson = "not json";

        await TestHandler().HandleAsync(
            new TestKnowledgeSourceCommand(10, "https://other.atlassian.net/wiki/", [" OPS", "OPS", "FIN"], "new@acme.example", "new-token"),
            CancellationToken.None);

        _client.Calls.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new ConnectionTest("https://other.atlassian.net/wiki", new ConfluenceCredentials("new@acme.example", "new-token"), ["OPS", "FIN"]));
        _world.Audit.Single("new@acme.example", "new-token", "other.atlassian.net", "OPS").Action
            .Should().Be(SecurityAuditActions.KnowledgeSourceConnectionTested);
    }

    [Test]
    public async Task Test_OfAnotherHost_WithoutNewCredentials_IsRefused_BeforeAnythingIsSent()
    {
        _sources.Add(Stored(10));

        var act = () => TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, "https://other.atlassian.net/wiki", null, null, null), CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceInput.SiteChangeNeedsCredentialsMessage);
        AssertNothingSent();
    }

    [Test]
    public async Task Test_OfAStoredSiteTheHostPolicyNoLongerAllows_IsRefused_BeforeAnythingIsSent()
    {
        _sources.Add(Stored(10));
        _options.AllowedHosts = ["other.atlassian.net"];

        var act = () => TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, null, null, null, null), CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotListedMessage);
        AssertNothingSent();
    }

    [Test]
    public async Task Test_WithUnreadableStoredCredentials_SendsNothing_AndAnswersThatCode()
    {
        _sources.Add(Stored(10));
        _storedCredentialsJson = "not json";

        var result = await TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, null, null, null, null), CancellationToken.None);

        result.Should().Be(new TestKnowledgeSourceResult(false, KnowledgeSourceConnectionCodes.CredentialsUnreadable));
        _client.Calls.Should().BeEmpty();
        _world.Audit.Single().DetailsJson.Should().Be("{\"status\":\"credentials_unreadable\"}");
    }

    [Test]
    public async Task Test_IsRefused_WhileOff_WithoutThePermission_ForADisabledSource_AndForAMissingOne()
    {
        var source = Stored(10);
        _sources.Add(source);
        var test = () => TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, null, null, null, null), CancellationToken.None);

        _options.Enabled = false;
        await test.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.DisabledMessage);

        _options.Enabled = true;
        _permissions = BeaconPermissionSet.None;
        await test.Should().ThrowAsync<BeaconForbiddenException>();

        _permissions = BeaconPermissionSet.Admin;
        source.DisabledTime = DateTime.UtcNow;
        await test.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.DisabledSourceMessage);

        _sources.Clear();
        await test.Should().ThrowAsync<BeaconNotFoundException>();
        AssertNothingSent();
    }

    [Test]
    public async Task StartSync_StartsTheSourcesSyncTask_WithTheRequestOnRecord()
    {
        _sources.Add(Stored(10));
        Func<int, SecurityAuditEntry>? auditEvent = null;
        var ticket = new BackgroundTaskTicket(51, "job-51", BackgroundTaskState.Queued);
        _tasks
            .Setup(x => x.StartAsync(BackgroundTaskKind.KnowledgeSourceSync, 10, It.IsAny<Func<int, SecurityAuditEntry>?>(), It.IsAny<BackgroundTaskGrant?>(), It.IsAny<CancellationToken>()))
            .Callback((BackgroundTaskKind _, int _, Func<int, SecurityAuditEntry>? entry, BackgroundTaskGrant? _, CancellationToken _) => auditEvent = entry)
            .ReturnsAsync(ticket);

        var result = await StartSyncHandler().HandleAsync(new StartKnowledgeSourceSyncCommand(10), CancellationToken.None);

        result.Should().Be(ticket);
        var requested = auditEvent!(51);
        requested.Action.Should().Be(SecurityAuditActions.KnowledgeSourceSyncRequested);
        requested.ResourceType.Should().Be(SecurityAuditResources.KnowledgeSource);
        requested.ResourceId.Should().Be("10");
        requested.ProjectId.Should().Be(ProjectId);
        requested.Details!.ToJson().Should().Be("{\"taskId\":51,\"permissionSource\":null}");
    }

    [Test]
    public async Task StartSync_WhileASyncOfTheSourceIsQueuedOrRunning_IsRateLimited()
    {
        _sources.Add(Stored(10));

        var act = () => StartSyncHandler().HandleAsync(new StartKnowledgeSourceSyncCommand(10), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconRateLimitedException>().WithMessage(StartKnowledgeSourceSyncHandler.AlreadyRunningMessage);
    }

    [Test]
    public async Task StartSync_IsRefused_WhileOff_WithoutThePermission_ForADisabledSource_AndForAMissingOne_WithoutATask()
    {
        var source = Stored(10);
        _sources.Add(source);
        var start = () => StartSyncHandler().HandleAsync(new StartKnowledgeSourceSyncCommand(10), CancellationToken.None);

        _options.Enabled = false;
        await start.Should().ThrowAsync<KnowledgeSourceRefusedException>();

        _options.Enabled = true;
        _permissions = BeaconPermissionSet.None;
        await start.Should().ThrowAsync<BeaconForbiddenException>();

        _permissions = BeaconPermissionSet.Admin;
        source.DisabledTime = DateTime.UtcNow;
        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.DisabledSourceMessage);

        _sources.Clear();
        await start.Should().ThrowAsync<BeaconNotFoundException>();
        _tasks.VerifyNoOtherCalls();
    }

    [Test]
    public async Task APushSource_HasNoSiteToUpdateTestOrSync()
    {
        _sources.Add(new ProjectKnowledgeSource
        {
            Id = 10,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Push,
            Name = "CRM",
            PushKey = "crm"
        });

        var update = () => UpdateHandler().HandleAsync(
            new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], null, null, Email, ApiToken),
            CancellationToken.None);
        var test = () => TestHandler().HandleAsync(new TestKnowledgeSourceCommand(10, null, null, null, null), CancellationToken.None);
        var start = () => StartSyncHandler().HandleAsync(new StartKnowledgeSourceSyncCommand(10), CancellationToken.None);

        await update.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NotConfluenceMessage);
        await test.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NotConfluenceMessage);
        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NotSyncedMessage);
        AssertNothingSent();
        _tasks.VerifyNoOtherCalls();
        _sources.Single().BaseUrl.Should().BeNull();
    }

    [Test]
    public async Task GetSync_ReadsTheSourcesSyncTask()
    {
        var status = new BackgroundTaskStatus(51, "job-51", BackgroundTaskState.Succeeded, DateTime.UtcNow, DateTime.UtcNow, DateTime.UtcNow, null, 2);
        _tasks
            .Setup(x => x.GetStatusAsync(BackgroundTaskKind.KnowledgeSourceSync, 10, 51, It.IsAny<CancellationToken>()))
            .ReturnsAsync(status);

        var result = await new GetKnowledgeSourceSyncHandler(_tasks.Object).HandleAsync(new GetKnowledgeSourceSyncQuery(10, 51), CancellationToken.None);

        result.Should().Be(status);
    }

    [Test]
    public void TheNewRequests_CheckTheSourcesProject_CurateToTestOrSync_ReadToFollowASync()
    {
        static IEnumerable<(ProjectResourceKind, int, ProjectAction)> ChecksOf(IProjectAuthorizedRequest request) => request.ProjectChecks
            .Select(x => (x.Resource.Kind, x.Resource.Id, x.Action));

        ChecksOf(new TestKnowledgeSourceCommand(10, null, null, null, null)).Should().Equal((ProjectResourceKind.KnowledgeSource, 10, ProjectAction.Curate));
        ChecksOf(new StartKnowledgeSourceSyncCommand(10)).Should().Equal((ProjectResourceKind.KnowledgeSource, 10, ProjectAction.Curate));
        ChecksOf(new GetKnowledgeSourceSyncQuery(10, 51)).Should().Equal((ProjectResourceKind.KnowledgeSource, 10, ProjectAction.Read));
        new TestKnowledgeSourceCommand(10, null, null, Email, ApiToken).ToString().Should().NotContain(Email).And.NotContain(ApiToken);
    }

    [Test]
    public async Task WhileKnowledgeSourcesAreOn_EachRequestHasOneRoute_AndTheWritesNeedDataSourceAdmin()
    {
        var routes = (await ReadRoutesAsync(knowledgeSourcesEnabled: true))
            .Where(x => x.Pattern.Contains("knowledge-sources", StringComparison.Ordinal))
            .ToList();

        routes.Select(x => x.Key).Should().BeEquivalentTo(ExpectedRoutes.Keys);
        foreach (var route in routes)
        {
            var (name, dataSourceAdmin) = ExpectedRoutes[route.Key];
            route.Name.Should().Be(name, route.Key);
            route.Policies.Contains(BeaconPermissions.DataSourceAdminPolicy).Should().Be(dataSourceAdmin, route.Key);
            route.PermissionRequired.Should().Be(dataSourceAdmin, route.Key);
        }
    }

    [Test]
    public async Task WhileKnowledgeSourcesAreOff_NoRouteIsMapped()
    {
        var routes = await ReadRoutesAsync(knowledgeSourcesEnabled: false);

        routes.Should().NotBeEmpty();
        routes.Should().NotContain(x => x.Pattern.Contains("knowledge-sources", StringComparison.Ordinal));
    }

    [Test]
    public async Task WhileOnlyPushSourcesAreOn_TheSharedAndPushRoutesAreMapped_AndNoConfluenceRoute()
    {
        var routes = (await ReadRoutesAsync(knowledgeSourcesEnabled: false, pushEnabled: true))
            .Where(x => x.Name?.Contains("Push", StringComparison.Ordinal) == true || x.Pattern.Contains("knowledge-sources", StringComparison.Ordinal))
            .ToDictionary(x => x.Key, x => (x.Name, DataSourceAdmin: x.PermissionRequired));

        routes.Should().BeEquivalentTo(new Dictionary<string, (string? Name, bool DataSourceAdmin)>
        {
            ["GET /beacon/api/projects/{projectId:int}/knowledge-sources/"] = ("GetKnowledgeSources", false),
            ["PUT /beacon/api/knowledge-sources/{id:int}/enabled"] = ("SetKnowledgeSourceState", true),
            ["PUT /beacon/api/knowledge-sources/{id:int}/audience"] = ("SetKnowledgeSourceAudience", true),
            ["DELETE /beacon/api/knowledge-sources/{id:int}"] = ("RemoveKnowledgeSource", true),
            ["POST /beacon/api/projects/{projectId:int}/push-sources"] = ("CreatePushSource", true),
            ["PUT /beacon/api/push-sources/{id:int}"] = ("UpdatePushSource", true),
            ["PUT /beacon/api/projects/{projectId:int}/documents/{sourceKey}/{**path}"] = ("PushDocument", false),
            ["DELETE /beacon/api/projects/{projectId:int}/documents/{sourceKey}/{**path}"] = ("ArchivePushedDocument", false)
        });
    }

    [Test]
    public async Task WhileOnlyQuestionAnswersAreOn_TheSharedAndPairRoutesAreMapped_AndACuratorNeedsNoDataSourceAdmin()
    {
        var routes = (await ReadRoutesAsync(knowledgeSourcesEnabled: false, questionAnswersEnabled: true))
            .Where(x => x.Name?.Contains("Push", StringComparison.Ordinal) == true
                || x.Pattern.Contains("question-answers", StringComparison.Ordinal)
                || x.Pattern.Contains("knowledge-sources", StringComparison.Ordinal))
            .ToDictionary(x => x.Key, x => (x.Name, DataSourceAdmin: x.PermissionRequired));

        routes.Should().BeEquivalentTo(new Dictionary<string, (string? Name, bool DataSourceAdmin)>
        {
            ["GET /beacon/api/projects/{projectId:int}/knowledge-sources/"] = ("GetKnowledgeSources", false),
            ["PUT /beacon/api/knowledge-sources/{id:int}/enabled"] = ("SetKnowledgeSourceState", true),
            ["PUT /beacon/api/knowledge-sources/{id:int}/audience"] = ("SetKnowledgeSourceAudience", true),
            ["DELETE /beacon/api/knowledge-sources/{id:int}"] = ("RemoveKnowledgeSource", true),
            ["GET /beacon/api/projects/{projectId:int}/question-answers/"] = ("GetQuestionAnswers", false),
            ["POST /beacon/api/projects/{projectId:int}/question-answers/"] = ("CreateQuestionAnswer", false),
            ["PUT /beacon/api/projects/{projectId:int}/question-answers/{documentId:int}"] = ("UpdateQuestionAnswer", false),
            ["DELETE /beacon/api/projects/{projectId:int}/question-answers/{documentId:int}"] = ("DeleteQuestionAnswer", false)
        });
    }

    [Test]
    public async Task SuggestionRoutes_AreMappedOnlyWithTheirLock_AndNeedNoDataSourceAdmin()
    {
        var off = await ReadRoutesAsync(knowledgeSourcesEnabled: true, questionAnswersEnabled: true);
        var on = await ReadRoutesAsync(knowledgeSourcesEnabled: false, questionAnswersEnabled: true, suggestionsEnabled: true);

        off.Where(IsSuggestionRoute).Should().BeEmpty();
        on.Where(IsSuggestionRoute).ToDictionary(x => x.Key, x => (x.Name, DataSourceAdmin: x.PermissionRequired))
            .Should().BeEquivalentTo(new Dictionary<string, (string? Name, bool DataSourceAdmin)>
            {
                ["POST /beacon/api/projects/{projectId:int}/knowledge-gaps"] = ("ReportKnowledgeGap", false),
                ["POST /beacon/api/projects/{projectId:int}/knowledge-suggestions/"] = ("SuggestQuestionAnswer", false),
                ["GET /beacon/api/projects/{projectId:int}/knowledge-suggestions/"] = ("GetKnowledgeSuggestions", false),
                ["PUT /beacon/api/projects/{projectId:int}/knowledge-suggestions/{suggestionId:int}"] = ("UpdateKnowledgeSuggestion", false),
                ["POST /beacon/api/projects/{projectId:int}/knowledge-suggestions/{suggestionId:int}/accept"] = ("AcceptKnowledgeSuggestion", false),
                ["DELETE /beacon/api/projects/{projectId:int}/knowledge-suggestions/{suggestionId:int}"] = ("DismissKnowledgeSuggestion", false)
            });
        on.Where(x => x.ViewerAccess).Where(IsSuggestionRoute).Select(x => x.Name)
            .Should().BeEquivalentTo("ReportKnowledgeGap", "SuggestQuestionAnswer");

        static bool IsSuggestionRoute(Route route) => route.Pattern.Contains("knowledge-gaps", StringComparison.Ordinal)
            || route.Pattern.Contains("knowledge-suggestions", StringComparison.Ordinal);
    }

    [Test]
    public async Task WhileOnlyUploadsAreOn_TheSharedAndUploadRoutesAreMapped_AndTheWritesNeedDataSourceAdmin()
    {
        var routes = (await ReadRoutesAsync(knowledgeSourcesEnabled: false, uploadEnabled: true))
            .Where(x => x.Name?.Contains("Push", StringComparison.Ordinal) == true
                || x.Pattern.Contains("upload", StringComparison.Ordinal)
                || x.Pattern.Contains("knowledge-sources", StringComparison.Ordinal))
            .ToDictionary(x => x.Key, x => (x.Name, DataSourceAdmin: x.PermissionRequired));

        routes.Should().BeEquivalentTo(new Dictionary<string, (string? Name, bool DataSourceAdmin)>
        {
            ["GET /beacon/api/projects/{projectId:int}/knowledge-sources/"] = ("GetKnowledgeSources", false),
            ["PUT /beacon/api/knowledge-sources/{id:int}/enabled"] = ("SetKnowledgeSourceState", true),
            ["PUT /beacon/api/knowledge-sources/{id:int}/audience"] = ("SetKnowledgeSourceAudience", true),
            ["DELETE /beacon/api/knowledge-sources/{id:int}"] = ("RemoveKnowledgeSource", true),
            ["POST /beacon/api/projects/{projectId:int}/upload-sources"] = ("CreateUploadSource", true),
            ["POST /beacon/api/upload-sources/{id:int}/uploads"] = ("UploadDocument", true),
            ["GET /beacon/api/upload-sources/{id:int}/uploads/{taskId:int}"] = ("GetDocumentUpload", false),
            ["GET /beacon/api/upload-sources/{knowledgeSourceId:int}/documents"] = ("GetUploadedDocuments", false),
            ["DELETE /beacon/api/upload-sources/{id:int}/documents/{documentId:int}"] = ("DeleteUploadedDocument", true)
        });
    }

    [Test]
    public async Task WhileOnlyWebsitesAreOn_TheSharedSyncAndWebsiteRoutesAreMapped_AndNoConfluenceRoute()
    {
        var routes = (await ReadRoutesAsync(knowledgeSourcesEnabled: false, websiteEnabled: true))
            .Where(x => x.Name?.Contains("Push", StringComparison.Ordinal) == true
                || x.Pattern.Contains("website", StringComparison.Ordinal)
                || x.Pattern.Contains("knowledge-sources", StringComparison.Ordinal))
            .ToDictionary(x => x.Key, x => (x.Name, DataSourceAdmin: x.PermissionRequired));

        routes.Should().BeEquivalentTo(new Dictionary<string, (string? Name, bool DataSourceAdmin)>
        {
            ["GET /beacon/api/projects/{projectId:int}/knowledge-sources/"] = ("GetKnowledgeSources", false),
            ["PUT /beacon/api/knowledge-sources/{id:int}/enabled"] = ("SetKnowledgeSourceState", true),
            ["PUT /beacon/api/knowledge-sources/{id:int}/audience"] = ("SetKnowledgeSourceAudience", true),
            ["DELETE /beacon/api/knowledge-sources/{id:int}"] = ("RemoveKnowledgeSource", true),
            ["POST /beacon/api/knowledge-sources/{id:int}/syncs"] = ("StartKnowledgeSourceSync", true),
            ["GET /beacon/api/knowledge-sources/{id:int}/syncs/{taskId:int}"] = ("GetKnowledgeSourceSync", false),
            ["POST /beacon/api/projects/{projectId:int}/website-sources"] = ("CreateWebsiteSource", true),
            ["PUT /beacon/api/website-sources/{id:int}"] = ("UpdateWebsiteSource", true),
            ["POST /beacon/api/website-sources/{id:int}/test"] = ("TestWebsiteSource", true)
        });
    }

    [Test]
    public async Task WhilePushSourcesAreOff_NoPushRouteIsMapped()
    {
        var routes = await ReadRoutesAsync(knowledgeSourcesEnabled: true);

        routes.Should().NotContain(x => x.Name != null && x.Name.Contains("Push", StringComparison.Ordinal));
    }

    // ---- input limits: each refusal names the rule and nothing is stored ----

    [Test]
    public async Task Create_IsRefused_ForANameLongerThanTheColumn_AndAcceptsOneAtTheLimit()
    {
        var tooLong = () => CreateHandler().HandleAsync(NewSource(name: new string('n', ProjectKnowledgeSource.MaxNameLength + 1)), CancellationToken.None);

        await tooLong.Should().ThrowAsync<BeaconValidationException>().WithMessage(KnowledgeSourceInput.NameTooLongMessage);
        AssertNothingWritten();

        await CreateHandler().HandleAsync(NewSource(name: new string('n', ProjectKnowledgeSource.MaxNameLength)), CancellationToken.None);

        _world.Saved.OfType<ProjectKnowledgeSource>().Should().ContainSingle().Which.Name.Should().HaveLength(ProjectKnowledgeSource.MaxNameLength);
    }

    [Test]
    public async Task Create_IsRefused_ForABlankName()
    {
        var act = () => CreateHandler().HandleAsync(NewSource(name: "   "), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage(KnowledgeSourceInput.NameRequiredMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForSpaceKeysThatTogetherOutgrowTheStoredColumn()
    {
        var keys = Enumerable.Range(0, 3).Select(x => new string((char)('A' + x), 200)).ToList();

        var act = () => CreateHandler().HandleAsync(NewSource(spaceKeys: keys), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconValidationException>().WithMessage(KnowledgeSourceInput.ScopeTooLongMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForLabelsThatTogetherOutgrowTheStoredColumn()
    {
        var labels = new List<string> { new('a', 150), new('b', 150) };

        var act = () => CreateHandler().HandleAsync(NewSource(labels: labels), CancellationToken.None);

        await act.Should().ThrowAsync<BeaconValidationException>().WithMessage(KnowledgeSourceInput.ScopeTooLongMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Create_IsRefused_ForASpaceKeyOverItsLimit_ForTooManyKeys_AndForALabelOverItsLimit()
    {
        var longKey = () => CreateHandler().HandleAsync(NewSource(spaceKeys: [new string('K', ConfluenceClient.MaxSpaceKeyLength + 1)]), CancellationToken.None);
        var manyKeys = () => CreateHandler().HandleAsync(
            NewSource(spaceKeys: Enumerable.Range(0, ConfluenceClient.MaxSpaceKeys + 1).Select(x => $"K{x}").ToList()),
            CancellationToken.None);
        var longLabel = () => CreateHandler().HandleAsync(NewSource(labels: [new string('l', ConfluenceClient.MaxLabelLength + 1)]), CancellationToken.None);
        var manyLabels = () => CreateHandler().HandleAsync(
            NewSource(labels: Enumerable.Range(0, ConfluenceClient.MaxLabels + 1).Select(x => $"l{x}").ToList()),
            CancellationToken.None);

        await longKey.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.SpaceKeyMessage);
        await manyKeys.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.TooManySpaceKeysMessage);
        await longLabel.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.LabelMessage);
        await manyLabels.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.TooManyLabelsMessage);
        AssertNothingWritten();
    }

    [TestCase("123456789012345678901", Description = "one digit over the limit")]
    [TestCase("12ab", Description = "not digits")]
    [TestCase("12 OR 1=1", Description = "an injection attempt")]
    public async Task Create_IsRefused_ForARootPageIdThatIsNotUpToTwentyDigits(string rootPageId)
    {
        var command = new CreateKnowledgeSourceCommand(ProjectId, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], null, rootPageId, Email, ApiToken);

        var act = () => CreateHandler().HandleAsync(command, CancellationToken.None);

        await act.Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.RootPageMessage);
        AssertNothingWritten();
    }

    [Test]
    public async Task Update_IsRefused_ForANameOrScopeOverTheLimits_AndKeepsTheStoredSource()
    {
        var source = Stored(10);
        _sources.Add(source);
        var longName = new UpdateKnowledgeSourceCommand(10, new string('n', ProjectKnowledgeSource.MaxNameLength + 1), "https://acme.atlassian.net/wiki", ["ENG"], null, null, null, "");
        var longScope = new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", [new string('A', 200), new string('B', 200), new string('C', 200)], null, null, null, "");
        var badRoot = new UpdateKnowledgeSourceCommand(10, "Wiki", "https://acme.atlassian.net/wiki", ["ENG"], null, "1234567890123456789012", null, "");

        await ((Func<Task>)(() => UpdateHandler().HandleAsync(longName, CancellationToken.None))).Should().ThrowAsync<BeaconValidationException>().WithMessage(KnowledgeSourceInput.NameTooLongMessage);
        await ((Func<Task>)(() => UpdateHandler().HandleAsync(longScope, CancellationToken.None))).Should().ThrowAsync<BeaconValidationException>().WithMessage(KnowledgeSourceInput.ScopeTooLongMessage);
        await ((Func<Task>)(() => UpdateHandler().HandleAsync(badRoot, CancellationToken.None))).Should().ThrowAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.RootPageMessage);

        source.Name.Should().Be("Wiki");
        source.SpaceKeys.Should().Be("ENG");
        source.RootPageId.Should().BeNull();
        _world.Audit.Events.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void KnowledgeSourceListQuery_Translates(bool sqlServer)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = GetKnowledgeSourcesHandler.ListQuery(context, ProjectId)
            .ApplyListRequest(new GetKnowledgeSourcesQuery { ProjectId = ProjectId }, defaultSort: "name")
            .ToQueryString();

        sql.Should().NotContainEquivalentOf("encrypted");
        sql.Should().ContainEquivalentOf(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        sql.Should().ContainEquivalentOf("COUNT(");
    }

    // Every /beacon/api route MapBeaconApi maps, read from the endpoint data sources without starting a server (building
    // them also binds each handler's parameters, so a route that cannot bind its request fails here).
    private static async Task<List<Route>> ReadRoutesAsync(
        bool knowledgeSourcesEnabled,
        bool pushEnabled = false,
        bool questionAnswersEnabled = false,
        bool uploadEnabled = false,
        bool suggestionsEnabled = false,
        bool websiteEnabled = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(Mock.Of<IMediator>());
        builder.Services.AddSingleton(Mock.Of<IApiKeyService>());
        builder.Services.AddSingleton(new BeaconConfiguration());
        builder.Services.AddSingleton(Mock.Of<IActorUserResolver>());
        builder.Services.AddSingleton(Mock.Of<IBeaconAuthenticationProvider>());
        builder.Services.AddSingleton(Mock.Of<IBeaconAuthorizationProvider>());
        builder.Services.AddSingleton(Mock.Of<IBeaconUserContext>());
        builder.Services.AddSingleton(Mock.Of<IRoleService>());
        builder.Services.AddSingleton(Mock.Of<IUserManagementService>());
        builder.Services.AddSingleton(Mock.Of<IDbContextFactory<BeaconContext>>());
        builder.Services.AddSingleton(new BeaconApiOptions { Realtime = false });
        builder.Services.AddSingleton(Options.Create(new KnowledgeSourceOptions
        {
            Enabled = knowledgeSourcesEnabled,
            Push = { Enabled = pushEnabled },
            QuestionAnswers = { Enabled = questionAnswersEnabled },
            Upload = { Enabled = uploadEnabled },
            Suggestions = { Enabled = suggestionsEnabled },
            Website = { Enabled = websiteEnabled }
        }));
        builder.Services.AddAntiforgery();
        builder.Services.AddRouting();
        builder.Services.AddBeaconApiAuthorization();
        await using var app = builder.Build();
        app.MapBeaconApi();

        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(x => x.RoutePattern.RawText?.StartsWith("/beacon/api/", StringComparison.Ordinal) == true)
            .SelectMany(x => (x.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(y =>
                    new Route(
                        $"{y} {x.RoutePattern.RawText}",
                        x.RoutePattern.RawText!,
                        x.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                        x.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>()
                            .Select(z => z.Policy)
                            .OfType<string>()
                            .ToList(),
                        x.Metadata.GetMetadata<BeaconFunctionalPermissionMetadata>()?.IsRequired == true,
                        x.Metadata.GetMetadata<BeaconViewerAccessMetadata>() != null)))
            .ToList();
    }

    private CreateKnowledgeSourceHandler CreateHandler()
    {
        return new CreateKnowledgeSourceHandler(
            _world.Factory(),
            new KnowledgeSourceHostPolicy(Options.Create(_options)),
            Encryption(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<CreateKnowledgeSourceHandler>.Instance);
    }

    private UpdateKnowledgeSourceHandler UpdateHandler()
    {
        return new UpdateKnowledgeSourceHandler(
            _world.Factory(),
            new KnowledgeSourceHostPolicy(Options.Create(_options)),
            Encryption(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<UpdateKnowledgeSourceHandler>.Instance);
    }

    private SetKnowledgeSourceStateHandler StateHandler()
    {
        return new SetKnowledgeSourceStateHandler(
            _world.Factory(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            TimeProvider.System,
            NullLogger<SetKnowledgeSourceStateHandler>.Instance);
    }

    private SetKnowledgeSourceAudienceHandler AudienceHandler()
    {
        return new SetKnowledgeSourceAudienceHandler(
            _world.Factory(),
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<SetKnowledgeSourceAudienceHandler>.Instance);
    }

    private RemoveKnowledgeSourceHandler RemoveHandler()
    {
        return new RemoveKnowledgeSourceHandler(
            _world.Factory(),
            _tasks.Object,
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<RemoveKnowledgeSourceHandler>.Instance);
    }

    private static ProjectImportedDocument Document(int id, int? knowledgeSourceId, string title, DateTime? archivedTime = null)
    {
        return new ProjectImportedDocument
        {
            Id = id,
            ProjectId = ProjectId,
            SourceKey = knowledgeSourceId == null ? "handbook" : KnowledgeSourceSyncService.SourceKeyOf(knowledgeSourceId.Value),
            Path = $"page-{id}",
            Title = title,
            Content = $"{title} body",
            ContentHash = "hash",
            FrontmatterJson = "{\"space\":\"ENG\"}",
            KnowledgeSourceId = knowledgeSourceId,
            SourceUrl = knowledgeSourceId == null ? null : $"https://acme.atlassian.net/wiki/pages/{id}",
            ArchivedTime = archivedTime
        };
    }

    private static McpDocChunk Chunk(int id, int? documentId)
    {
        return new McpDocChunk
        {
            Id = id,
            ProjectId = ProjectId,
            ImportedDocumentId = documentId,
            ChunkText = $"chunk {id}"
        };
    }

    private static McpEmbedding Vector(int id, McpEmbeddingOwnerType ownerType, int ownerId)
    {
        return new McpEmbedding
        {
            Id = id,
            ProjectId = ProjectId,
            OwnerType = ownerType,
            OwnerId = ownerId,
            EmbeddingBytes = [1, 2, 3, 4],
            Model = "test-model",
            Dimensions = 1
        };
    }

    private TestKnowledgeSourceHandler TestHandler()
    {
        return new TestKnowledgeSourceHandler(
            _world.Factory(),
            new KnowledgeSourceHostPolicy(Options.Create(_options)),
            Encryption(),
            _client,
            Actors(),
            Permissions(),
            Options.Create(_options),
            _world.Audit,
            NullLogger<TestKnowledgeSourceHandler>.Instance);
    }

    // Off a request: no permission grant is recorded on the task.
    private StartKnowledgeSourceSyncHandler StartSyncHandler()
    {
        var requesterPermissions = new BackgroundTaskRequesterPermissions(
            TestRequestPrincipal.OffRequest(),
            Permissions(),
            Actors(),
            Mock.Of<IProjectAccessEvaluator>(),
            _world.Factory(),
            Options.Create(new RoleMappingOptions()),
            TimeProvider.System,
            new BeaconPermissionLog(TimeProvider.System, NullLogger<BeaconPermissionLog>.Instance));

        return new StartKnowledgeSourceSyncHandler(
            _tasks.Object,
            _world.Factory(),
            Actors(),
            Permissions(),
            requesterPermissions,
            Options.Create(_options),
            NullLogger<StartKnowledgeSourceSyncHandler>.Instance);
    }

    private static CreateKnowledgeSourceCommand NewSource(
        string name = "Engineering wiki",
        string baseUrl = "https://acme.atlassian.net/wiki",
        List<string>? spaceKeys = null,
        List<string>? labels = null)
    {
        return new CreateKnowledgeSourceCommand(ProjectId, name, baseUrl, spaceKeys ?? ["ENG"], labels, null, Email, ApiToken);
    }

    private static ProjectKnowledgeSource Stored(int id)
    {
        return new ProjectKnowledgeSource
        {
            Id = id,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Confluence,
            Name = "Wiki",
            BaseUrl = "https://acme.atlassian.net/wiki",
            SpaceKeys = "ENG",
            EncryptedCredentials = StoredCipher,
            LastSyncedTime = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc),
            LastFullPassTime = new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc),
            CreatedByUserId = CuratorExternalId
        };
    }

    private IEncryptionService Encryption()
    {
        var encryption = new Mock<IEncryptionService>();
        encryption
            .Setup(x => x.Encrypt(It.IsAny<string>()))
            .Returns((string plain) =>
            {
                _encrypted.Add(plain);

                return $"cipher-{_encrypted.Count}";
            });
        encryption
            .Setup(x => x.Decrypt(StoredCipher))
            .Returns(() => _storedCredentialsJson);

        return encryption.Object;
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

    private void AssertNothingSent()
    {
        _client.Calls.Should().BeEmpty();
        _world.Audit.Events.Should().BeEmpty();
    }

    private void AssertNothingWritten()
    {
        _world.Saved.OfType<ProjectKnowledgeSource>().Should().BeEmpty();
        _encrypted.Should().BeEmpty();
        _world.Audit.Events.Should().BeEmpty();
    }

    private sealed record ConnectionTest(string SiteUrl, ConfluenceCredentials Credentials, IReadOnlyList<string> SpaceKeys);

    /// <summary>The site, as a connection test reaches it: the answer a test sets, and every call with what it carried.</summary>
    private sealed class RecordingConfluenceClient : IConfluenceClient
    {
        public ConfluenceConnectionTestResult Answer { get; set; } = new(ConfluenceConnectionStatus.Ok, 200);

        public List<ConnectionTest> Calls { get; } = [];

        public Task<ConfluencePageListing> GetChangedPagesAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            DateTime? modifiedSinceUtc,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
            => throw new NotSupportedException("A handler never reads pages.");

        public Task<ConfluencePageIdListing> GetPageIdsAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
            => throw new NotSupportedException("A handler never reads pages.");

        public Task<ConfluencePageListing> GetPagesByIdAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            ConfluenceScope scope,
            IReadOnlyList<string> pageIds,
            ConfluenceRestrictionCache restrictions,
            CancellationToken cancellationToken)
            => throw new NotSupportedException("A handler never reads pages.");

        public Task<ConfluenceConnectionTestResult> TestConnectionAsync(
            string siteUrl,
            ConfluenceCredentials credentials,
            IReadOnlyList<string> spaceKeys,
            CancellationToken cancellationToken)
        {
            Calls.Add(new ConnectionTest(siteUrl, credentials, spaceKeys.ToList()));

            return Task.FromResult(Answer);
        }
    }

    private sealed record Route(string Key, string Pattern, string? Name, IReadOnlyList<string> Policies, bool PermissionRequired, bool ViewerAccess);
}
