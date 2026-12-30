using Beacon.Core.Authorization;
using Beacon.Core.Notifications;
using Beacon.Core.Services;
using Warp.Core.Handlers;

namespace Beacon.Core.Handlers.Subscriptions;

internal sealed class GetSubscriptionAnomalyChartHandler(
    IAnomalyDetectionService anomalyDetectionService,
    IProjectAccessEvaluator projectAccess)
    : IRequestHandler<GetSubscriptionAnomalyChartQuery, GetSubscriptionAnomalyChartResult>
{
    public async Task<GetSubscriptionAnomalyChartResult> HandleAsync(GetSubscriptionAnomalyChartQuery request, CancellationToken cancellationToken)
    {
        // The chart's points are the stored runs the caller may read (StoredRunAccess).
        var data = await anomalyDetectionService.GetAnomalyChartDataAsync(
            request.SubscriptionId,
            request.Days,
            await StoredRunAccess.ScopeOfAsync(projectAccess, cancellationToken),
            cancellationToken);

        if (data is null || !data.HasAnomalyDetection)
        {
            return new GetSubscriptionAnomalyChartResult(
                false,
                Array.Empty<AnomalyChartPointDto>(),
                null,
                null,
                null);
        }

        var points = data.DataPoints
            .OrderBy(x => x.DateTime)
            .Select(x =>
                new AnomalyChartPointDto(
                    x.DateTime,
                    x.ResultCount,
                    x.IsAnomaly,
                    x.NotificationSent,
                    x.AnomalySeverity,
                    x.QueryExecutionHistoryId))
            .ToArray();

        return new GetSubscriptionAnomalyChartResult(
            true,
            points,
            data.BaselineMean,
            data.UpperThreshold,
            data.LowerThreshold);
    }
}

public record GetSubscriptionAnomalyChartQuery(int SubscriptionId, int Days = 30)
    : IRequest<GetSubscriptionAnomalyChartResult>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.Subscription(SubscriptionId), ProjectAction.Read)
    ];
}

public record GetSubscriptionAnomalyChartResult(
    bool HasAnomalyDetection,
    IReadOnlyList<AnomalyChartPointDto> Points,
    decimal? BaselineMean,
    decimal? UpperThreshold,
    decimal? LowerThreshold);

public record AnomalyChartPointDto(
    DateTime DateTime,
    decimal ResultCount,
    bool IsAnomaly,
    bool NotificationSent,
    string? AnomalySeverity,
    int? QueryExecutionHistoryId);
