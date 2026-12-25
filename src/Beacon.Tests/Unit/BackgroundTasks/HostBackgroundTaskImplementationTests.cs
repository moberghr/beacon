using Beacon.Core.BackgroundTasks;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.SecurityAudit;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.BackgroundTasks;

/// <summary>
/// The background-task interfaces are public and registered with <c>TryAdd</c>, so a host may have its own implementations.
/// The ones here have the members the interfaces had before uploads: this file stops compiling when a member without a
/// default is added. What such an implementation cannot do is refused, never done halfway.
/// </summary>
[TestFixture]
public class HostBackgroundTaskImplementationTests
{
    [Test]
    public async Task AServiceThatCannotBind_StartsNothingForAKindThatNeedsIt()
    {
        var service = new HostService();
        IBackgroundTaskService tasks = service;

        var start = () => tasks.StartAsync(BackgroundTaskKind.DocumentUpload, 3, null, null, (_, _, _) => Task.CompletedTask, CancellationToken.None);

        await start.Should().ThrowAsync<NotSupportedException>();
        service.Started.Should().Be(0);
        (await tasks.StartAsync(BackgroundTaskKind.DocumentUpload, 3, null, null, null, CancellationToken.None))!.TaskId.Should().Be(1);
    }

    [Test]
    public async Task AHeartbeatThatCannotJoinTheTransaction_SaysTheTaskNoLongerRuns()
    {
        IBackgroundTaskHeartbeat heartbeat = new HostHeartbeat();
        await using var context = NpgsqlTestContext.Create();

        (await heartbeat.BeatAsync(1, CancellationToken.None)).Should().BeTrue();
        (await heartbeat.BeatAsync(context, 1, CancellationToken.None)).Should().BeFalse();
    }

    private sealed class HostHeartbeat : IBackgroundTaskHeartbeat
    {
        public Task<bool> BeatAsync(int taskId, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class HostExecutor : IBackgroundTaskExecutor
    {
        public BackgroundTaskKind Kind => BackgroundTaskKind.MetadataRefresh;

        public TimeSpan AbandonAfter => TimeSpan.FromMinutes(1);

        public Task<BackgroundTaskOutcome> ExecuteAsync(BackgroundTaskContext task, CancellationToken cancellationToken) => Task.FromResult(new BackgroundTaskOutcome());
    }

    private sealed class HostService : IBackgroundTaskService
    {
        public int Started { get; private set; }

        public Task<BackgroundTaskTicket?> StartAsync(BackgroundTaskKind kind, int subjectId, Func<int, SecurityAuditEntry>? auditEvent, CancellationToken cancellationToken)
            => StartAsync(kind, subjectId, auditEvent, null, cancellationToken);

        public Task<BackgroundTaskTicket?> StartAsync(BackgroundTaskKind kind, int subjectId, Func<int, SecurityAuditEntry>? auditEvent, BackgroundTaskGrant? grant, CancellationToken cancellationToken)
            => Task.FromResult<BackgroundTaskTicket?>(new BackgroundTaskTicket(++Started, null, BackgroundTaskState.Queued));

        public Task ExecuteAsync(int taskId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<BackgroundTaskStatus?> GetStatusAsync(BackgroundTaskKind kind, int subjectId, int taskId, CancellationToken cancellationToken)
            => Task.FromResult<BackgroundTaskStatus?>(null);

        public Task<bool> IsActiveAsync(BackgroundTaskKind kind, int subjectId, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
