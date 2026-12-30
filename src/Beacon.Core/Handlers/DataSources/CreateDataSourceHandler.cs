using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.DataSources;
using Beacon.Core.Services;
using Warp.Core.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Beacon.Core.Handlers.DataSources;

internal sealed class CreateDataSourceHandler(
    DataSourceService dataSourceService,
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectAccessEvaluator projectAccess,
    IBeaconActorAccessor actorAccessor,
    BeaconConfiguration configuration,
    ILogger<CreateDataSourceHandler> logger)
    : IRequestHandler<CreateDataSourceCommand, CreateDataSourceResult>
{
    public async Task<CreateDataSourceResult> HandleAsync(CreateDataSourceCommand request, CancellationToken cancellationToken)
    {
        var projectIds = (request.ProjectIds ?? [])
            .Distinct()
            .ToList();
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        if (projectIds.Count > 0)
        {
            await EnsureLinkableIntoAsync(projectIds, actor, cancellationToken);
        }

        var data = new DataSourceData
        {
            Name = request.Name,
            DataSourceType = request.DataSourceType,
            DatabaseEngineType = request.DatabaseEngineType,
            ConnectionString = request.ConnectionString,
            MetadataLoadingEnabled = request.MetadataLoadingEnabled,
            MetadataMaxTables = request.MetadataMaxTables,
            MetadataMaxColumnsPerTable = request.MetadataMaxColumnsPerTable,
            MetadataLoadTableNamesOnly = request.MetadataLoadTableNamesOnly,
            MetadataExcludeSchemas = request.MetadataExcludeSchemas ?? new List<string>(),
            MetadataIncludeSchemas = request.MetadataIncludeSchemas ?? new List<string>(),
            ProjectIds = projectIds,
            LinkedByUserId = actor.BeaconUserId
        };

        var response = await dataSourceService.CreateDataSource(data, cancellationToken);

        if (!response.Success)
        {
            throw new InvalidOperationException(response.Message);
        }

        return new CreateDataSourceResult(true, response.Message)
        {
            AwaitingApproval = configuration.ApprovalWorkflow.Covers(ChangeApprovalKind.DataSourceConnection)
        };
    }

    // Each target project must be live, and the caller must manage its data sources (an Admin does, for every project).
    private async Task EnsureLinkableIntoAsync(List<int> projectIds, BeaconActor actor, CancellationToken cancellationToken)
    {
        var scope = await projectAccess.GetScopeAsync(cancellationToken);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var liveProjectIds = await context.Projects
            .Where(x => projectIds.Contains(x.Id))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        foreach (var projectId in projectIds)
        {
            if (!liveProjectIds.Contains(projectId))
            {
                throw ProjectAccessGuard.NotFound(logger, actor, projectId, ProjectAction.ManageMembers, AccessRefusal.Missing);
            }

            ProjectAccessGuard.Demand(scope, projectId, ProjectAction.ManageMembers, actor, logger);
        }
    }
}

/// <summary>
/// Creates a data source (an Admin or a DataSourceAdmin). It is reachable by Admins only until a project links it;
/// <c>ProjectIds</c> links it into those projects as it is created, each one a project whose members the caller manages.
/// </summary>
[ProjectScopeExempt("data-source administration, gated by the DataSourceAdmin permission; the link rules check ProjectIds in the handler", Policy = BeaconPermissions.DataSourceAdminPolicy)]
public record CreateDataSourceCommand(
    string Name,
    DataSourceType DataSourceType,
    DatabaseEngineType? DatabaseEngineType,
    string ConnectionString,
    bool MetadataLoadingEnabled,
    int MetadataMaxTables,
    int MetadataMaxColumnsPerTable,
    bool MetadataLoadTableNamesOnly,
    List<string>? MetadataExcludeSchemas,
    List<string>? MetadataIncludeSchemas,
    List<int>? ProjectIds = null) : IRequest<CreateDataSourceResult>
{
    // The compiler-generated ToString prints every member; the secrets are printed redacted.
    protected virtual bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Name = {Name}, DataSourceType = {DataSourceType}, DatabaseEngineType = {DatabaseEngineType}, ConnectionString = {RedactedPrint.Of(ConnectionString)}, MetadataLoadingEnabled = {MetadataLoadingEnabled}, MetadataMaxTables = {MetadataMaxTables}, MetadataMaxColumnsPerTable = {MetadataMaxColumnsPerTable}, MetadataLoadTableNamesOnly = {MetadataLoadTableNamesOnly}, MetadataExcludeSchemas = {MetadataExcludeSchemas}, MetadataIncludeSchemas = {MetadataIncludeSchemas}, ProjectIds = {ProjectIds}");

        return true;
    }
}

public record CreateDataSourceResult(bool Success, string Message)
{
    /// <summary>
    /// The change approval workflow covers data-source connections: the source was saved held, with a pending request, and
    /// connects to nothing until a second person approves its connection.
    /// </summary>
    public bool AwaitingApproval { get; init; }
}
