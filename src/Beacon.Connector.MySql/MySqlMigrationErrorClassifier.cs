using System.Net.Sockets;
using Beacon.Core.Data.Enums;
using Beacon.Core.DataMigration;
using MySql.Data.MySqlClient;

namespace Beacon.Connector.MySql;

/// <summary>
/// Classifies a MySQL migration destination's failure by the error number of its <see cref="MySqlException"/>: a table
/// that does not exist (1146), an unknown column (1054), and the errors of a connection that could not be made, signed in
/// or kept (a host that cannot be reached, blocked or not allowed, a refused login, too many connections, a failed
/// handshake, an aborted connection, a server that went away or was lost). A failure the driver reports without a server
/// error number is a connection failure when a socket or I/O error caused it.
/// </summary>
internal sealed class MySqlMigrationErrorClassifier : IMigrationErrorClassifier
{
    // The client's own errors for a server it cannot reach or lost, which MySqlErrorCode does not name.
    private const int ClientConnectionError = 2002;
    private const int ClientHostError = 2003;
    private const int ClientUnknownHost = 2005;
    private const int ClientServerGone = 2006;
    private const int ClientServerLost = 2013;

    private static readonly HashSet<int> ConnectionErrors =
    [
        (int)MySqlErrorCode.ConnectionCountError,
        (int)MySqlErrorCode.UnableToConnectToHost,
        (int)MySqlErrorCode.HandshakeError,
        (int)MySqlErrorCode.AccessDenied,
        (int)MySqlErrorCode.HostIsBlocked,
        (int)MySqlErrorCode.HostNotPrivileged,
        (int)MySqlErrorCode.AbortingConnection,
        (int)MySqlErrorCode.NewAbortingConnection,
        (int)MySqlErrorCode.ServerShutdown,
        ClientConnectionError,
        ClientHostError,
        ClientUnknownHost,
        ClientServerGone,
        ClientServerLost
    ];

    public DatabaseEngineType Engine => DatabaseEngineType.MySQL;

    public MigrationErrorKind Classify(Exception ex)
    {
        var underDriver = false;
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is MySqlException mySqlException)
            {
                var kind = KindOf(mySqlException.Number);
                if (kind != MigrationErrorKind.Other)
                {
                    return kind;
                }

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

    private static MigrationErrorKind KindOf(int number)
    {
        return number switch
        {
            (int)MySqlErrorCode.NoSuchTable => MigrationErrorKind.MissingTable,
            (int)MySqlErrorCode.BadFieldError => MigrationErrorKind.MissingColumn,
            _ when ConnectionErrors.Contains(number) => MigrationErrorKind.ConnectionFailure,
            _ => MigrationErrorKind.Other
        };
    }
}
