using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;

namespace Beacon.Core.Services;

/// <summary>
/// Ends a user's API keys when their enabled or archived state changes, in the caller's unit of work: the stored keys are
/// revoked and the user's key generation advances, so a key stored concurrently (approved before the change, inserted
/// after these were read) never works.
/// </summary>
internal static class UserApiKeys
{
    /// <summary>The number of keys revoked.</summary>
    public static async Task<int> RevokeAllAsync(BeaconContext context, BeaconUser user, DateTime revokedAt, CancellationToken cancellationToken)
    {
        user.ApiKeyGeneration++;

        var keys = await context.ApiKeyCredentials
            .Where(x => x.UserId == user.Id)
            .Where(x => !x.IsRevoked)
            .ToListAsync(cancellationToken);
        foreach (var key in keys)
        {
            key.IsRevoked = true;
            key.RevokedAt = revokedAt;
        }

        return keys.Count;
    }
}
