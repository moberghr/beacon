using System.Data.Common;
using System.Net.Sockets;
using System.Reflection;
using Beacon.Connector.MySql;
using Beacon.Connector.PostgreSql;
using Beacon.Connector.SqlServer;
using Beacon.Core.Data.Enums;
using Beacon.Core.DataMigration;
using Beacon.Tests.Common;
using FluentAssertions;
using MySql.Data.MySqlClient;
using Npgsql;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// Each connector's migration error classifier tells a destination failure by the engine's own code — SQLSTATE or error
/// number — found in the exception or the exceptions it wraps, never by its message: every message here says "does not
/// exist" and "connection", and only the code decides. No database (§4.7).
/// </summary>
[TestFixture]
public class MigrationErrorClassifierTests
{
    private const string MisleadingMessage = "relation does not exist; connection refused";

    [TestCase("42P01", MigrationErrorKind.MissingTable)]
    [TestCase("3F000", MigrationErrorKind.MissingTable)]
    [TestCase("42703", MigrationErrorKind.MissingColumn)]
    [TestCase("08006", MigrationErrorKind.ConnectionFailure)]
    [TestCase("08001", MigrationErrorKind.ConnectionFailure)]
    [TestCase("28P01", MigrationErrorKind.ConnectionFailure)]
    [TestCase("3D000", MigrationErrorKind.ConnectionFailure)]
    [TestCase("53300", MigrationErrorKind.ConnectionFailure)]
    [TestCase("57P01", MigrationErrorKind.ConnectionFailure)]
    [TestCase("23505", MigrationErrorKind.Other)]
    [TestCase("42601", MigrationErrorKind.Other)]
    [TestCase("22P03", MigrationErrorKind.Other)]
    public void PostgreSql_ClassifiesByTheSqlState_AlsoWhenWrapped(string sqlState, MigrationErrorKind expected)
    {
        var classifier = new PostgreSqlMigrationErrorClassifier();
        var error = new PostgresException(MisleadingMessage, "ERROR", "ERROR", sqlState);

        classifier.Engine.Should().Be(DatabaseEngineType.PostgreSQL);
        classifier.Classify(error).Should().Be(expected);
        classifier.Classify(new InvalidOperationException("Failed to execute Insert operation on table 'target'", error)).Should().Be(expected);
    }

    // Npgsql reports a connection it could not make or lost without a server error: a socket or I/O error caused it. A
    // timeout is not a connection failure.
    [Test]
    public void PostgreSql_ADriverFailureCausedByTheNetwork_IsAConnectionFailure()
    {
        var classifier = new PostgreSqlMigrationErrorClassifier();

        classifier.Classify(new NpgsqlException("Failed to connect", new SocketException((int)SocketError.ConnectionRefused))).Should().Be(MigrationErrorKind.ConnectionFailure);
        classifier.Classify(new NpgsqlException("Exception while reading from stream", new IOException("closed"))).Should().Be(MigrationErrorKind.ConnectionFailure);
        classifier.Classify(new NpgsqlException("Exception while reading from stream", new TimeoutException())).Should().Be(MigrationErrorKind.Other);
    }

    [TestCase(208, MigrationErrorKind.MissingTable)]
    [TestCase(207, MigrationErrorKind.MissingColumn)]
    [TestCase(18456, MigrationErrorKind.ConnectionFailure)]
    [TestCase(4060, MigrationErrorKind.ConnectionFailure)]
    [TestCase(53, MigrationErrorKind.ConnectionFailure)]
    [TestCase(10061, MigrationErrorKind.ConnectionFailure)]
    [TestCase(2627, MigrationErrorKind.Other)]
    [TestCase(-2, MigrationErrorKind.Other)]
    [TestCase(4701, MigrationErrorKind.Other)]
    public void SqlServer_ClassifiesByTheErrorNumber_AlsoWhenWrapped(int number, MigrationErrorKind expected)
    {
        var classifier = new SqlServerMigrationErrorClassifier();
        var error = TestSqlServerExceptions.Real(number, MisleadingMessage);

        classifier.Engine.Should().Be(DatabaseEngineType.MSSQL);
        classifier.Classify(error).Should().Be(expected);
        classifier.Classify(new InvalidOperationException("Failed to execute Insert operation on table 'target'", error)).Should().Be(expected);
    }

