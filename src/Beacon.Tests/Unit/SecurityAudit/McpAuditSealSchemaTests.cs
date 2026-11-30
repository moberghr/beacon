using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NUnit.Framework;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Interceptors;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Telemetry;
using Beacon.MCP.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.SecurityAudit;

/// <summary>
/// An MCP audit row is never lost on a schema the seal migration has not reached: the seal columns are found missing (the
/// table reads, they do not), and the row and its statements are written without them in one transaction, on either
/// provider. On a schema with the seal columns that the call-info migration has not reached, the row is written without its
/// call info, sealed under the first seal version, and verifies intact. When every column is there, a failed write stays a
/// failed write.
/// </summary>
[TestFixture]
public class McpAuditSealSchemaTests
{
    [TestCase(false, "INSERT INTO beacon.mcp_audit_logs (", " RETURNING id AS \"Value\"", new[] { "hmac", "audit_guid", "seal_version", "caller_name", "client_name", "client_version", "http_status_code", "response_bytes" })]
    [TestCase(true, "INSERT INTO [beacon].[McpAuditLogs] (", " OUTPUT INSERTED.[Id] AS [Value] VALUES (", new[] { "[Hmac]", "[AuditGuid]", "[SealVersion]", "[HmacKeyId]", "[CallerName]", "[ClientName]", "[ClientVersion]", "[HttpStatusCode]", "[ResponseBytes]" })]
    public void TheRowInsertWithoutTheSeal_Translates(bool sqlServer, string start, string returning, string[] absent)
    {
        using var context = sqlServer ? (Core.Data.BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var row = SealedRow();

        var (sql, parameters) = McpAuditSealSchema.Insert(context, row, null);

        sql.Should().StartWith(start).And.Contain(returning).And.NotContainAny(absent);
        parameters.Should().HaveCount(sql.Count(x => x == '@'));
        parameters.Cast<System.Data.Common.DbParameter>().Select(x => x.Value).Should().Contain("query");
    }

    [TestCase(false, "INSERT INTO beacon.mcp_audit_logs (", new[] { "hmac", "hmac_key_id", "audit_guid", "seal_version" }, new[] { "caller_name", "client_name", "client_version", "http_status_code", "response_bytes" })]
    [TestCase(true, "INSERT INTO [beacon].[McpAuditLogs] (", new[] { "[Hmac]", "[HmacKeyId]", "[AuditGuid]", "[SealVersion]" }, new[] { "[CallerName]", "[ClientName]", "[ClientVersion]", "[HttpStatusCode]", "[ResponseBytes]" })]
    public void TheRowInsertWithTheSealAndWithoutTheCallInfo_Translates(bool sqlServer, string start, string[] present, string[] absent)
    {
        using var context = sqlServer ? (Core.Data.BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var row = SealedRow();

        var (sql, parameters) = McpAuditSealSchema.Insert(context, row, null, withSeal: true);

        sql.Should().StartWith(start).And.ContainAll(present).And.NotContainAny(absent);
        parameters.Should().HaveCount(sql.Count(x => x == '@'));
        parameters.Cast<System.Data.Common.DbParameter>().Select(x => x.Value).Should().Contain(row.Hmac!);
    }

    [TestCase(false, "INSERT INTO beacon.mcp_audit_statements (", "mcp_audit_log_id")]
    [TestCase(true, "INSERT INTO [beacon].[McpAuditStatements] (", "[McpAuditLogId]")]
    public void TheStatementInsert_NamesItsRow_Translates(bool sqlServer, string start, string foreignKey)
    {
        using var context = sqlServer ? (Core.Data.BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var (sql, parameters) = McpAuditSealSchema.Insert(context, SealedRow().Statements[0], 7);

        sql.Should().StartWith(start).And.Contain(foreignKey).And.NotContain("RETURNING").And.NotContain("OUTPUT");
        parameters.Cast<System.Data.Common.DbParameter>().Select(x => x.Value).Should().Contain(7).And.Contain("SELECT 1");
    }

    [Test]
    public async Task TheSealColumns_AreMissing_WhenTheTableReadsAndTheyDoNot()
    {
        var present = new SqlCapture().ThenNoRows().ThenNoRows();
        var missing = new SqlCapture().ThenNoRows().ThenThrow(UndefinedColumn());
        var noTable = new SqlCapture().ThenThrow(new PostgresException("relation does not exist", "ERROR", "ERROR", "42P01"));

        (await Schema(present).SealColumnsMissingAsync(CancellationToken.None)).Should().BeFalse();
        (await Schema(missing).SealColumnsMissingAsync(CancellationToken.None)).Should().BeTrue();
        (await Schema(noTable).SealColumnsMissingAsync(CancellationToken.None)).Should().BeNull();
        missing.Commands[1].Should().Contain("hmac");
    }

    [Test]
    public async Task TheCallInfoColumns_AreMissing_WhenTheSealColumnsReadAndTheyDoNot()
    {
        var present = new SqlCapture().ThenNoRows().ThenNoRows();
        var missing = new SqlCapture().ThenNoRows().ThenThrow(UndefinedColumn());
        var noSeal = new SqlCapture().ThenThrow(UndefinedColumn());

        (await Schema(present).CallInfoColumnsMissingAsync(CancellationToken.None)).Should().BeFalse();
        (await Schema(missing).CallInfoColumnsMissingAsync(CancellationToken.None)).Should().BeTrue();
        (await Schema(noSeal).CallInfoColumnsMissingAsync(CancellationToken.None)).Should().BeNull("a schema without the seal columns is the seal fallback's");
        missing.Commands[0].Should().Contain("hmac").And.NotContain("caller_name");
        missing.Commands[1].Should().Contain("caller_name").And.Contain("response_bytes");
    }

    [Test]
    public async Task ARowWrittenWithoutItsCallInfo_IsSealedUnderTheFirstVersion_AndVerifiesIntact()
    {
        var capture = new SqlCapture().ThenScalar(7).ThenRowsAffected(1);
        var row = SealedRow();
        row.CallerName = "routine-runner";
        row.HttpStatusCode = 200;
        row.ResponseBytes = 64;
        McpAuditSeal.Seal(row, SecurityAuditTestKit.Integrity);
        var guid = row.AuditGuid;

        var id = await Schema(capture).WriteWithoutCallInfoAsync(row, CancellationToken.None);

        id.Should().Be(7);
        capture.Timeline.Should().HaveCount(4);
        capture.Timeline[0].Should().Be(SqlCapture.TransactionBegun);
        capture.Timeline[1].Should().StartWith("INSERT INTO beacon.mcp_audit_logs").And.Contain("hmac").And.NotContain("caller_name").And.NotContain("http_status_code");
        capture.Timeline[2].Should().StartWith("INSERT INTO beacon.mcp_audit_statements");
        capture.Timeline[3].Should().Be(SqlCapture.TransactionCommitted);
        row.Should().BeEquivalentTo(
            new { SealVersion = McpAuditSeal.FirstVersion, AuditGuid = guid, CallerName = (string?)null, HttpStatusCode = (int?)null, ResponseBytes = (int?)null },
            x => x.ExcludingMissingMembers());
        capture.CommandParameters[0].Values.Should().Contain(row.Hmac!).And.Contain(McpAuditSeal.FirstVersion);
        McpAuditSeal.Verify(row, row.Statements, SecurityAuditTestKit.Integrity).Should().Be(SecurityAuditVerdicts.Intact);
    }

    [Test]
    public async Task ARowWrittenWithoutItsSeal_KeepsItsStatements_InOneTransaction()
    {
        var capture = new SqlCapture().ThenScalar(7).ThenRowsAffected(1);
        var row = SealedRow();

        var id = await Schema(capture).WriteWithoutSealAsync(row, CancellationToken.None);

        id.Should().Be(7);
        capture.Timeline.Should().HaveCount(4);
        capture.Timeline[0].Should().Be(SqlCapture.TransactionBegun);
        capture.Timeline[1].Should().StartWith("INSERT INTO beacon.mcp_audit_logs").And.NotContain("hmac");
        capture.Timeline[2].Should().StartWith("INSERT INTO beacon.mcp_audit_statements");
        capture.Timeline[3].Should().Be(SqlCapture.TransactionCommitted);
        capture.CommandParameters[1].Values.Should().Contain(7);
    }

    [Test]
    public async Task AnAuditWrite_OnASchemaWithoutTheSealColumns_IsWrittenWithoutTheSeal_NeverLost()
    {
        var capture = new SqlCapture()
            .ThenThrow(UndefinedColumn())
            .ThenNoRows()
            .ThenThrow(UndefinedColumn())
            .ThenScalar(7)
            .ThenRowsAffected(1);
        var outcome = new McpAuditOutcome();

        await Service(capture, outcome).LogToolCallAsync(1, "query", "{}", 2, 3, 10, 1, null, ct: CancellationToken.None);

        outcome.Should().BeEquivalentTo(new { Written = true, Failed = false });
        capture.Commands.Should().HaveCount(5);
        capture.Commands[3].Should().StartWith("INSERT INTO beacon.mcp_audit_logs").And.NotContain("hmac");
    }

    [Test]
    public async Task AnAuditWrite_OnASchemaWithoutTheCallInfoColumns_IsWrittenWithoutItsCallInfo_NeverLost()
    {
        var capture = new SqlCapture()
            .ThenThrow(UndefinedColumn())
            .ThenNoRows()
            .ThenNoRows()
            .ThenNoRows()
            .ThenThrow(UndefinedColumn())
            .ThenScalar(7)
            .ThenRowsAffected(1);
        var outcome = new McpAuditOutcome();

        await Service(capture, outcome).LogToolCallAsync(1, "query", "{}", 2, 3, 10, 1, null, ct: CancellationToken.None, httpStatusCode: 200, responseBytes: 64);

        outcome.Should().BeEquivalentTo(new { Written = true, Failed = false });
        capture.Commands.Should().HaveCount(7, "the failed write, the seal columns found, the call-info columns found missing, then the row and its statement");
        capture.Commands[5].Should().StartWith("INSERT INTO beacon.mcp_audit_logs").And.Contain("hmac").And.NotContain("http_status_code");
    }

    [Test]
    public async Task AFailedAuditWrite_WithTheSealAndCallInfoColumnsInPlace_StaysFailed()
    {
        var capture = new SqlCapture()
            .ThenThrow(new PostgresException("duplicate key", "ERROR", "ERROR", "23505"))
            .ThenNoRows()
            .ThenNoRows()
            .ThenNoRows()
            .ThenNoRows();
        var outcome = new McpAuditOutcome();

        await Service(capture, outcome).LogToolCallAsync(1, "query", "{}", 2, 3, 10, 1, null, ct: CancellationToken.None);

        outcome.Should().BeEquivalentTo(new { Written = false, Failed = true });
        capture.Commands.Should().HaveCount(5, "the failed write, then the four reads that find the seal and call-info columns there");
    }

    private static McpAuditService Service(SqlCapture capture, McpAuditOutcome outcome)
    {
        var factory = capture.Factory(new SecurityAuditInterceptor(SecurityAuditTestKit.Integrity, NullLoggerFactory.Instance));
        var statementLog = new McpStatementLog();
        statementLog.Record(new McpStatement(2, McpStatementPurposes.Initial, "SELECT 1", ["orders"], 1, 5, null));

        return new McpAuditService(
            factory,
            SettingsProviderMock.Create().Object,
            new HttpContextAccessor(),
            Options.Create(new McpDeploymentOptions()),
            NullLogger<McpAuditService>.Instance,
            outcome,
            Options.Create(new BeaconTelemetryOptions()),
            NullLoggerFactory.Instance,
            TestMcpAudit.ContentHasher,
            statementLog,
            new McpAuditSealSchema(factory, SecurityAuditTestKit.Integrity));
    }

    private static McpAuditSealSchema Schema(SqlCapture capture)
    {
        return new McpAuditSealSchema(capture.Factory(), SecurityAuditTestKit.Integrity);
    }

    private static PostgresException UndefinedColumn()
    {
        return new PostgresException("column does not exist", "ERROR", "ERROR", "42703");
    }

    private static McpAuditLog SealedRow()
    {
        var row = new McpAuditLog
        {
            CreatedTime = new DateTime(2026, 10, 24, 9, 0, 0, DateTimeKind.Utc),
            UserId = 3,
            Tool = "query",
            ProjectId = 42,
            ExecutionTimeMs = 10,
            Statements =
            [
                new McpAuditStatement { CreatedTime = new DateTime(2026, 10, 24, 9, 0, 0, DateTimeKind.Utc), ProjectId = 42, Purpose = McpStatementPurposes.Initial, Sql = "SELECT 1", RowCount = 1 }
            ]
        };
        McpAuditSeal.Seal(row, SecurityAuditTestKit.Integrity);

        return row;
    }
}
