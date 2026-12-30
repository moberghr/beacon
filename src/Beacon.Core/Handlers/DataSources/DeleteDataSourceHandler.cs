using Beacon.Core.Services;
using Warp.Core.Handlers;
using Beacon.Core.Authorization;

namespace Beacon.Core.Handlers.DataSources;

internal sealed class DeleteDataSourceHandler(DataSourceService dataSourceService)
    : IRequestHandler<DeleteDataSourceCommand, Unit>
{
    public async Task<Unit> HandleAsync(DeleteDataSourceCommand request, CancellationToken cancellationToken)
    {
        await dataSourceService.DeleteDataSource(request.DataSourceId, cancellationToken);

        return Unit.Value;
    }
}

[ProjectScopeExempt("data-source administration, gated by the DataSourceAdmin permission", Policy = BeaconPermissions.DataSourceAdminPolicy)]
public record DeleteDataSourceCommand(int DataSourceId) : IRequest<Unit>;
