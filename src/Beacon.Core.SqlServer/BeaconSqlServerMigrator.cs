using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.SqlServer.Data;

namespace Beacon.Core.SqlServer;

/// <summary>
/// Applies Beacon's schema on SQL Server without composing Beacon: for a host's migration process (a migrator job, a
/// deploy step) that shares the application's database but not its service container, where
/// <c>Beacon.Core.ServiceConfiguration.UseBeacon</c> would need Beacon's whole application layer registered. Creates the
/// schema when missing, applies the pending migrations and adds the system roles that are missing; idempotent.
/// </summary>
public static class BeaconSqlServerMigrator
{
    public static Task MigrateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        return MigrateAsync(connectionString, new RoleMappingOptions(), cancellationToken);
    }

    /// <summary>
    /// As the overload without a mapping, for a host that renames the functional roles: pass its <c>Beacon:Authorization</c>
    /// section (<see cref="RoleMappingOptions.SectionName"/>), so the roles are seeded under those names.
    /// </summary>
    public static async Task MigrateAsync(string connectionString, RoleMappingOptions roleMapping, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var options = ContextOptions(connectionString);
        await BeaconSchema.MigrateAndSeedAsync(() => new SqlServerBeaconContext(options), roleMapping, cancellationToken);
    }

    /// <summary>Beacon's schema is fixed to <c>beacon</c>: the argument is checked and otherwise ignored.</summary>
    [Obsolete("Beacon's schema is fixed to 'beacon'; use MigrateAsync(connectionString, cancellationToken). This overload is removed in 6.0.")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static async Task MigrateAsync(string connectionString, string schema, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        BeaconDatabaseConfiguration.RequireSupportedSchema(schema);

        await MigrateAsync(connectionString, cancellationToken);
    }

    // The model options the web application's context uses (UseSqlServer), without its save-time interceptors.
    internal static DbContextOptions<SqlServerBeaconContext> ContextOptions(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<SqlServerBeaconContext>();
        builder.UseBeaconSqlServerModel(connectionString);

        return builder.Options;
    }
}
