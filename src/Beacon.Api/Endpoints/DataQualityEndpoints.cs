using Beacon.Api.Authentication;
using Beacon.Core.Authorization;
using Beacon.Core.Handlers.DataQuality.CreateDataContract;
using Beacon.Core.Handlers.DataQuality.DeleteDataContract;
using Beacon.Core.Handlers.DataQuality.EvaluateDataContract;
using Beacon.Core.Handlers.DataQuality.GetDataContractDetail;
using Beacon.Core.Handlers.DataQuality.GetDataContracts;
using Beacon.Core.Handlers.DataQuality.GetDataQualityOverview;
using Beacon.Core.Handlers.DataQuality.GetEvaluationHistory;
using Beacon.Core.Handlers.DataQuality.SetDataContractOwner;
using Beacon.Core.Handlers.DataQuality.UpdateDataContract;
using Beacon.Core.Models.DataQuality;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Mvc;

namespace Beacon.Api.Endpoints;

internal static class DataQualityEndpoints
{
    public static RouteGroupBuilder MapDataQualityEndpoints(this RouteGroupBuilder group)
    {
        var quality = group.MapGroup("/data-quality").WithTags("DataQuality");

        quality.MapGet("/overview", ([FromQuery] int? dataSourceId, IMediator m, CancellationToken ct) =>
                m.Send(new GetDataQualityOverviewQuery(dataSourceId), ct))
            .WithName("GetDataQualityOverview")
            .AsDeprecatedUnpagedList("GET /data-quality/overview/paged");

        // Paged form of the overview above (deprecated: all sources up to a 10,000 safety cap): one card per data source.
        quality.MapGet("/overview/paged", ([AsParameters] ListDataQualityOverviewQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("ListDataQualityOverview");

        quality.MapGet("/contracts", ([AsParameters] GetDataContractsQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("GetDataContracts");

        quality.MapGet("/contracts/{id:int}", (int id, IMediator m, CancellationToken ct) =>
                m.Send(new GetDataContractDetailQuery(id), ct))
            .WithName("GetDataContractDetail");

        // Create, update, delete and evaluate need the Execute scope (§1.4): an enabled contract schedules rule SQL,
        // evaluate runs it. A contract with a Custom SQL rule is further restricted to Admins by the handlers.
        quality.MapPost("/contracts", (CreateDataContractCommand cmd, IMediator m, CancellationToken ct) =>
                m.Send(cmd, ct))
            .WithName("CreateDataContract")
            .RequireAuthorization(BeaconApiEndpoints.ExecuteScopePolicyName);

        quality.MapPut("/contracts/{id:int}", async (int id, UpdateDataContractBody body, IMediator m, CancellationToken ct) =>
        {
            // OwnerUserId intentionally not accepted from the request body — ownership
            // transfer goes through the Admin-only owner route below, not the generic update
            // path. See spec 2026-06-01-pr11-merge-fixes (§9.8 / impersonation guard).
            await m.Send(new UpdateDataContractCommand(
                id, body.DataSourceId, body.SchemaName, body.TableName, body.Name,
                body.Description, body.CronExpression, body.IsEnabled,
                body.AlertOnFailure, body.FailureThresholdScore, body.Rules, body.RecipientIds), ct);
            return TypedResults.NoContent();
        }).WithName("UpdateDataContract").RequireAuthorization(BeaconApiEndpoints.ExecuteScopePolicyName);

        quality.MapDelete("/contracts/{id:int}", async (int id, IMediator m, CancellationToken ct) =>
        {
            await m.Send(new DeleteDataContractCommand(id), ct);
            return TypedResults.NoContent();
        }).WithName("DeleteDataContract").RequireAuthorization(BeaconApiEndpoints.ExecuteScopePolicyName);

        // Making a user the owner of a contract (for instance one created before owners were recorded) is a UserAdmin's.
        quality.MapPut("/contracts/{id:int}/owner", async (int id, SetDataContractOwnerBody body, IMediator m, CancellationToken ct) =>
        {
            await m.Send(new SetDataContractOwnerCommand(id, body.UserId), ct);
            return TypedResults.NoContent();
        }).WithName("SetDataContractOwner").RequireBeaconPermission(BeaconPermissions.UserAdminPolicy);

        quality.MapGet("/contracts/{id:int}/evaluations", (int id, [FromQuery] int? take, IMediator m, CancellationToken ct) =>
                m.Send(new GetEvaluationHistoryQuery(id, take), ct))
            .WithName("GetEvaluationHistory");

        quality.MapPost("/contracts/{id:int}/evaluate", (int id, IMediator m, CancellationToken ct) =>
                m.Send(new EvaluateDataContractCommand(id), ct))
            .WithName("EvaluateDataContract")
            .RequireAuthorization(BeaconApiEndpoints.ExecuteScopePolicyName);

        return group;
    }
}

internal sealed record UpdateDataContractBody(
    int DataSourceId,
    string SchemaName,
    string TableName,
    string Name,
    string? Description,
    string CronExpression,
    bool IsEnabled,
    bool AlertOnFailure,
    int FailureThresholdScore,
    List<DataContractRuleData> Rules,
    List<int>? RecipientIds);

internal sealed record SetDataContractOwnerBody(int UserId);
