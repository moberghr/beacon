using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Notifications;
using Beacon.Core.Helpers;
using Beacon.Core.Models;
using Beacon.Core.Models.Queries;
using Beacon.Core.Models.Recipients;
using Beacon.Core.Models.Subscriptions;
using Beacon.Core.Validators;
using Beacon.Core.Worker;
using Beacon.Core.SecurityAudit;

namespace Beacon.Core.Services;

public interface ISubscriptionService
{
    Task<BaseResponse> CreateSubscription(SubscriptionData subscriptionData, CancellationToken cancellationToken);

    [Obsolete(SubscriptionService.UpdateSubscriptionObsoleteMessage)]
    Task UpdateSubscription(SubscriptionData subscriptionData, CancellationToken cancellationToken);

    Task DeleteSubscription(int subscriptionId, CancellationToken cancellationToken);

    Task ReactivateSubscription(int subscriptionId, CancellationToken cancellationToken);

    Task AddRecipients(int subscriptionId, List<int> recipientIds, CancellationToken cancellationToken);

    Task RemoveRecipient(int subscriptionId, int recipientId, CancellationToken cancellationToken);

    Task<SubscriptionDetailsData> GetSubscriptionDetails(int subscriptionId, CancellationToken cancellationToken);
}

internal class SubscriptionService(
    IDbContextFactory<BeaconContext> contextFactory,
    IBeaconScheduler beaconScheduler,
    IAnomalyDetectionService anomalyDetectionService,
    IBeaconActorAccessor actorAccessor,
    BeaconConfiguration configuration,
    IOptions<QueryExecutionOptions> queryOptions,
    ISecurityAuditRecorder securityAudit,
    TimeProvider timeProvider,
    IOptions<SubscriptionOptions>? subscriptionOptions = null)
    : ISubscriptionService
{
    /// <summary>Why a create without a recipient list is refused (an empty list is a subscription that only creates tasks).</summary>
    internal const string RecipientListRequiredMessage =
        "The recipient list is required: send an empty list for a subscription that only creates tasks.";

    internal const string UpdateSubscriptionObsoleteMessage =
        "No route updates a subscription: change its recipients, owner or SLA through their commands, or archive it and create another; removed in 6.0.";

    public async Task<BaseResponse> CreateSubscription(SubscriptionData subscriptionData, CancellationToken cancellationToken)
    {
        EnsureTimeoutWithinTheStatementLimit(subscriptionData.TimeoutSeconds);
        EnsureMaxRowsIsPositive(subscriptionData.MaxRows);

        if (subscriptionData.Recipients == null)
        {
            throw new InvalidOperationException(RecipientListRequiredMessage);
        }

        if (subscriptionData.AnomalyConfig != null)
        {
            AnomalyDetectionService.EnsureValid(subscriptionData.AnomalyConfig);
        }

        // The owner its runs act as, and its creator: the caller, never a value from the request.
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var ownerUserId = ScheduledWorkOwner.Require(actor, configuration);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        EnsureScheduleWithinTheMinimumInterval(subscriptionData.CronExpression);

        var queryParams = await StepParametersAsync(context, subscriptionData.QueryId, cancellationToken);

        SubscriptionValidator.ValidateParameters(subscriptionData.Parameters, queryParams);

        // Validate recipients: required unless CreateTasks is enabled
        if (!subscriptionData.CreateTasks && (subscriptionData.Recipients == null || !subscriptionData.Recipients.Any()))
        {
            throw new BeaconException("At least one recipient is required when 'Create Tasks' is not enabled");
        }

        var recipients = await context.Recipients
            .Where(x => subscriptionData.Recipients.Select(y => y.RecipientId).Contains(x.Id))
            .ToListAsync(cancellationToken);
        EnsureRecipientsExist(subscriptionData.Recipients.Select(x => x.RecipientId), recipients.Count);

        var subscription = new Subscription
        {
            CronExpression = subscriptionData.CronExpression,
            QueryId = subscriptionData.QueryId,
            MaxRows = subscriptionData.MaxRows,
            MinimumRowCount = subscriptionData.MinimumRowCount,
            IncludeAttachment = subscriptionData.IncludeAttachment,
            ResultAttachmentType = subscriptionData.ResultAttachmentType,
            ShowQuery = subscriptionData.ShowQuery,
            TimeoutSeconds = subscriptionData.TimeoutSeconds,
            StoreResults = subscriptionData.StoreResults,
            CreateTasks = subscriptionData.CreateTasks,
            NotificationTrigger = subscriptionData.NotificationTrigger,
            OwnerUserId = ownerUserId,
            CreatedByUserId = actor.UserId,
            Recipients = recipients,
            Parameters = ParameterEntityFactory.CreateSubscriptionParameters(subscriptionData.Parameters)
        };

        // The anomaly settings are stored with the subscription, in its one save.
        context.Subscriptions.Add(subscription);
        if (subscriptionData.AnomalyConfig != null)
        {
            AnomalyDetectionService.StageForNewSubscription(context, subscription, subscriptionData.AnomalyConfig);
        }

        await securityAudit.SaveWithEventsAsync(
            context,
            () =>
            [
                new SecurityAuditEntry(SecurityAuditActions.SubscriptionCreated)
                    .On(SecurityAuditResources.Subscription, subscription.Id)
                    .With(new SecurityAuditDetails()
                        .Add("queryId", subscription.QueryId)
                        .Add("recipientIds", recipients.Select(x => x.Id))
                        .Add("createTasks", subscription.CreateTasks))
            ],
            cancellationToken);

        var query = await context.Queries
            .Where(x => x.Id == subscriptionData.QueryId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Query {subscriptionData.QueryId} not found.");

        await ScheduleOrArchiveAsync(context, subscription, query.Name);

        return new BaseResponse { Success = true, Message = "Subscription created successfully" };
    }

    public async Task ReactivateSubscription(int subscriptionId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var subscription = await context.Subscriptions
            .IgnoreQueryFilters()
            .Include(x => x.Parameters)
            .Include(x => x.Query)
            .Where(x => x.Id == subscriptionId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Subscription {subscriptionId} not found.");

        if (subscription.ArchivedTime == null)
        {
            throw new InvalidOperationException($"Subscription {subscriptionId} is not archived.");
        }

        if (subscription.Query.ArchivedTime != null)
        {
            throw new InvalidOperationException($"Query '{subscription.Query.Name}' is archived. Restore the query before reactivating its subscription.");
        }

        // Archiving stamps the subscription first and its parameters after it, so the parameters archived with it
        // are the ones at or after its archive time. Older archived parameters were replaced by an edit.
        var archivedTime = subscription.ArchivedTime.Value;
        subscription.Unarchive();

        foreach (var parameter in subscription.Parameters)
        {
            if (parameter.ArchivedTime >= archivedTime)
            {
                parameter.Unarchive();
            }
        }

        subscription.RecordChangeBy(await actorAccessor.GetCurrentAsync(cancellationToken), timeProvider);
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.SubscriptionReactivated).On(SecurityAuditResources.Subscription, subscriptionId),
            cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        await ScheduleOrArchiveAsync(context, subscription, subscription.Query.Name);
    }

    public async Task DeleteSubscription(int subscriptionId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var subscription = await context.Subscriptions
            .Include(x => x.Parameters)
            .Include(x => x.Query)
            .Where(x => x.Id == subscriptionId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Subscription {subscriptionId} not found.");

        subscription.Archive();

        foreach (var param in subscription.Parameters)
        {
            param.Archive();
        }

        subscription.RecordChangeBy(await actorAccessor.GetCurrentAsync(cancellationToken), timeProvider);
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.SubscriptionArchived).On(SecurityAuditResources.Subscription, subscriptionId),
            cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        // Persist the archive BEFORE unscheduling. BeaconContext and WarpDbContext can't share a transaction,
        // so commit the primary write first: if Remove then fails, the subscription is already archived (the
        // soft-delete query filter stops the recurring job from doing anything) and only a harmless orphaned
        // Warp definition remains. The reverse order could unschedule a still-active subscription when the
        // archive save fails.
        await beaconScheduler.Remove(subscription.Id, subscription.Query.Name);
    }

    // Retired: no route calls it. It keeps its two saves (the subscription, then its anomaly settings through the anomaly
    // service) until it is removed.
    [Obsolete(UpdateSubscriptionObsoleteMessage)]
    public async Task UpdateSubscription(SubscriptionData subscriptionData, CancellationToken cancellationToken)
    {
        EnsureTimeoutWithinTheStatementLimit(subscriptionData.TimeoutSeconds);
        EnsureMaxRowsIsPositive(subscriptionData.MaxRows);

        // Before the first of its two saves, so out-of-range settings leave the subscription unchanged too.
        if (subscriptionData.AnomalyConfig != null)
        {
            AnomalyDetectionService.EnsureValid(subscriptionData.AnomalyConfig);
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        SubscriptionSchedule.EnsureValid(subscriptionData.CronExpression);

        var subscription = await context.Subscriptions
            .Include(x => x.Parameters)
            .Include(x => x.Recipients)
            .Where(x => x.Id == subscriptionData.SubscriptionId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Subscription {subscriptionData.SubscriptionId} not found.");

        // The minimum interval holds for a changed schedule only: a subscription stored with a faster one stays editable.
        if (subscription.CronExpression != subscriptionData.CronExpression)
        {
            EnsureScheduleWithinTheMinimumInterval(subscriptionData.CronExpression);
        }

        // The parameters the query's steps declare, as a create reads them.
        var queryParams = await StepParametersAsync(context, subscription.QueryId, cancellationToken);

        SubscriptionValidator.ValidateParameters(subscriptionData.Parameters, queryParams);

        // Validate recipients: required unless CreateTasks is enabled
        if (!subscriptionData.CreateTasks && (subscriptionData.Recipients == null || !subscriptionData.Recipients.Any()))
        {
            throw new BeaconException("At least one recipient is required when 'Create Tasks' is not enabled");
        }

        var recipients = await context.Recipients
            .Where(x => subscriptionData.Recipients.Select(y => y.RecipientId).Contains(x.Id))
            .ToListAsync(cancellationToken);

        var shouldUpdateSchedule = subscription.CronExpression != subscriptionData.CronExpression;

        subscription.CronExpression = subscriptionData.CronExpression;
        subscription.MaxRows = subscriptionData.MaxRows;
        subscription.MinimumRowCount = subscriptionData.MinimumRowCount;
        subscription.IncludeAttachment = subscriptionData.IncludeAttachment;
        subscription.ResultAttachmentType = subscriptionData.ResultAttachmentType;
        subscription.ShowQuery = subscriptionData.ShowQuery;
        subscription.TimeoutSeconds = subscriptionData.TimeoutSeconds;
        subscription.StoreResults = subscriptionData.StoreResults;
        subscription.CreateTasks = subscriptionData.CreateTasks;
        subscription.NotificationTrigger = subscriptionData.NotificationTrigger;

        // Reconcile the loaded join collection instead of replacing it,
        // so EF only inserts/deletes the join rows that actually changed.
        var selectedRecipientIds = recipients
            .Select(x => x.Id)
            .ToList();

        var removedRecipients = subscription.Recipients
            .Where(x => !selectedRecipientIds.Contains(x.Id))
            .ToList();

        foreach (var removedRecipient in removedRecipients)
        {
            subscription.Recipients.Remove(removedRecipient);
        }

        var existingRecipientIds = subscription.Recipients
            .Select(x => x.Id)
            .ToList();

        var addedRecipients = recipients
            .Where(x => !existingRecipientIds.Contains(x.Id))
            .ToList();

        subscription.Recipients.AddRange(addedRecipients);

        foreach (var subscriptionParameter in subscription.Parameters)
        {
            subscriptionParameter.Archive();
        }

        var newParams = ParameterEntityFactory.CreateSubscriptionParameters(subscriptionData.Parameters, subscription.Id);
        subscription.RecordChangeBy(await actorAccessor.GetCurrentAsync(cancellationToken), timeProvider);
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.SubscriptionUpdated)
                .On(SecurityAuditResources.Subscription, subscription.Id)
                .With(new SecurityAuditDetails()
                    .Add("scheduleChanged", shouldUpdateSchedule)
                    .Add("addedRecipientIds", addedRecipients.Select(x => x.Id))
                    .Add("removedRecipientIds", removedRecipients.Select(x => x.Id))),
            cancellationToken);
        context.SubscriptionParameters.AddRange(newParams);

        await context.SaveChangesAsync(cancellationToken);

        // Save anomaly configuration if provided
        if (subscriptionData.AnomalyConfig != null)
        {
            subscriptionData.AnomalyConfig.SubscriptionId = subscription.Id;
            await anomalyDetectionService.SaveAnomalyConfigAsync(subscriptionData.AnomalyConfig, cancellationToken);
        }

        var query = await context.Queries
            .Where(x => x.Id == subscription.QueryId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Query {subscription.QueryId} not found.");

        if (shouldUpdateSchedule)
        {
            // Name is a display/telemetry hint only — the recurring-job identity is the subscription id (see BeaconScheduler).
            await beaconScheduler.AddOrUpdate(subscription.Id, query.Name, subscription.CronExpression);
        }
    }

    public async Task<SubscriptionDetailsData> GetSubscriptionDetails(int subscriptionId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var subscription = await context.Subscriptions
            .IgnoreQueryFilters()
            .Where(x => x.Id == subscriptionId)
            .Select(x => new SubscriptionDetailsData
            {
                SubscriptionId = x.Id,
                QueryId = x.QueryId,
                // IgnoreQueryFilters (archived subscriptions have details too) drops the recipients' soft-delete filter,
                // so it is re-applied: an archived recipient must not reappear. Destinations are never part of this read.
                Recipients = x.Recipients
                    .Where(y => y.ArchivedTime == null)
                    .Select(y =>
                        new RecipientData
                        {
                            RecipientId = y.Id,
                            Name = y.Name,
                            Description = y.Description,
                            Destination = string.Empty,
                            NotificationType = y.NotificationType
                        })
                    .ToList(),
                QueryName = x.Query.Name,
                AiActorId = x.AiActorId,
                AiActorName = x.AiActor != null ? x.AiActor.Name : null,
                CronExpression = x.CronExpression,
                MaxRows = x.MaxRows,
                MinimumRowCount = x.MinimumRowCount,
                IncludeAttachment = x.IncludeAttachment,
                ResultAttachmentType = x.ResultAttachmentType,
                ShowQuery = x.ShowQuery,
                TimeoutSeconds = x.TimeoutSeconds,
                StoreResults = x.StoreResults,
                CreateTasks = x.CreateTasks,
                NotificationTrigger = x.NotificationTrigger,
                Status = x.ArchivedTime.HasValue ? "Archived" : "Active",
                OwnerUserId = x.OwnerUserId,
                OwnerDisplayName = context.Users
                    .Where(y => y.ExternalId == x.OwnerUserId)
                    .Select(UserLabel.OfUser)
                    .FirstOrDefault(),
                // The last run was skipped for its owner (not because its query's change is not approved).
                OwnerNotAuthorized = x.QueryExecutionHistory!
                    .OrderByDescending(y => y.CreatedTime)
                    .Take(1)
                    .Where(y => y.NotificationStatus == NotificationStatus.Skipped)
                    .Any(y => y.Comment != NotificationFailureReasons.NotApproved),
                // The last run was skipped because the query's stored SQL is not its approved version.
                NotApproved = x.QueryExecutionHistory!
                    .OrderByDescending(y => y.CreatedTime)
                    .Take(1)
                    .Where(y => y.NotificationStatus == NotificationStatus.Skipped)
                    .Any(y => y.Comment == NotificationFailureReasons.NotApproved),
                Parameters = x.Parameters.Select(y => new SubscriptionParameterData()
                {
                    QueryPlaceholder = y.QueryPlaceholder,
                    Value = y.Value
                }).ToList(),
            })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Subscription {subscriptionId} not found.");

        // Load anomaly configuration if it exists
        subscription.AnomalyConfig = await anomalyDetectionService.GetAnomalyConfigAsync(subscriptionId, cancellationToken);

        return subscription;
    }

    public async Task RemoveRecipient(int subscriptionId, int recipientId, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var subscription = await context.Subscriptions
            .Where(x => x.Id == subscriptionId)
            .Include(x => x.Recipients)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Subscription {subscriptionId} not found.");

        if (subscription.Recipients.All(x => x.Id != recipientId))
        {
            return;
        }

        subscription.Recipients = subscription.Recipients.Where(x => x.Id != recipientId).ToList();
        subscription.RecordChangeBy(await actorAccessor.GetCurrentAsync(cancellationToken), timeProvider);
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.SubscriptionRecipientRemoved)
                .On(SecurityAuditResources.Subscription, subscriptionId)
                .With(new SecurityAuditDetails().Add("recipientId", recipientId)),
            cancellationToken);

        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task AddRecipients(int subscriptionId, List<int> recipientIds, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var subscription = await context.Subscriptions
            .Where(x => x.Id == subscriptionId)
            .Include(x => x.Recipients)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Subscription {subscriptionId} not found.");

        recipientIds = recipientIds.Except(subscription.Recipients.Select(x => x.Id)).ToList();

        var recipients = await context.Recipients
            .Where(x => recipientIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
        EnsureRecipientsExist(recipientIds.Select(x => (int?)x), recipients.Count);
        if (recipients.Count == 0)
        {
            return;
        }

        subscription.Recipients.AddRange(recipients);
        subscription.RecordChangeBy(await actorAccessor.GetCurrentAsync(cancellationToken), timeProvider);
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.SubscriptionRecipientsAdded)
                .On(SecurityAuditResources.Subscription, subscriptionId)
                .With(new SecurityAuditDetails().Add("recipientIds", recipients.Select(x => x.Id))),
            cancellationToken);

        await context.SaveChangesAsync(cancellationToken);
    }

    // BeaconContext and the host scheduler's store can't share a transaction, so the subscription is saved first.
    // When scheduling then fails, archive it again so the caller's error doesn't leave behind an active-looking
    // subscription that never runs. CancellationToken.None: the compensation must finish even if the request aborts.
    private async Task ScheduleOrArchiveAsync(BeaconContext context, Subscription subscription, string queryName)
    {
        try
        {
            // Name is a display/telemetry hint only — the recurring-job identity is the subscription id (see BeaconScheduler).
            await beaconScheduler.AddOrUpdate(subscription.Id, queryName, subscription.CronExpression);
        }
        catch
        {
            subscription.Archive();

            foreach (var parameter in subscription.Parameters)
            {
                if (parameter.ArchivedTime == null)
                {
                    parameter.Archive();
                }
            }

            await context.SaveChangesAsync(CancellationToken.None);

            throw;
        }
    }

    // The parameters the query's steps declare: a subscription binds each of them once.
    private static Task<List<QueryParameterData>> StepParametersAsync(BeaconContext context, int queryId, CancellationToken cancellationToken)
    {
        return context.QuerySteps
            .Where(x => x.QueryId == queryId)
            .SelectMany(x => x.Parameters)
            .Select(x =>
                new QueryParameterData
                {
                    Description = x.Description,
                    Placeholder = x.Placeholder,
                    Name = x.Name,
                    Type = x.Type
                })
            .ToListAsync(cancellationToken);
    }

    // A recipient id that names no live recipient is refused, never dropped: the subscription would deliver to fewer people
    // than its creator chose. The message gives the count only.
    private static void EnsureRecipientsExist(IEnumerable<int?> requested, int found)
    {
        var requestedCount = requested
            .Distinct()
            .Count();
        if (found < requestedCount)
        {
            throw new InvalidOperationException($"{requestedCount - found} of the {requestedCount} recipients do not exist: choose the recipients again.");
        }
    }

    // A schedule that fires more often than Beacon:Subscriptions:MinIntervalMinutes is refused on create and when an update
    // changes it. A subscription stored before keeps its schedule, through edits of anything else and a reactivation.
    private void EnsureScheduleWithinTheMinimumInterval(string cronExpression)
    {
        var minIntervalMinutes = (subscriptionOptions?.Value ?? new SubscriptionOptions()).MinIntervalMinutes;
        SubscriptionSchedule.EnsureAllowed(cronExpression, minIntervalMinutes, timeProvider.GetUtcNow().UtcDateTime);
    }

    private static void EnsureMaxRowsIsPositive(int? maxRows)
    {
        if (maxRows < 1)
        {
            throw new InvalidOperationException("The maximum number of rows must be at least 1, or left empty for the default.");
        }
    }

    // Every statement of a run stops at Beacon:Query:StatementTimeoutSeconds; a subscription's own timeout may only be
    // shorter, so a longer one is refused rather than silently cut to the limit.
    private void EnsureTimeoutWithinTheStatementLimit(int? timeoutSeconds)
    {
        var limit = queryOptions.Value.StatementTimeoutSeconds;
        if (timeoutSeconds > limit)
        {
            throw new InvalidOperationException(
                $"The timeout may be at most {limit} seconds: every statement stops at {QueryExecutionOptions.SectionName}:{nameof(QueryExecutionOptions.StatementTimeoutSeconds)} ({limit} seconds in this deployment).");
        }
    }
}