using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Helpers;
using Beacon.Core.Models.DataQuality;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;

namespace Beacon.Core.Handlers.DataQuality.GetDataContracts;

internal sealed class GetDataContractsHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess) : IRequestHandler<GetDataContractsQuery, PagedList<DataContractData>>
{
    public async Task<PagedList<DataContractData>> HandleAsync(GetDataContractsQuery request, CancellationToken cancellationToken)
    {
        var readable = (await projectAccess.GetScopeAsync(cancellationToken)).For(ProjectAction.Read);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var query = context.DataContracts
            .WhereSourceAccessible(context, readable, x => x.DataSourceId);

        if (request.DataSourceId.HasValue)
            query = query.Where(c => c.DataSourceId == request.DataSourceId.Value);

        return await query
            .Select(c => new DataContractData
            {
                Id = c.Id,
                DataSourceId = c.DataSourceId,
                DataSourceName = c.DataSource.Name,
                SchemaName = c.SchemaName,
                TableName = c.TableName,
                Name = c.Name,
                Description = c.Description,
                CronExpression = c.CronExpression,
                IsEnabled = c.IsEnabled,
                HasOwner = c.OwnerUserId != null,
                OwnerDisplayName = context.Users
                    .Where(x => x.ExternalId == c.OwnerUserId)
                    .Select(UserLabel.OfUser)
                    .FirstOrDefault(),
                OwnerNotAuthorized = c.OwnerNotAuthorizedSince != null,
                AlertOnFailure = c.AlertOnFailure,
                FailureThresholdScore = c.FailureThresholdScore,
                CreatedTime = c.CreatedTime,
                LatestScore = context.DataQualityScores
                    .Where(s => s.DataSourceId == c.DataSourceId &&
                                s.SchemaName == c.SchemaName &&
                                s.TableName == c.TableName)
                    .Select(s => (double?)s.Score)
                    .FirstOrDefault()
            })
            .ToPagedListAsync(request, cancellationToken, defaultSort: "-createdTime");
    }
}

/// <summary>Newest first unless <c>sort</c> says otherwise; optionally one data source.</summary>
public record GetDataContractsQuery : ListRequest, IRequest<PagedList<DataContractData>>, IProjectFilteredRequest
{
    [ProjectScopeExempt("filter only: the list is scope-filtered")]
    public int? DataSourceId { get; init; }
}
