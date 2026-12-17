using System.Net.Sockets;
using Beacon.Core.Data.Enums;
using Beacon.Core.DataMigration;
using Npgsql;

namespace Beacon.Connector.PostgreSql;

/// <summary>
/// Classifies a PostgreSQL migration destination's failure by the server's SQLSTATE: an undefined table or schema, an
/// undefined column, and the connection classes — a connection exception (08), a refused sign-in (28), a database that does
/// not exist (3D000), too many connections and a server shutting down or starting. A failure Npgsql reports without a
/// server error is a connection failure when a socket or I/O error caused it.
/// </summary>
internal sealed class PostgreSqlMigrationErrorClassifier : IMigrationErrorClassifier
{
    public DatabaseEngineType Engine => DatabaseEngineType.PostgreSQL;

    public MigrationErrorKind Classify(Exception ex)
    {
        var underDriver = false;
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is PostgresException postgres && KindOf(postgres.SqlState) is var kind and not MigrationErrorKind.Other)
            {
                return kind;
            }

            if (current is NpgsqlException)
            {
                underDriver = true;
                continue;
            }

            if (underDriver && current is SocketException or IOException)
            {
                return MigrationErrorKind.ConnectionFailure;
            }
        }

        return MigrationErrorKind.Other;
    }

    private static MigrationErrorKind KindOf(string sqlState)
    {
        return sqlState switch
        {
            PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.InvalidSchemaName => MigrationErrorKind.MissingTable,
            PostgresErrorCodes.UndefinedColumn => MigrationErrorKind.MissingColumn,
            PostgresErrorCodes.InvalidCatalogName
                or PostgresErrorCodes.TooManyConnections
                or PostgresErrorCodes.AdminShutdown
                or PostgresErrorCodes.CrashShutdown
                or PostgresErrorCodes.CannotConnectNow => MigrationErrorKind.ConnectionFailure,
            _ when sqlState.StartsWith("08", StringComparison.Ordinal) || sqlState.StartsWith("28", StringComparison.Ordinal) => MigrationErrorKind.ConnectionFailure,
            _ => MigrationErrorKind.Other
        };
    }
}
