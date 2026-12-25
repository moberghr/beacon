using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>
/// Who may write to a push source: only an API key its list names, that is limited to the source's project alone. No
/// signed-in user, MCP caller or other key may, whatever its role or scope. The Execute scope a write needs is the API
/// group's own check.
/// </summary>
internal static class PushSourceAccess
{
    internal const string SourceNotFoundMessage = "Push source not found.";

    internal const string NotAllowedMessage = "Only an API key this push source names, limited to this project, can write documents to it.";

    internal const string DisabledMessage = "This push source is disabled: enable it to write documents to it.";

    /// <summary>
    /// The id of the live source <paramref name="sourceKey"/> names, when <paramref name="actor"/> may write to it: 404
    /// without one, 403 for a caller it does not allow (logged by ids), 409 while it is disabled. Read before the write, and
    /// again in its transaction once the source's row is taken.
    /// </summary>
    public static async Task<int> RequireWritableAsync(
        BeaconContext context,
        BeaconActor actor,
        int projectId,
        string sourceKey,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // Refused before the source is read, so such a caller learns nothing about which sources exist.
        if (actor.Kind != BeaconPrincipalKind.ApiKey
            || actor.ApiKeyId is not { } apiKeyId
            || !PushSourceInput.IsLimitedTo(actor.AllowedProjectIds, projectId))
        {
            throw AccessRefusal.Of(logger, actor, "push source", null, NotAllowedMessage);
        }

        var source = await context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Type == KnowledgeSourceType.Push)
            .Where(x => x.PushKey == sourceKey)
            .Select(x =>
                new
                {
                    x.Id,
                    x.DisabledTime,
                    IsAllowed = context.ProjectKnowledgeSourceApiKeys
                        .Where(y => y.KnowledgeSourceId == x.Id)
                        .Where(y => y.ApiKeyId == apiKeyId)
                        .Any()
                })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BeaconNotFoundException(SourceNotFoundMessage);
        if (!source.IsAllowed)
        {
            throw AccessRefusal.Of(logger, actor, "push source", source.Id, NotAllowedMessage);
        }

        if (source.DisabledTime != null)
        {
            throw new BeaconConflictException(DisabledMessage);
        }

        return source.Id;
    }
}