    [TestCase(1146, MigrationErrorKind.MissingTable)]
    [TestCase(1054, MigrationErrorKind.MissingColumn)]
    [TestCase(1042, MigrationErrorKind.ConnectionFailure)]
    [TestCase(1045, MigrationErrorKind.ConnectionFailure)]
    [TestCase(1040, MigrationErrorKind.ConnectionFailure)]
    [TestCase(2013, MigrationErrorKind.ConnectionFailure)]
    [TestCase(1062, MigrationErrorKind.Other)]
    [TestCase(1064, MigrationErrorKind.Other)]
    public void MySql_ClassifiesByTheErrorNumber_AlsoWhenWrapped(int number, MigrationErrorKind expected)
    {
        var classifier = new MySqlMigrationErrorClassifier();
        var error = MySqlError(number);

        classifier.Engine.Should().Be(DatabaseEngineType.MySQL);
        classifier.Classify(error).Should().Be(expected);
        classifier.Classify(new InvalidOperationException("Failed to execute Insert operation on table 'target'", error)).Should().Be(expected);
    }

    [Test]
    public void MySql_ADriverFailureCausedByTheNetwork_IsAConnectionFailure()
    {
        var classifier = new MySqlMigrationErrorClassifier();

        classifier.Classify(MySqlError(0, new IOException("closed"))).Should().Be(MigrationErrorKind.ConnectionFailure);
        classifier.Classify(MySqlError(0, new TimeoutException())).Should().Be(MigrationErrorKind.Other);
    }

    // Another driver's error, Beacon's own text or a network error no driver reported is never classified, whatever its
    // message or code says.
    [Test]
    public void AnythingButTheEnginesOwnDriverError_IsOther()
    {
        IMigrationErrorClassifier[] classifiers = [new PostgreSqlMigrationErrorClassifier(), new SqlServerMigrationErrorClassifier(), new MySqlMigrationErrorClassifier()];
        Exception[] errors =
        [
            new InvalidOperationException(MisleadingMessage),
            new SocketException((int)SocketError.ConnectionRefused),
            new IOException(MisleadingMessage),
            new CodedDbException(MisleadingMessage, "42P01")
        ];

        foreach (var classifier in classifiers)
        {
            foreach (var error in errors)
            {
                classifier.Classify(error).Should().Be(MigrationErrorKind.Other, $"{classifier.GetType().Name} reads only its driver's codes");
            }
        }

        new PostgreSqlMigrationErrorClassifier().Classify(TestSqlServerExceptions.Real(208, MisleadingMessage)).Should().Be(MigrationErrorKind.Other);
        new SqlServerMigrationErrorClassifier().Classify(new PostgresException(MisleadingMessage, "ERROR", "ERROR", "42P01")).Should().Be(MigrationErrorKind.Other);
        new MySqlMigrationErrorClassifier().Classify(new PostgresException(MisleadingMessage, "ERROR", "ERROR", "42P01")).Should().Be(MigrationErrorKind.Other);
    }

    // MySqlException has no public constructor taking an error number: build one the way the driver does.
    private static MySqlException MySqlError(int number, Exception? inner = null)
    {
        var constructor = typeof(MySqlException)
            .GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .First(x => x.GetParameters()
                .Select(y => y.ParameterType)
                .SequenceEqual([typeof(string), typeof(int), typeof(Exception)]));

        return (MySqlException)constructor.Invoke([MisleadingMessage, number, inner]);
    }

    private sealed class CodedDbException(string message, string sqlState) : DbException(message)
    {
        public override string SqlState => sqlState;
    }
}
