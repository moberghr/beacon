using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.SampleProject.Warp.Jobs;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The nightly knowledge-source sync: while the deployment lock is off it reads and starts nothing; otherwise it starts one
/// background sync task per live source (archived and disabled ones, and those of an archived project, left out), each in a
/// scope that runs as the source's creator, so the task records the creator as its requester and its job runs as them. A
/// source with nobody to run as is skipped and on record, never started (a task without a requester would run as the
/// system); one source's failure does not stop the others. The task's own re-check of the creator's access is covered by
/// <see cref="KnowledgeSourceSyncServiceTests"/>.
/// </summary>
[TestFixture]
public class KnowledgeSourceJobTests
{
    private const int ProjectId = 4;
    private const int OtherProjectId = 8;
    private const int CuratorId = 3;
    private const int EditorId = 6;

    private ProjectAccessWorld _world = null!;
    private List<ProjectKnowledgeSource> _sources = null!;
    private TaskStarts _starts = null!;
    private KnowledgeSourceOptions _options = null!;
    private LogRecorder _logs = null!;
    private ServiceProvider _provider = null!;

    [SetUp]
    public void SetUp()
    {
        _world = new ProjectAccessWorld();
        _world.Project(ProjectId, requiresMembership: true);
        _world.Project(OtherProjectId, requiresMembership: true);
        _world.FunctionalUser(CuratorId, "ext-curator", RoleService.RoleLevels.Editor, BeaconPermissions.DataSourceAdmin);
        _world.FunctionalUser(EditorId, "ext-editor", RoleService.RoleLevels.Editor, BeaconPermissions.DataSourceAdmin);
        _sources = [];
        _world.Serve(_sources);
        _world.Serve(new List<ProjectDocumentUpload>());
        _starts = new TaskStarts();
        _options = new KnowledgeSourceOptions { Enabled = true };
        _logs = new LogRecorder();

        var services = new ServiceCollection();
        _world.Register(services);
        services.AddScoped<IBackgroundTaskService>(x => new RecordingTaskService(
            _starts,
            x.GetRequiredService<IBeaconActorAccessor>(),
            x.GetRequiredService<ISecurityAuditRecorder>()));
        _provider = services.BuildServiceProvider();
    }

    [TearDown]
    public async Task TearDown()
    {
        _logs.Dispose();
        await _provider.DisposeAsync();
    }

    [Test]
    public async Task LockOff_TheJobStartsNothing_AndOnlyDeletesLeftUploads()
    {
        _options.Enabled = false;
        _sources.Add(Source(1, ProjectId, "ext-curator"));
        var capture = new SqlCapture().ThenRowsAffected(1);
        var handler = new SyncKnowledgeSourcesJobHandler(Service(capture.Factory()));

        await handler.HandleAsync(new SyncKnowledgeSourcesJob(), CancellationToken.None);

        _starts.Calls.Should().BeEmpty();
        _world.Audit.Events.Should().BeEmpty();
        capture.Commands.Should().ContainSingle().Which.Should().StartWith("DELETE").And.Contain("project_document_uploads").And.Contain("created_time <");
        capture.CommandParameters[0].Values.OfType<DateTime>().Should().ContainSingle()
            .Which.Should().BeCloseTo(DateTime.UtcNow - KnowledgeSourceScheduledSync.UploadKeptFor, TimeSpan.FromMinutes(1));
    }

