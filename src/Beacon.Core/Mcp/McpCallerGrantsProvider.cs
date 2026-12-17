using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Beacon.Core.Mcp;

/// <summary>
/// The project grants of MCP user callers in force: the configured ones (<c>Beacon:Mcp:Callers:Users</c>) plus the
/// ones stored in Beacon. Every reader of <see cref="McpUserCallerOptions.GroupProjects"/> and
/// <see cref="McpUserCallerOptions.AccessMappings"/> takes them from here.
/// </summary>
public interface IMcpCallerGrantsProvider
{
    /// <summary>The configured user options with the stored grants added. Never the bound options changed in place.</summary>
    ValueTask<McpUserCallerOptions> GetEffectiveUsersAsync(CancellationToken cancellationToken);

    /// <summary>The stored grants alone.</summary>
    ValueTask<McpCallerGrants> GetStoredAsync(CancellationToken cancellationToken);

    /// <summary>Drops this process's copy after a save; the next read loads the stored grants again.</summary>
    void Invalidate();
}

internal static class McpCallerGrantsProviderExtensions
{
    /// <summary>The user options in force; the configured ones in a host that registered no provider.</summary>
    public static async ValueTask<McpUserCallerOptions?> UsersAsync(
        this IMcpCallerGrantsProvider? provider,
        IOptions<McpCallerOptions>? configured,
        CancellationToken cancellationToken)
    {
        return provider == null
            ? configured?.Value.Users
            : await provider.GetEffectiveUsersAsync(cancellationToken);
    }
}

/// <summary>
/// Reads the stored grants once and keeps them until a save in this process (<see cref="Invalidate"/>) or, for a save
/// in another process, until the settings stamp moves (<see cref="StoredSettingsConvergence"/>, checked at most once a
/// minute). Between those, a read costs no database call. A store that cannot be read fails the read: the caller is
/// not served with fewer or more grants than are stored.
/// </summary>
internal sealed class McpCallerGrantsProvider(
    IDbContextFactory<BeaconContext> contextFactory,
    IOptions<McpCallerOptions> options,
    ILogger<McpCallerGrantsProvider> logger,
    StoredSettingsConvergence? convergence = null) : IMcpCallerGrantsProvider
{
    private static long _generation;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot? _snapshot;

    public async ValueTask<McpUserCallerOptions> GetEffectiveUsersAsync(CancellationToken cancellationToken)
    {
        return (await GetSnapshotAsync(cancellationToken)).Effective;
    }

    public async ValueTask<McpCallerGrants> GetStoredAsync(CancellationToken cancellationToken)
    {
        return (await GetSnapshotAsync(cancellationToken)).Stored;
    }

    public void Invalidate()
    {
        ResetCache();
    }

    /// <summary>Makes every provider of this process load the stored grants again on its next read.</summary>
    internal static void ResetCache()
    {
        Interlocked.Increment(ref _generation);
    }

    private async ValueTask<Snapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        if (convergence != null)
        {
            await convergence.EnsureCurrentAsync(cancellationToken);
        }

        var current = Volatile.Read(ref _snapshot);
        if (current != null && current.Generation == Interlocked.Read(ref _generation))
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Read before the load: a save that lands while it runs leaves this snapshot outdated, so the next read loads again.
            var generation = Interlocked.Read(ref _generation);
            current = Volatile.Read(ref _snapshot);
            if (current != null && current.Generation == generation)
            {
                return current;
            }

            var stored = await LoadAsync(cancellationToken);
            var loaded = new Snapshot(generation, stored, McpCallerGrantRules.Merge(options.Value.Users, stored));
            Volatile.Write(ref _snapshot, loaded);

            return loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<McpCallerGrants> LoadAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await context.AppSettings
            .AsNoTracking()
            .WhereGrantRows()
            .OrderBy(x => x.Key)
            .ThenBy(x => x.Id)
            .Select(x =>
                new
                {
                    x.Key,
                    x.Value
                })
            .ToListAsync(cancellationToken);

        var (grants, unreadable) = McpCallerGrantRules.Read(rows.Select(x => (x.Key, x.Value)));
        if (unreadable > 0)
        {
            logger.LogWarning(
                "{Count} stored MCP caller grant entries could not be read and grant nothing; save the grants again on the MCP settings page to replace them",
                unreadable);
        }

        return grants with { UnreadableEntries = unreadable };
    }

    private sealed record Snapshot(long Generation, McpCallerGrants Stored, McpUserCallerOptions Effective);
}
