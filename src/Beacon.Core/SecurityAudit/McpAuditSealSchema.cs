using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;

namespace Beacon.Core.SecurityAudit;

/// <summary>
/// Keeps the MCP audit written while the database lacks the seal columns (<c>AuditGuid</c>, <c>SealVersion</c>,
/// <c>HmacKeyId</c>, <c>Hmac</c>): the Beacon schema is not migrated when the host starts, so a version that seals rows
/// can run against a schema that has no place for the seal until the host applies the migration. Then an audit row is
/// never lost: <see cref="SealColumnsMissingAsync"/> tells that the table is there and its seal columns are not, and
/// <see cref="WriteWithoutSealAsync"/> writes the row and its statements without them, in one transaction. Such a row is
/// reported as unsealed by the verification (written before sealing started). Checked at startup (an Error while the
/// columns are missing) and after an audit write fails. The same holds for the call-info columns (<c>CallerName</c>,
/// <c>ClientName</c>, <c>ClientVersion</c>, <c>HttpStatusCode</c>, <c>ResponseBytes</c>, migration
/// <c>AddMcpAuditCallInfo</c>) on a schema that has the seal columns: <see cref="CallInfoColumnsMissingAsync"/> tells, and
/// <see cref="WriteWithoutCallInfoAsync"/> writes the row without the call info, sealed under the first seal version, so it
/// verifies as intact.
/// </summary>
public interface IMcpAuditSealSchema
{
    /// <summary>
    /// True when the MCP audit table is there and its seal columns are not; false when they are; null when it cannot tell
    /// (the table cannot be read at all).
    /// </summary>
    Task<bool?> SealColumnsMissingAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes <paramref name="row"/> and its statements without the seal columns, with the values it holds (after the save
    /// interceptors ran on it, content retention included), and returns the row's id.
    /// </summary>
    Task<int> WriteWithoutSealAsync(McpAuditLog row, CancellationToken cancellationToken);

    /// <summary>
    /// True when the MCP audit table and its seal columns are there and the call-info columns are not; false when they are;
    /// null when it cannot tell (the table or its seal columns cannot be read).
    /// </summary>
    Task<bool?> CallInfoColumnsMissingAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes <paramref name="row"/> and its statements without the call-info columns, in one transaction, and returns the
    /// row's id: the call info is cleared from the row (the table has no place for it) and a sealed row is sealed again
    /// under the first seal version, which does not cover it.
    /// </summary>
    Task<int> WriteWithoutCallInfoAsync(McpAuditLog row, CancellationToken cancellationToken);
}

internal sealed class McpAuditSealSchema(IDbContextFactory<BeaconContext> contextFactory, SecurityAuditIntegrity integrity)
    : IMcpAuditSealSchema
{
    /// <summary>The columns the seal adds to the MCP audit rows.</summary>
    internal static readonly IReadOnlySet<string> SealProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(McpAuditLog.AuditGuid),
        nameof(McpAuditLog.SealVersion),
        nameof(McpAuditLog.HmacKeyId),
        nameof(McpAuditLog.Hmac)
    };