    [Test]
    public async Task EachLiveSource_IsStartedOnce_AsItsCreator_AndTheStartIsOnRecord()
    {
        _sources.Add(Source(2, OtherProjectId, "ext-editor"));
        _sources.Add(Source(1, ProjectId, "ext-curator"));

        var result = await Service().RunAsync(CancellationToken.None);

        result.Should().Be(new KnowledgeSourceScheduledSyncResult(2, 0, 0, 0));
        _starts.Calls.Should().Equal(
            new TaskStart(BackgroundTaskKind.KnowledgeSourceSync, 1, CuratorId, BeaconPrincipalKind.Owner, true, null),
            new TaskStart(BackgroundTaskKind.KnowledgeSourceSync, 2, EditorId, BeaconPrincipalKind.Owner, true, null));
        var requested = _world.Audit.Of(SecurityAuditActions.KnowledgeSourceSyncRequested);
        requested.Should().HaveCount(2);
        var first = requested[0];
        first.ResourceId.Should().Be("1");
        first.ProjectId.Should().Be(ProjectId);
        first.ActorKind.Should().Be(SecurityAuditActorKinds.System, "the system starts it, for the creator");
        first.ActorUserId.Should().Be(CuratorId);
        first.DetailsJson.Should().Contain("\"taskId\":101");
        first.DetailsJson.Should().Contain("\"trigger\":\"scheduled\"");
        SecurityAuditTestKit.AssertNoPii(first, "ext-curator");
        requested[1].ActorUserId.Should().Be(EditorId);
    }

    [TestCase(true, false, 1)]
    [TestCase(false, true, 2)]
    public async Task OnlySourcesWhoseOwnLockIsOn_AreStarted(bool confluence, bool website, int started)
    {
        _options.Enabled = confluence;
        _options.Website.Enabled = website;
        _sources.Add(Source(1, ProjectId, "ext-curator"));
        var site = Source(2, ProjectId, "ext-curator");
        site.Type = KnowledgeSourceType.Website;
        _sources.Add(site);

        await Service().RunAsync(CancellationToken.None);

        _starts.Calls.Select(x => x.SubjectId).Should().Equal(started);
    }

    [Test]
    public async Task DisabledSources_AreLeftOut()
    {
        _sources.Add(Source(1, ProjectId, "ext-curator"));
        _sources.Add(Source(2, ProjectId, "ext-curator", disabled: true));
        _sources.Add(Source(3, OtherProjectId, "ext-editor"));

        var result = await Service().RunAsync(CancellationToken.None);

        result.Should().Be(new KnowledgeSourceScheduledSyncResult(2, 0, 0, 0));
        _starts.Calls.Select(x => x.SubjectId).Should().Equal(1, 3);
    }

    [Test]
    public async Task PushSources_AreNeverSynced()
    {
        _sources.Add(Source(1, ProjectId, "ext-curator"));
        _sources.Add(new ProjectKnowledgeSource
        {
            Id = 2,
            ProjectId = ProjectId,
            Type = KnowledgeSourceType.Push,
            Name = "CRM",
            PushKey = "crm",
            CreatedByUserId = "ext-curator"
        });

        var result = await Service().RunAsync(CancellationToken.None);

        result.Should().Be(new KnowledgeSourceScheduledSyncResult(1, 0, 0, 0));
        _starts.Calls.Select(x => x.SubjectId).Should().Equal(1);
    }

