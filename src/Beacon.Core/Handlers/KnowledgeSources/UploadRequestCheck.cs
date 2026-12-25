using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Data;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>
/// What the upload route asks before it reads a file: the project check <see cref="UploadDocumentCommand"/> declares, and
/// that the upload source exists and is enabled. A refused request then holds neither memory nor an upload slot. The
/// command's own checks still decide; this one only answers early.
/// </summary>
internal sealed class UploadRequestCheck(ProjectRequestAuthorizer authorizer, IDbContextFactory<BeaconContext> contextFactory)
{
    public async Task DemandAsync(int knowledgeSourceId, CancellationToken cancellationToken)
    {
        IProjectAuthorizedRequest upload = new UploadDocumentCommand(knowledgeSourceId, string.Empty, [], false);
        await authorizer.DemandAsync(upload.ProjectChecks, cancellationToken);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await UploadSource.RequireWritableAsync(context, knowledgeSourceId, cancellationToken);
    }
}
