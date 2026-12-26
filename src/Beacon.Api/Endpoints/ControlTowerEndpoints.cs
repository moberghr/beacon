using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.ControlTower;
using Beacon.Core.Models.ControlTower;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Mvc;

namespace Beacon.Api.Endpoints;

internal static class ControlTowerEndpoints
{
    public static RouteGroupBuilder MapControlTowerEndpoints(this RouteGroupBuilder group)
    {
        var ct = group.MapGroup("/control-tower").WithTags("ControlTower");

        ct.MapGet("/statistics", (
                [FromQuery] int? dataSourceId,
                [FromQuery] int? folderId,
                [FromQuery] HealthStatus? healthStatus,
                [FromQuery] bool? hasUnresolvedTasks,
                [FromQuery] string? searchKeyword,
                [FromQuery] int? timeRangeDays,
                IMediator m,
                CancellationToken cancellationToken) =>
                m.Send(
                    new GetControlTowerStatisticsQuery(
                        dataSourceId, folderId, healthStatus, hasUnresolvedTasks, searchKeyword,
                        timeRangeDays ?? 30),
                    cancellationToken))
            .WithName("GetControlTowerStatistics");

        ct.MapGet("/health", ([AsParameters] GetControlTowerHealthQuery query, IMediator m, CancellationToken cancellationToken) =>
                m.Send(query, cancellationToken))
            .WithName("GetControlTowerHealth");

        ct.MapGet("/subscriptions/{id:int}/detail", (
                int id,
                [FromQuery] int? timeRangeDays,
                IMediator m,
                CancellationToken cancellationToken) =>
                m.Send(new GetControlTowerSubscriptionDetailQuery(id, timeRangeDays ?? 30), cancellationToken))
            .WithName("GetControlTowerSubscriptionDetail");

        return group;
    }
}
