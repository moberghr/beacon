using Beacon.Core.Data;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.ChangeApprovals;
using Beacon.Core.Data.Enums;
using Beacon.Core.Services.Providers;

namespace Beacon.Core.Handlers.DataSources;

internal sealed class GetDataSourceHandler(
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    IDataSourceProviderFactory providers,
    DataSourceTransportStatus transportStatus,
    IBeaconPermissionAccessor permissionAccessor,
    IBeaconActorAccessor actorAccessor,
    BeaconConfiguration configuration)
    : IRequestHandler<GetDataSourceQuery, DataSourceEntry?>
{
    public async Task<DataSourceEntry?> HandleAsync(GetDataSourceQuery request, CancellationToken cancellationToken)
    {
        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        var readable = scope.For(ProjectAction.Read);
        var shownProject = DataSourceProjects.Shown(readable);
        var otherProject = DataSourceProjects.Other(readable);
        var countsMigrationJobs = scope.IsUnrestricted;
        var visibleRequest = await DataSourceProjects.VisibleApprovalAsync(configuration, permissionAccessor, actorAccessor, cancellationToken);
        var coversConnections = configuration.ApprovalWorkflow.Covers(ChangeApprovalKind.DataSourceConnection);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var readableStep = DataSourceProjects.ReadableStep(context, readable);

        var entry = await context.DataSources
            .Where(x => x.Id == request.Id)
            .Select(x =>
                new DataSourceEntry
                {
                    Id = x.Id,
                    Name = x.Name,
                    DataSourceType = x.DataSourceType.ToString(),
                    DatabaseEngineType = x.DatabaseEngineType.HasValue ? x.DatabaseEngineType.Value.ToString() : null,
                    QueryCount = x.QuerySteps
                        .AsQueryable()
                        .Where(y => y.Query.ArchivedTime == null)
                        .Where(readableStep)
                        .Select(y => y.QueryId)
                        .Distinct()
                        .Count(),
                    MigrationJobsCount = countsMigrationJobs
                        ? context.MigrationJobs
                            .Where(y => y.DataSourceId == x.Id || y.DestinationDataSourceId == x.Id)
                            .Count()
                        : 0,
                    MetadataLoadingEnabled = x.MetadataLoadingEnabled,
                    OpenWhenUnlinked = x.OpenWhenUnlinked,
                    AllowMigrationWrites = x.AllowMigrationWrites,
                    DisabledTime = x.DisabledTime,
                    EditSettings = new DataSourceEditSettings
                    {
                        HostManaged = x.HostManagedKey != null,
                        MetadataMaxTables = x.MetadataMaxTables,
                        MetadataMaxColumnsPerTable = x.MetadataMaxColumnsPerTable,
                        MetadataLoadTableNamesOnly = x.MetadataLoadTableNamesOnly,
                        MetadataExcludeSchemas = x.MetadataExcludeSchemas,
                        MetadataIncludeSchemas = x.MetadataIncludeSchemas
                    },
                    Projects = context.ProjectDataSources
                        .Where(y => y.DataSourceId == x.Id)
                        .Where(shownProject)
                        .Select(y =>
                            new DataSourceProjectChip
                            {
                                Id = y.ProjectId,
                                Name = y.Project.Name
                            })
                        .ToList(),
                    OtherProjectCount = context.Projects
                        .Where(y => y.DataSources.Any(z => z.DataSourceId == x.Id))
                        .Count(otherProject),
                    AwaitsFirstApproval = coversConnections
                        ? x.ApprovedTargetHash == DataSourceApprovalDefinition.Held
                        : false,
                    Approval = visibleRequest != null
                        ? context.ChangeApprovalRequests
                            .Where(y => y.Kind == ChangeApprovalKind.DataSourceConnection)
                            .Where(y => y.Status == ApprovalStatus.Pending)
                            .Where(y => y.ResourceId == x.Id)
                            .Where(visibleRequest)
                            .OrderByDescending(y => y.Id)
                            .Select(y =>
                                new DataSourceApproval
                                {
                                    RequestId = y.Id,
                                    Kind = y.Kind,
                                    RequestedTime = y.CreatedTime,
                                    AwaitsFirstApproval = x.ApprovedTargetHash == DataSourceApprovalDefinition.Held
                                })
                            .FirstOrDefault()
                        : null
                })
            .FirstOrDefaultAsync(cancellationToken);

        if (entry == null)
        {
            return null;
        }

        var transportVerified = await transportStatus.VerifiedAsync([entry.Id], cancellationToken);

        return DataSourceProjects.WithReadOnlyEnforcement(entry, providers) with { TransportVerified = transportVerified.GetValueOrDefault(entry.Id) };
    }
}

public record GetDataSourceQuery(int Id) : IRequest<DataSourceEntry?>, IProjectAuthorizedRequest
{
    IEnumerable<ProjectCheck> IProjectAuthorizedRequest.ProjectChecks =>
    [
        new(ProjectResource.DataSource(Id), ProjectAction.Read)
    ];
}
