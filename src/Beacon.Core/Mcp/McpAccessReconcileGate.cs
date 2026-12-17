using Beacon.Core.Services;

namespace Beacon.Core.Mcp;

/// <summary>
/// One lock per Beacon user around the access reconciliation of <see cref="ConfiguredMcpCallerMapper"/>, a singleton
/// because the mapper is scoped. Parallel calls of one user take turns: the first reconciles, the others find its result
/// in the cache instead of each opening a serializable transaction that conflicts with the others. An entry exists only
/// while a call holds or waits for it. Public only because the mapper's public constructor takes it.
/// </summary>
public sealed class McpAccessReconcileGate
{
    private readonly KeyedRefreshLocks _locks = new();

    /// <summary>The users a call holds or waits for the lock of.</summary>
    internal int Count => _locks.Count;

    /// <summary>Waits for the user's lock; disposing the result releases it. A cancelled wait holds nothing.</summary>
    internal async Task<IDisposable> WaitAsync(int userId, CancellationToken cancellationToken)
    {
        return await _locks.AcquireAsync(userId, cancellationToken);
    }
}