    // The world's sets apply no global query filter, so the archived rules (the source's and its project's, both global
    // filters) are checked on the SQL each provider sends.
    [TestCase(false)]
    [TestCase(true)]
    public async Task LiveSourceQuery_Translates(bool sqlServer)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).ThenRowsAffected(0).ThenNoRows();

        var result = await Service(capture.Factory()).RunAsync(CancellationToken.None);

        result.Should().Be(KnowledgeSourceScheduledSyncResult.None);
        var sql = capture.Commands.Should().HaveCount(2, "the left uploads are deleted first").And.Subject.Last();
        var (sourceArchived, sourceDisabled, projectArchived) = sqlServer
            ? ("[p].[ArchivedTime] IS NULL", "[p].[DisabledTime] IS NULL", "[p0].[ArchivedTime] IS NULL")
            : ("p.archived_time IS NULL", "p.disabled_time IS NULL", "p0.archived_time IS NULL");
        sql.Should().Contain(sourceArchived, "an archived source is left out");
        sql.Should().Contain(sourceDisabled, "a disabled source is left out");
        sql.Should().Contain("EXISTS");
        sql.Should().Contain(projectArchived, "a source of an archived project is left out");
        sql.Should().NotContain("FALSE").And.NotContain("0 = 1", "the query must be able to return a source");
        sql.Should().Contain(sqlServer ? "ORDER BY [p].[Id]" : "ORDER BY p.id");
    }

    [Test]
    public async Task ASourceWithNobodyToRunAs_IsSkippedAndOnRecord_NeverStarted()
    {
        _sources.Add(Source(1, ProjectId, null));
        _sources.Add(Source(2, ProjectId, "ext-gone"));
        _sources.Add(Source(3, ProjectId, "ext-curator"));

        var result = await Service().RunAsync(CancellationToken.None);

        result.Should().Be(new KnowledgeSourceScheduledSyncResult(1, 0, 2, 0));
        _starts.Calls.Select(x => x.SubjectId).Should().Equal(3);
        var skipped = _world.Audit.Of(SecurityAuditActions.KnowledgeSourceSyncSkipped);
        skipped.Select(x => x.ResourceId).Should().Equal("1", "2");
        foreach (var auditEvent in skipped)
        {
            auditEvent.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
            auditEvent.ProjectId.Should().Be(ProjectId);
            auditEvent.ActorKind.Should().Be(SecurityAuditActorKinds.System);
            auditEvent.ActorUserId.Should().BeNull();
            auditEvent.DetailsJson.Should().Contain("\"reason\":\"forbidden\"");
            SecurityAuditTestKit.AssertNoPii(auditEvent, "ext-gone");
        }

        _logs.Contains("ext-gone").Should().BeFalse("a log names the source by id, never its creator");
    }

    [Test]
    public async Task ADisabledCreator_IsStillTheRequester_SoTheTasksOwnRecheckSkipsIt()
    {
        _world.Users.Single(x => x.Id == CuratorId).IsEnabled = false;
        _sources.Add(Source(1, ProjectId, "ext-curator"));

        var result = await Service().RunAsync(CancellationToken.None);

        result.Should().Be(new KnowledgeSourceScheduledSyncResult(1, 0, 0, 0));
        var start = _starts.Calls.Single();
        start.RequesterUserId.Should().Be(CuratorId, "the task runs as that user and refuses it, never as the system");
        start.RequesterActive.Should().BeFalse();
    }

    [Test]
    public async Task OneSourceFailing_DoesNotStopTheOthers()
    {
        _sources.Add(Source(1, ProjectId, "ext-curator"));
        _sources.Add(Source(2, ProjectId, "ext-curator"));
        _sources.Add(Source(3, OtherProjectId, "ext-editor"));
        _starts.FailFor.Add(1);
        _starts.AlreadyRunning.Add(2);

        var result = await Service().RunAsync(CancellationToken.None);

        result.Should().Be(new KnowledgeSourceScheduledSyncResult(1, 1, 0, 1));
        _starts.Calls.Select(x => x.SubjectId).Should().Equal(1, 2, 3);
        var failure = _logs.Entries.Single(x => x.Message.Contains("could not be started", StringComparison.Ordinal));
        failure.Message.Should().Contain("knowledge source 1");
        failure.Message.Should().Contain(nameof(InvalidOperationException));
        failure.Exception.Should().BeNull();
        _logs.Contains("site-host.example").Should().BeFalse("a failure is logged by its code, never its message");
    }

    [Test]
    public async Task TheJobsCancellation_EndsTheRun()
    {
        _sources.Add(Source(1, ProjectId, "ext-curator"));
        _sources.Add(Source(2, ProjectId, "ext-curator"));
        using var cancellation = new CancellationTokenSource();
        _starts.OnStart = cancellation.Cancel;

        var run = () => Service().RunAsync(cancellation.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        _starts.Calls.Select(x => x.SubjectId).Should().Equal(1);
    }

    private static ProjectKnowledgeSource Source(int id, int projectId, string? createdBy, bool disabled = false)
        => new()
        {
            Id = id,
            ProjectId = projectId,
            Type = KnowledgeSourceType.Confluence,
            Name = $"Wiki {id}",
            BaseUrl = "https://acme.atlassian.net",
            SpaceKeys = "ENG",
            EncryptedCredentials = "encrypted",
            CreatedByUserId = createdBy,
            DisabledTime = disabled ? DateTime.UtcNow : null
        };

    private KnowledgeSourceScheduledSync Service()
        => Service(_world.Factory());

    private KnowledgeSourceScheduledSync Service(IDbContextFactory<BeaconContext> factory)
        => new(
            factory,
            _provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(_options),
            _logs.For<KnowledgeSourceScheduledSync>());

    private sealed record TaskStart(
        BackgroundTaskKind Kind,
        int SubjectId,
        int? RequesterUserId,
        BeaconPrincipalKind RequesterKind,
        bool RequesterActive,
        BackgroundTaskGrant? Grant);

    private sealed class TaskStarts
    {
        public List<TaskStart> Calls { get; } = [];

        public HashSet<int> FailFor { get; } = [];

        public HashSet<int> AlreadyRunning { get; } = [];

        public Action? OnStart { get; set; }
    }

    /// <summary>
    /// The task service as a start sees it: the requester the real one records is the scope's caller
    /// (<see cref="IBeaconActorAccessor"/>), and its start event is saved with the task, by that caller.
    /// </summary>
    private sealed class RecordingTaskService(TaskStarts starts, IBeaconActorAccessor actors, ISecurityAuditRecorder audit)
        : IBackgroundTaskService
    {
        public Task<BackgroundTaskTicket?> StartAsync(
            BackgroundTaskKind kind,
            int subjectId,
            Func<int, SecurityAuditEntry>? auditEvent,
            CancellationToken cancellationToken)
            => StartAsync(kind, subjectId, auditEvent, null, cancellationToken);

        public Task<BackgroundTaskTicket?> StartAsync(
            BackgroundTaskKind kind,
            int subjectId,
            Func<int, SecurityAuditEntry>? auditEvent,
            BackgroundTaskGrant? grant,
            CancellationToken cancellationToken)
            => StartAsync(kind, subjectId, auditEvent, grant, null, cancellationToken);

        public async Task<BackgroundTaskTicket?> StartAsync(
            BackgroundTaskKind kind,
            int subjectId,
            Func<int, SecurityAuditEntry>? auditEvent,
            BackgroundTaskGrant? grant,
            Func<BeaconContext, int, CancellationToken, Task>? bind,
            CancellationToken cancellationToken)
        {
            var requester = await actors.GetCurrentAsync(cancellationToken);
            starts.Calls.Add(new TaskStart(kind, subjectId, requester.BeaconUserId, requester.Kind, requester.IsActiveUser, grant));
            starts.OnStart?.Invoke();
            if (starts.FailFor.Contains(subjectId))
            {
                throw new InvalidOperationException("connection to site-host.example failed");
            }

            if (starts.AlreadyRunning.Contains(subjectId))
            {
                return null;
            }

            var taskId = 100 + subjectId;
            if (auditEvent != null)
            {
                await audit.RecordAsync(auditEvent(taskId), cancellationToken);
            }

            return new BackgroundTaskTicket(taskId, $"job-{taskId}", BackgroundTaskState.Queued);
        }

        public Task ExecuteAsync(int taskId, CancellationToken cancellationToken)
            => throw new NotSupportedException("The scheduled run only starts tasks.");

        public Task<BackgroundTaskStatus?> GetStatusAsync(BackgroundTaskKind kind, int subjectId, int taskId, CancellationToken cancellationToken)
            => throw new NotSupportedException("The scheduled run only starts tasks.");

        public Task<bool> IsActiveAsync(BackgroundTaskKind kind, int subjectId, CancellationToken cancellationToken)
            => throw new NotSupportedException("The scheduled run only starts tasks.");
    }
}
