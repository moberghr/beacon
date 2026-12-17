using Beacon.Core.Data.Enums;
using Beacon.Core.DataMigration;
using Microsoft.Data.SqlClient;

namespace Beacon.Connector.SqlServer;

/// <summary>
/// Classifies a SQL Server migration destination's failure by the error numbers of its <see cref="SqlException"/>: an
/// invalid object name (208), an invalid column name (207), and the errors of a connection that could not be made, signed
/// in or kept (the network and server-lookup errors, a database that cannot be opened, a refused login, a database that is
/// not available). The first error of a known kind decides.
/// </summary>
internal sealed class SqlServerMigrationErrorClassifier : IMigrationErrorClassifier
{
    private const int InvalidObjectName = 208;

    private const int InvalidColumnName = 207;

    private static readonly HashSet<int> ConnectionErrors =
    [
        -1, // A connection could not be established.
        2, // The server was not found or was not accessible.
        26, // The server or instance could not be located.
        40, // A connection to SQL Server could not be opened.
        53, // The network path was not found.
        64, // The network name is no longer available.
        233, // No process is on the other end of the pipe.
        4060, // The database requested by the login cannot be opened.
        10053, // The connection was aborted by the host.
        10054, // The connection was reset by the remote host.
        10060, // The connection attempt timed out.
        10061, // The connection was refused.
        11001, // The host is not known.
        18456, // The login failed.
        40613 // The database is not currently available.
    ];

    public DatabaseEngineType Engine => DatabaseEngineType.MSSQL;

    public MigrationErrorKind Classify(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is not SqlException sqlException)
            {
                continue;
            }

            foreach (SqlError error in sqlException.Errors)
            {
                var kind = KindOf(error.Number);
                if (kind != MigrationErrorKind.Other)
                {
                    return kind;
                }
            }
        }

        return MigrationErrorKind.Other;
    }

    private static MigrationErrorKind KindOf(int number)
    {
        return number switch
        {
            InvalidObjectName => MigrationErrorKind.MissingTable,
            InvalidColumnName => MigrationErrorKind.MissingColumn,
            _ when ConnectionErrors.Contains(number) => MigrationErrorKind.ConnectionFailure,
            _ => MigrationErrorKind.Other
        };
    }
}
