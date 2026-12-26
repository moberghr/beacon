using System;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Beacon.Core.Configuration;
using Beacon.Core.Services;

namespace Beacon.Core.Data;

public static class BeaconSchema
{
    private static readonly Regex ValidIdentifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    public static string? Resolve(DbContext context)
    {
        return context.GetService<IDbContextOptions>()
            .FindExtension<BeaconSchemaOptionsExtension>()
            ?.Schema;
    }

    public static string ValidateIdentifier(string schema)
    {
        if (!ValidIdentifier.IsMatch(schema))
        {
            throw new InvalidOperationException($"'{schema}' is not a valid schema identifier.");
        }

        return schema;
    }

    /// <summary>
    /// Creates the schema when <paramref name="createSchema"/> is set and applies Beacon's pending migrations through
    /// <paramref name="context"/>. Idempotent. The schema only: <c>UseBeacon</c>, <c>BeaconPostgreSqlMigrator</c> and
    /// <c>BeaconSqlServerMigrator</c> also add the system roles afterwards.
    /// </summary>
    public static async Task MigrateAsync(DbContext context, bool createSchema, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Validated before any DDL, as UseBeacon does.
        var schema = ValidateIdentifier(Resolve(context) ?? "beacon");
        if (createSchema)
        {
#pragma warning disable EF1002 // identifier validated above; DDL cannot take parameters
            await context.Database.ExecuteSqlRawAsync(CreateSchemaStatement(context.Database.ProviderName, schema), cancellationToken);
#pragma warning restore EF1002
        }

        await context.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// What <c>UseBeacon</c> does, for a migration process that does not compose Beacon: applies the schema, then adds the
    /// system roles that are missing, under the role names of <paramref name="roleMapping"/>. An invalid mapping throws
    /// before the database is touched, as it fails a host at startup.
    /// </summary>
    internal static async Task MigrateAndSeedAsync(
        Func<BeaconContext> createContext,
        RoleMappingOptions roleMapping,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(roleMapping);
        var validation = new RoleMappingOptionsValidator().Validate(Options.DefaultName, roleMapping);
        if (validation.Failed)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(RoleMappingOptions), validation.Failures);
        }

        await using (var context = createContext())
        {
            await MigrateAsync(context, createSchema: true, cancellationToken);
        }

        await SystemRoleSeeder.SeedAsync(_ => Task.FromResult(createContext()), roleMapping, NullLogger.Instance, cancellationToken);
    }

    internal static string CreateSchemaStatement(string? providerName, string schema)
    {
        ValidateIdentifier(schema);

        if (providerName != null && providerName.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            return $"CREATE SCHEMA IF NOT EXISTS \"{schema}\";";
        }

        return $"IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = N'{schema}') EXEC('CREATE SCHEMA [{schema}]');";
    }
}
