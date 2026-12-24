using Microsoft.EntityFrameworkCore;
using Beacon.Core.Data;
using Beacon.Core.Models;

namespace Beacon.AI.Services.Knowledge;

/// <summary>
/// Runs a nearest-neighbour statement with pgvector's iterative index scan (<c>hnsw.iterative_scan = strict_order</c>), for a
/// search whose filter leaves out most vectors. Without it the index hands over about <c>hnsw.ef_search</c> candidates and
/// the filter runs on those alone, so a narrow document audience would get few results, or none, though there are more. The
/// setting is local to one transaction, so it never reaches the pooled connection's next statement.
/// </summary>
internal static class PgvectorIterativeScan
{
    /// <summary>The first pgvector version with iterative index scans.</summary>
    public static readonly Version RequiredVersion = new(0, 8);

    internal const string VersionSql = "SELECT extversion AS \"Value\" FROM pg_extension WHERE extname = 'vector'";

    internal const string EnableSql = "SET LOCAL hnsw.iterative_scan = strict_order";

    public static async Task<T> RunAsync<T>(
        BeaconContext context,
        Func<CancellationToken, Task<T>> statement,
        CancellationToken cancellationToken)
    {
        return await context.Database
            .CreateExecutionStrategy()
            .ExecuteAsync(
                async ct =>
                {
                    await using var transaction = await context.Database.BeginTransactionAsync(ct);
                    await EnsureSupportedAsync(context, ct);
                    await context.Database.ExecuteSqlRawAsync(EnableSql, ct);
                    var result = await statement(ct);
                    await transaction.CommitAsync(ct);

                    return result;
                },
                cancellationToken);
    }

    /// <summary>
    /// Whether <paramref name="installed"/> (<c>pg_extension.extversion</c>) has iterative scans; a version that cannot be
    /// read does not count.
    /// </summary>
    internal static bool Supports(string? installed)
    {
        return Version.TryParse(installed, out var version) && version >= RequiredVersion;
    }

    // Read, not tried: before the library is loaded, PostgreSQL accepts any hnsw.* setting without an error, so an older
    // pgvector would silently return the short result. Read on every search, so an upgrade works without a restart.
    private static async Task EnsureSupportedAsync(BeaconContext context, CancellationToken cancellationToken)
    {
        var versions = await context.Database
            .SqlQueryRaw<string>(VersionSql)
            .ToListAsync(cancellationToken);
        var installed = versions.FirstOrDefault();
        if (!Supports(installed))
        {
            throw new PgvectorTooOldException(installed);
        }
    }
}

/// <summary>
/// The database's pgvector is older than <see cref="PgvectorIterativeScan.RequiredVersion"/>. The message goes to the caller
/// and names no version; the installed one is for the log.
/// </summary>
internal sealed class PgvectorTooOldException(string? installedVersion)
    : BeaconException("Search is not available for this audience: Beacon's database needs a newer version of pgvector. Ask your Beacon administrator.")
{
    public string InstalledVersion { get; } = installedVersion ?? "none";
}