    /// <summary>The columns the call info adds to the MCP audit rows, after the seal (sealed from seal version 2).</summary>
    internal static readonly IReadOnlySet<string> CallInfoProperties = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(McpAuditLog.CallerName),
        nameof(McpAuditLog.ClientName),
        nameof(McpAuditLog.ClientVersion),
        nameof(McpAuditLog.HttpStatusCode),
        nameof(McpAuditLog.ResponseBytes)
    };

    // A schema without the seal columns predates the call-info columns too.
    private static readonly IReadOnlySet<string> SealAndCallInfoProperties = new HashSet<string>(
        SealProperties.Concat(CallInfoProperties),
        StringComparer.Ordinal);

    private const string PostgreSqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string SqlServerProvider = "Microsoft.EntityFrameworkCore.SqlServer";
    private const string IdColumnAlias = "Value";

    public async Task<bool?> SealColumnsMissingAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            await context.McpAuditLogs
                .AsNoTracking()
                .Where(x => x.Id == 0)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
        }
        catch (DbException)
        {
            return null;
        }

        try
        {
            await context.McpAuditLogs
                .AsNoTracking()
                .Where(x => x.Id == 0)
                .Select(x =>
                    new
                    {
                        x.AuditGuid,
                        x.SealVersion,
                        x.HmacKeyId,
                        x.Hmac
                    })
                .ToListAsync(cancellationToken);

            return false;
        }
        catch (DbException)
        {
            return true;
        }
    }

    public Task<int> WriteWithoutSealAsync(McpAuditLog row, CancellationToken cancellationToken)
    {
        return WriteAsync(row, withSeal: false, cancellationToken);
    }

    public async Task<bool?> CallInfoColumnsMissingAsync(CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        try
        {
            await context.McpAuditLogs
                .AsNoTracking()
                .Where(x => x.Id == 0)
                .Select(x =>
                    new
                    {
                        x.Id,
                        x.AuditGuid,
                        x.SealVersion,
                        x.HmacKeyId,
                        x.Hmac
                    })
                .ToListAsync(cancellationToken);
        }
        catch (DbException)
        {
            return null;
        }

        try
        {
            await context.McpAuditLogs
                .AsNoTracking()
                .Where(x => x.Id == 0)
                .Select(x =>
                    new
                    {
                        x.CallerName,
                        x.ClientName,
                        x.ClientVersion,
                        x.HttpStatusCode,
                        x.ResponseBytes
                    })
                .ToListAsync(cancellationToken);

            return false;
        }
        catch (DbException)
        {
            return true;
        }
    }

    public Task<int> WriteWithoutCallInfoAsync(McpAuditLog row, CancellationToken cancellationToken)
    {
        row.CallerName = null;
        row.ClientName = null;
        row.ClientVersion = null;
        row.HttpStatusCode = null;
        row.ResponseBytes = null;
        if (row.SealVersion != null)
        {
            McpAuditSeal.Seal(row, integrity, McpAuditSeal.FirstVersion);
        }

        return WriteAsync(row, withSeal: true, cancellationToken);
    }

    /// <summary>
    /// The parameterised insert of <paramref name="entity"/> (a row without its seal and call-info columns, or with its seal
    /// and without the call-info columns when <paramref name="withSeal"/>, returning its id; or a statement of the row
    /// <paramref name="auditLogId"/>), with the table, column names and parameter types of the context's own model, so it
    /// holds on either provider and under its naming convention.
    /// </summary>
    internal static (string Sql, object[] Parameters) Insert(DbContext context, object entity, int? auditLogId, bool withSeal = false)
    {
        var omitted = withSeal ? CallInfoProperties : SealAndCallInfoProperties;
        var entityType = context.Model.FindEntityType(entity.GetType())
            ?? throw new InvalidOperationException("The MCP audit entity is not in the model.");
        var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
        var generation = context.GetService<ISqlGenerationHelper>();
        var key = entityType.FindPrimaryKey()!.Properties.Single();
        var properties = entityType.GetProperties()
            .Where(x => x != key)
            .Where(x => entity is not McpAuditLog || !omitted.Contains(x.Name))
            .ToList();

        using var command = context.Database.GetDbConnection().CreateCommand();
        var columns = new List<string>();
        var names = new List<string>();
        var parameters = new List<object>();
        foreach (var property in properties)
        {
            var value = auditLogId != null && property.Name == nameof(McpAuditStatement.McpAuditLogId)
                ? auditLogId.Value
                : property.GetGetter().GetClrValue(entity);
            var mapping = property.GetRelationalTypeMapping();
            var name = generation.GenerateParameterName("p" + parameters.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            parameters.Add(mapping.CreateParameter(command, name, mapping.Converter?.ConvertToProvider(value) ?? value, property.IsNullable));
            columns.Add(generation.DelimitIdentifier(property.GetColumnName(table)!));
            names.Add(name);
        }

        var tableName = generation.DelimitIdentifier(table.Name, table.Schema);
        var idColumn = generation.DelimitIdentifier(key.GetColumnName(table)!);
        var alias = generation.DelimitIdentifier(IdColumnAlias);
        var sql = new StringBuilder()
            .Append("INSERT INTO ")
            .Append(tableName)
            .Append(" (")
            .AppendJoin(", ", columns)
            .Append(')');
        if (entity is McpAuditLog && context.Database.ProviderName == SqlServerProvider)
        {
            sql.Append(" OUTPUT INSERTED.").Append(idColumn).Append(" AS ").Append(alias);
        }

        sql.Append(" VALUES (")
            .AppendJoin(", ", names)
            .Append(')');
        if (entity is McpAuditLog && context.Database.ProviderName == PostgreSqlProvider)
        {
            sql.Append(" RETURNING ").Append(idColumn).Append(" AS ").Append(alias);
        }

        if (entity is McpAuditLog && context.Database.ProviderName is not (SqlServerProvider or PostgreSqlProvider))
        {
            throw new NotSupportedException("An MCP audit row is written without its seal on PostgreSQL and SQL Server only.");
        }

        return (sql.ToString(), parameters.ToArray());
    }

    // The row and its statements in one transaction; the row's insert names the columns the schema has.
    private async Task<int> WriteAsync(McpAuditLog row, bool withSeal, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var (rowSql, rowParameters) = Insert(context, row, null, withSeal);
            var ids = await context.Database
                .SqlQueryRaw<int>(rowSql, rowParameters)
                .ToListAsync(cancellationToken);
            var id = ids.Single();
            foreach (var statement in row.Statements)
            {
                var (statementSql, statementParameters) = Insert(context, statement, id);
                await context.Database.ExecuteSqlRawAsync(statementSql, statementParameters, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);

            return id;
        });
    }
}
