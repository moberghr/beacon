using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.Models.Providers;
using Beacon.Core.Services.Providers;
using Beacon.Core.Services.Security;
using Beacon.Core.Services.Validation;
using Beacon.Tests.Common;
using Beacon.Core.Mcp;

namespace Beacon.Tests.Unit;

/// <summary>
/// Ask-time value grounding (spec item 5). Extraction/sanitising/ranking are pure and exercised
/// directly; the probe path is exercised end-to-end against a mocked <see cref="BeaconContext"/>
/// (async-queryable doubles, no DB — §4.7) and a mocked <see cref="IDataSourceProvider"/>, with the
/// REAL <see cref="SqlReadOnlyAstValidator"/> so a rejected probe proves the read-only gate actually
/// runs (§1.5) rather than merely being wired in.
/// </summary>
[TestFixture]
public class ValueGroundingServiceTests
{
    private const int DataSourceId = 1;
    private const int ProjectId = 3;

    // ---------- ExtractLiterals ----------

    [Test]
    public void ExtractLiterals_QuotedSpan_Extracted()
    {
        var literals = ValueGroundingService.ExtractLiterals("orders that were 'refunded' last week");

        literals.Should().ContainSingle().Which.Should().Be("refunded");
    }

    [Test]
    public void ExtractLiterals_PossessiveApostrophe_DoesNotOpenAQuotedSpan()
    {
        // The apostrophe in "customer's" is glued to a letter, so it is not a quote delimiter; only
        // 'Berlin' is a quoted span. Previously "s orders from" was extracted as a literal and probed.
        var literals = ValueGroundingService.ExtractLiterals("show the customer's orders from 'Berlin'");

        literals.Should().Contain("Berlin");
        literals.Should().NotContain(x => x.StartsWith("s "));
    }

    [Test]
    public void ExtractLiterals_CapitalisedMultiWordRun_ExtractedAsSinglePhrase()
    {
        var literals = ValueGroundingService.ExtractLiterals("show revenue for stores in New York please");

        literals.Should().Contain("New York");
    }

    [Test]
    public void ExtractLiterals_CodeToken_ExtractedRegardlessOfPosition()
    {
        var literals = ValueGroundingService.ExtractLiterals("find SKU123 and ACME-42 in the catalog");

        literals.Should().Contain("SKU123");
        literals.Should().Contain("ACME-42");
    }

    [Test]
    public void ExtractLiterals_StopListedCapitalisedWord_Excluded()
    {
        var literals = ValueGroundingService.ExtractLiterals("revenue by Top region this year");

        literals.Should().NotContain("Top");
    }

    [Test]
    public void ExtractLiterals_SentenceInitialCapitalisedWord_Excluded()
    {
        // "Refunded" is capitalised and not stop-listed, but it starts the sentence — excluded purely
        // by position (distinct from the stop-list rule above).
        var literals = ValueGroundingService.ExtractLiterals("Refunded orders in the last week");

        literals.Should().NotContain("Refunded");
    }

    [Test]
    public void ExtractLiterals_NumbersAndDates_Excluded()
    {
        var literals = ValueGroundingService.ExtractLiterals("orders after 2024-01-01 totaling 500 in count");

        literals.Should().NotContain("2024-01-01");
        literals.Should().NotContain("500");
    }

    [Test]
    public void ExtractLiterals_DisallowedCharset_DroppedNotEscaped()
    {
        var literals = ValueGroundingService.ExtractLiterals("find records for 'abc@def'");

        literals.Should().NotContain(x => x.Contains('@'), "a literal with a disallowed character is dropped, never escaped");
    }

    [Test]
    public void ExtractLiterals_CapsAtFourLiterals()
    {
        var literals = ValueGroundingService.ExtractLiterals(
            "'Alpha' 'Bravo' 'Charlie' 'Delta' 'Echo' 'Foxtrot'");

        literals.Should().HaveCount(4);
    }

    [Test]
    public void ExtractLiterals_BlankQuestion_ReturnsEmpty()
    {
        ValueGroundingService.ExtractLiterals("   ").Should().BeEmpty();
    }

    // ---------- SanitizeLiteral ----------

    [Test]
    public void SanitizeLiteral_DoublesQuotesAndStripsWildcards()
    {
        var sanitized = ValueGroundingService.SanitizeLiteral("O'Brien%_\\[x]");

        sanitized.Should().Be("o''brienx]");
    }

    [Test]
    public void SanitizeLiteral_LowerCasesTheLiteral()
    {
        ValueGroundingService.SanitizeLiteral("REFUNDED").Should().Be("refunded");
    }

    // ---------- BuildProbeSql ----------

    [Test]
    public void BuildProbeSql_SqlServer_UsesTopAndBrackets()
    {
        var sql = ValueGroundingService.BuildProbeSql(Dialect(DatabaseEngineType.MSSQL), "dbo", "Orders", "Status", "refunded");

        sql.Should().Be("SELECT DISTINCT TOP 3 [Status] FROM [dbo].[Orders] WHERE LOWER([Status]) LIKE '%refunded%'");
    }

    [Test]
    public void BuildProbeSql_AzureSynapse_UsesTopAndBrackets()
    {
        var sql = ValueGroundingService.BuildProbeSql(Dialect(DatabaseEngineType.AzureSynapse), "sales", "Facts", "Country", "germany");

        sql.Should().Be("SELECT DISTINCT TOP 3 [Country] FROM [sales].[Facts] WHERE LOWER([Country]) LIKE '%germany%'");
    }

    [Test]
    public void BuildProbeSql_PostgreSql_UsesDoubleQuotesAndLimit()
    {
        var sql = ValueGroundingService.BuildProbeSql(Dialect(DatabaseEngineType.PostgreSQL), "public", "orders", "status", "refunded");

        sql.Should().Be("SELECT DISTINCT \"status\" FROM \"public\".\"orders\" WHERE LOWER(\"status\") LIKE '%refunded%' LIMIT 3");
    }

    [Test]
    public void BuildProbeSql_MySql_UsesBackticksAndLimit()
    {
        var sql = ValueGroundingService.BuildProbeSql(Dialect(DatabaseEngineType.MySQL), "shop", "orders", "status", "refunded");

        // Default MySQL sql_mode reads "status" as a string literal, not an identifier.
        sql.Should().Be("SELECT DISTINCT `status` FROM `shop`.`orders` WHERE LOWER(`status`) LIKE '%refunded%' LIMIT 3");
    }

    // BigQuery and Databricks read a double-quoted name as a string: their probes quote names with backticks.
    [TestCase(DataSourceType.BigQuery)]
    [TestCase(DataSourceType.Databricks)]
    public void BuildProbeSql_Warehouse_UsesBackticksAndLimit(DataSourceType dataSourceType)
    {
        var sql = ValueGroundingService.BuildProbeSql(DataSourceSqlDialect.Of(dataSourceType, null), "sales", "orders", "status", "refunded");

        sql.Should().Be("SELECT DISTINCT `status` FROM `sales`.`orders` WHERE LOWER(`status`) LIKE '%refunded%' LIMIT 3");
    }

    [Test]
    public void BuildProbeSql_SanitisesTheLiteralInsideThePattern()
    {
        var sql = ValueGroundingService.BuildProbeSql(Dialect(DatabaseEngineType.PostgreSQL), "public", "orders", "status", "O'Brien%_");

        sql.Should().Contain("'%o''brien%'");
    }

    [Test]
    public void BuildProbeSql_RejectsIdentifiersWithSpecialCharacters()
    {
        var act = () => ValueGroundingService.BuildProbeSql(Dialect(DatabaseEngineType.PostgreSQL), "public", "orders; DROP TABLE x", "status", "x");

        act.Should().Throw<InvalidOperationException>().WithMessage("*table*");
    }

    // ---------- RankCandidateColumns ----------

    [Test]
    public void RankCandidateColumns_SampleValueHit_RankedFirst()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("notes", "text", false, null, null),
                new ValueGroundingColumn("status", "varchar", false, null, "[\"REFUNDED\",\"PAID\"]")
            })
        };

        var ranked = ValueGroundingService.RankCandidateColumns(tables, "refunded");

        ranked.First().Column.ColumnName.Should().Be("status");
    }

    [Test]
    public void RankCandidateColumns_PreferredColumnName_RankedAheadOfOthers()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("comment", "text", false, null, null),
                new ValueGroundingColumn("country", "varchar", false, null, null)
            })
        };

        var ranked = ValueGroundingService.RankCandidateColumns(tables, "germany");

        ranked.First().Column.ColumnName.Should().Be("country");
    }

    [Test]
    public void RankCandidateColumns_ExcludesPrimaryKeyAndNonStringColumns()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("id", "varchar", true, null, null),
                new ValueGroundingColumn("total", "numeric", false, null, null),
                new ValueGroundingColumn("status", "varchar", false, null, null)
            })
        };

        var ranked = ValueGroundingService.RankCandidateColumns(tables, "refunded");

        ranked.Should().ContainSingle().Which.Column.ColumnName.Should().Be("status");
    }

    // ---------- BuildValueMatchesBlockAsync (end to end) ----------

    [Test]
    public async Task BuildValueMatchesBlockAsync_SampleValueHit_ResolvesWithoutProbing()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("status", "varchar", false, null, "[\"REFUNDED\",\"PAID\"]")
            })
        };

        var provider = new Mock<IDataSourceProvider>();
        var (service, _) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        block.Should().Contain("sales.orders.status = 'REFUNDED'");
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_NoSampleHit_ProbesAndPassesTheReadOnlyGate()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("status", "varchar", false, null, null)
            })
        };

        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult
            {
                Success = true,
                Rows = [new Dictionary<string, object?> { ["status"] = "REFUNDED" }]
            });
        var (service, _) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        // Reaching the provider at all proves the constructed SELECT passed the REAL AST read-only gate.
        block.Should().Contain("sales.orders.status = 'REFUNDED'");
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // A probe reaches the data source with a literal of the question: it is a statement of the call's audit row.
    [Test]
    public async Task EveryProbe_IsRecordedAsAProbeStatement_WithItsRowsAndTables()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) })
        };
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["status"] = "REFUNDED" }] });
        var log = new McpStatementLog();
        var (service, _) = BuildService(provider, statementLog: log);

        await service.BuildValueMatchesBlockAsync(DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        var probe = log.TakeAll().Should().ContainSingle().Subject;
        probe.Should().BeEquivalentTo(new { DataSourceId = (int?)DataSourceId, Purpose = McpStatementPurposes.Probe, RowCount = (int?)1, ErrorClass = (string?)null });
        probe.Sql.Should().Contain("refunded", "the statement as it reached the source; an audit keeps it only while content is retained");
        probe.Tables.Should().Contain("sales.orders");
    }

    // TEST-6: a probe hit that is PII-shaped (an email address) must never reach the rendered block —
    // PiiValueScreen.ContainsPiiValue is applied to probe results the same way it is to sample values.
    [Test]
    public async Task BuildValueMatchesBlockAsync_ProbeReturnsPiiShapedValue_ExcludedFromBlock()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("contact_email", "varchar", false, null, null)
            })
        };

        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult
            {
                Success = true,
                Rows = [new Dictionary<string, object?> { ["contact_email"] = "john.doe@example.com" }]
            });
        var (service, _) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        block.Should().Be("");
    }

    // A column whose values are never read to describe it — a PII name (a banking identifier included), a secret-like
    // name or a financial amount — is neither probed nor matched against its samples; an ordinary column still is.
    [TestCase("iban")]
    [TestCase("customer_oib")]
    [TestCase("account_number")]
    [TestCase("api_key")]
    [TestCase("session_token")]
    [TestCase("current_balance")]
    [TestCase("monthly_salary")]
    public async Task BuildValueMatchesBlockAsync_ExcludedColumnName_IsNeitherProbedNorMatched(string excluded)
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "accounts", new[]
            {
                new ValueGroundingColumn(excluded, "varchar", false, null, "[\"Horvat\"]"),
                new ValueGroundingColumn("branch", "varchar", false, null, null)
            })
        };
        var probes = new List<string>();
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Callback<DataSource, string, Dictionary<string, object?>, CancellationToken>((_, sql, _, _) => probes.Add(sql))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [] });
        var (service, _) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "accounts of 'Horvat'", tables, NewSettings(), CancellationToken.None);

        block.Should().BeEmpty("the stored sample of the excluded column is never matched");
        probes.Should().ContainSingle("only the ordinary column is probed")
            .Which.Should().Contain("\"branch\"").And.NotContain(excluded);
    }

    // A probe hit that looks like a credential never reaches the prompt, like a PII-shaped one.
    [Test]
    public async Task BuildValueMatchesBlockAsync_ProbeReturnsCredentialShapedValue_ExcludedFromBlock()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("reference", "varchar", false, null, null)
            })
        };
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult
            {
                Success = true,
                Rows = [new Dictionary<string, object?> { ["reference"] = $"ACME {TestCredentials.ProviderSecretKey}" }]
            });
        var (service, _) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders for 'ACME'", tables, NewSettings(), CancellationToken.None);

        block.Should().BeEmpty();
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_CapHonoured_StopsProbingAtTheConfiguredMax()
    {
        var tables = new[]
        {
            new ValueGroundingTable("sales", "orders", new[]
            {
                new ValueGroundingColumn("status", "varchar", false, null, null)
            }),
            new ValueGroundingTable("crm", "accounts", new[]
            {
                new ValueGroundingColumn("country", "varchar", false, null, null)
            })
        };

        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["v"] = "X" }] });
        var (service, _) = BuildService(provider);

        var settings = NewSettings();
        settings.ValueGroundingMaxProbes = 1;

        // Two literals, neither resolvable from a sample, each needing its own column probe.
        await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded' in Germany", tables, settings, CancellationToken.None);

        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Once, "only ValueGroundingMaxProbes probes may execute across the whole call");
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_ValueGroundingDisabled_ReturnsEmptyAndNeverTouchesTheDataSource()
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        var (service, factory) = BuildService(provider);

        var settings = NewSettings();
        settings.EnableValueGrounding = false;

        var block = await service.BuildValueMatchesBlockAsync(DataSourceId, ProjectId, "orders that were 'refunded'", tables, settings, CancellationToken.None);

        block.Should().Be("");
        factory.Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_ApiDataSource_ReturnsEmpty()
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        var (service, _) = BuildService(provider, dataSourceType: DataSourceType.Api);

        var block = await service.BuildValueMatchesBlockAsync(DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        block.Should().Be("");
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_NoLiteralsInQuestion_ReturnsEmptyWithoutLoadingTheDataSource()
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        var (service, factory) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(DataSourceId, ProjectId, "how many orders exist", tables, NewSettings(), CancellationToken.None);

        block.Should().Be("");
        factory.Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_ProviderThrows_FailsClosedAndReturnsEmpty()
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("connection lost"));
        var (service, _) = BuildService(provider);

        var act = async () => await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        var block = await act.Should().NotThrowAsync();
        block.Subject.Should().Be("");
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_Cancellation_RethrowsRatherThanSwallowing()
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        var (service, _) = BuildService(provider);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // The literal loop's own ThrowIfCancellationRequested() fires before any probe is attempted —
        // the outer catch must rethrow it rather than swallowing it as a probe-level failure (R11).
        var act = async () => await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_DataSourceTheProjectDoesNotLink_ProbesNothing()
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, "[\"REFUNDED\"]") }) };
        var provider = new Mock<IDataSourceProvider>();
        var (service, _) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId + 1, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        block.Should().BeEmpty("another project's caller gets no values from a data source its project does not link");
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // On MySQL a schema is a database: a probe of a table in a database other than the one the source is configured for is
    // refused by the gate and never sent; the same table in the configured database is probed.
    [TestCase("hr", false)]
    [TestCase("shop", true)]
    public async Task BuildValueMatchesBlockAsync_ATableInAnotherDatabase_IsNeverProbed(string schema, bool probed)
    {
        var tables = new[] { new ValueGroundingTable(schema, "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["status"] = "REFUNDED" }] });
        var (service, _) = BuildService(provider, engine: DatabaseEngineType.MySQL, configuredDatabase: "shop");

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.Is<string>(y => y.Contains($"`{schema}`.`orders`")), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            probed ? Times.Once() : Times.Never());
        if (probed)
        {
            block.Should().Contain("shop.orders.status = 'REFUNDED'");
        }
        else
        {
            block.Should().BeEmpty();
        }
    }

    // BigQuery and Databricks have no engine type and read a double-quoted name as a string: their probes quote names as
    // their own dialects do (backticks), pass the gate and reach the source.
    [TestCase(DataSourceType.BigQuery)]
    [TestCase(DataSourceType.Databricks)]
    public async Task BuildValueMatchesBlockAsync_OnAWarehouse_ProbesWithItsDialectsQuotes(DataSourceType dataSourceType)
    {
        var tables = new[] { new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["status"] = "REFUNDED" }] });
        var (service, _) = BuildService(provider, dataSourceType: dataSourceType);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(
                It.IsAny<DataSource>(),
                It.Is<string>(y => y.StartsWith("SELECT DISTINCT `status` FROM `sales`.`orders` WHERE LOWER(`status`) LIKE '%refunded%' LIMIT 3")),
                It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        block.Should().Contain("sales.orders.status = 'REFUNDED'");
    }

    // A host data source exposes only what the host allows: a probe of a table it does not expose is refused by the gate.
    [Test]
    public async Task BuildValueMatchesBlockAsync_AHostDataSourceTableTheHostDoesNotExpose_IsNeverProbed()
    {
        var tables = new[] { new ValueGroundingTable("public", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }) };
        var provider = new Mock<IDataSourceProvider>();
        var (service, _) = BuildService(provider, hostManagedKey: "host-app");

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", tables, NewSettings(), CancellationToken.None);

        block.Should().BeEmpty();
        provider.Verify(
            x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // Each probe keeps its own timeout, counted from its start: a probe slower than that matches nothing, the others keep
    // their hits.
    [Test]
    public async Task BuildValueMatchesBlockAsync_AProbePastItsOwnTimeout_MatchesNothing_AndTheOtherHitsAreKept()
    {
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.Is<string>(y => y.Contains("\"status\"")), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["status"] = "REFUNDED" }] });
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.Is<string>(y => y.Contains("\"country\"")), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns(async (DataSource _, string _, Dictionary<string, object?> _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);

                return new ProviderQueryResult { Success = true };
            });
        var (service, _) = BuildService(provider, probeTimeout: TimeSpan.FromMilliseconds(300));
        var settings = NewSettings();
        settings.ValueGroundingMaxProbes = 2;

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", TwoTables(), settings, CancellationToken.None);

        block.Should().Contain("sales.orders.status = 'REFUNDED'").And.NotContain("crm.accounts");
    }

    // The timeout is per probe, not shared: probes that run one after another, each within its own timeout, all keep their
    // hits however long they take together, so the same data gives the same block under any load.
    [Test]
    public async Task BuildValueMatchesBlockAsync_ProbesRunOneAfterAnother_EachWithinItsTimeout_AllKeepTheirHits()
    {
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns(async (DataSource _, string sql, Dictionary<string, object?> _, CancellationToken token) =>
            {
                await Task.Delay(200, token);

                return new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["v"] = sql.Contains("\"status\"") ? "REFUNDED" : "refunded late" }] };
            });
        var (service, _) = BuildService(provider, probeTimeout: TimeSpan.FromMilliseconds(300));

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", OneTableTwoColumns(), NewSettings(), CancellationToken.None);

        block.Should().Contain("sales.orders.status = 'REFUNDED'; sales.orders.note = 'refunded late'");
    }

    // A safety net bounds all the probes of one ask together: a probe still running then is cut and matches nothing.
    [Test]
    public async Task BuildValueMatchesBlockAsync_ProbesPastTheSafetyCap_AreCut()
    {
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.Is<string>(y => y.Contains("\"status\"")), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["status"] = "REFUNDED" }] });
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.Is<string>(y => y.Contains("\"country\"")), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns(async (DataSource _, string _, Dictionary<string, object?> _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);

                return new ProviderQueryResult { Success = true };
            });
        var (service, _) = BuildService(provider, probeTimeout: TimeSpan.FromSeconds(30), probeSafetyCap: TimeSpan.FromMilliseconds(300));
        var settings = NewSettings();
        settings.ValueGroundingMaxProbes = 2;
        var started = System.Diagnostics.Stopwatch.StartNew();

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", TwoTables(), settings, CancellationToken.None);

        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the cap cuts the probe long before its own timeout");
        block.Should().Contain("sales.orders.status = 'REFUNDED'").And.NotContain("crm.accounts");
    }

    // Without a free per-key slot the probes run one at a time, as one call's statements always did.
    [Test]
    public async Task BuildValueMatchesBlockAsync_WithoutAFreeSlot_ProbesRunOneAtATime()
    {
        var (provider, mostAtOnce) = SlowProbes();
        var leases = new CountingLeases(available: 0);
        var (service, _) = BuildService(provider, leases: leases);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", OneTableTwoColumns(), NewSettings(), CancellationToken.None);

        mostAtOnce().Should().Be(1);
        block.Should().Contain("sales.orders.status = 'REFUNDED'; sales.orders.note = 'refunded late'");
    }

    // A probe that runs beside the call holds one of the caller's per-key slots, given back when the probes are done; their
    // hits come back in the order the candidates were ranked, whichever probe finishes first.
    [Test]
    public async Task BuildValueMatchesBlockAsync_ProbesRunTogetherOnFreeSlots_AndTheirHitsKeepTheRankedOrder()
    {
        var (provider, mostAtOnce) = SlowProbes();
        var leases = new CountingLeases(available: 5);
        var (service, _) = BuildService(provider, leases: leases);
        var settings = NewSettings();

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", OneTableTwoColumns(), settings, CancellationToken.None);

        mostAtOnce().Should().Be(2);
        leases.Taken.Should().Be(1, "two probes need one slot beside the call's own");
        leases.Limits.Should().AllBeEquivalentTo(settings.MaxConcurrentQueriesPerKey);
        leases.Outstanding.Should().Be(0);
        block.Should().Contain("sales.orders.status = 'REFUNDED'; sales.orders.note = 'refunded late'");
    }

    private static ValueGroundingTable[] TwoTables() =>
    [
        new ValueGroundingTable("sales", "orders", new[] { new ValueGroundingColumn("status", "varchar", false, null, null) }),
        new ValueGroundingTable("crm", "accounts", new[] { new ValueGroundingColumn("country", "varchar", false, null, null) })
    ];

    private static ValueGroundingTable[] OneTableTwoColumns() =>
    [
        new ValueGroundingTable("sales", "orders", new[]
        {
            new ValueGroundingColumn("status", "varchar", false, null, null),
            new ValueGroundingColumn("note", "varchar", false, null, null)
        })
    ];

    // Two probes; the first-ranked column (status) answers last. Reports the most probes that ran at once.
    private static (Mock<IDataSourceProvider> Provider, Func<int> MostAtOnce) SlowProbes()
    {
        var running = 0;
        var mostAtOnce = 0;
        var provider = new Mock<IDataSourceProvider>();
        provider
            .Setup(x => x.ExecuteReadOnlyQueryAsync(It.IsAny<DataSource>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns(async (DataSource _, string sql, Dictionary<string, object?> _, CancellationToken token) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref mostAtOnce, now);
                var isStatus = sql.Contains("\"status\"");
                await Task.Delay(isStatus ? 400 : 50, token);
                Interlocked.Decrement(ref running);

                return new ProviderQueryResult { Success = true, Rows = [new Dictionary<string, object?> { ["v"] = isStatus ? "REFUNDED" : "refunded late" }] };
            });

        return (provider, () => Volatile.Read(ref mostAtOnce));
    }

    private sealed class CountingLeases(int available) : IProbeConcurrencyLeases
    {
        private int _outstanding;

        public int Taken { get; private set; }

        public List<int> Limits { get; } = [];

        public int Outstanding => Volatile.Read(ref _outstanding);

        public IDisposable? TryAcquire(int limit)
        {
            Limits.Add(limit);
            if (Taken >= available)
            {
                return null;
            }

            Taken++;
            Interlocked.Increment(ref _outstanding);

            return new Lease(this);
        }

        private sealed class Lease(CountingLeases owner) : IDisposable
        {
            public void Dispose() => Interlocked.Decrement(ref owner._outstanding);
        }
    }

    [Test]
    public async Task BuildValueMatchesBlockAsync_NoTables_ReturnsEmpty()
    {
        var provider = new Mock<IDataSourceProvider>();
        var (service, factory) = BuildService(provider);

        var block = await service.BuildValueMatchesBlockAsync(
            DataSourceId, ProjectId, "orders that were 'refunded'", [], NewSettings(), CancellationToken.None);

        block.Should().Be("");
        factory.Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- helpers ----------

    private static McpSettingsData NewSettings()
    {
        return new McpSettingsData
        {
            EnableValueGrounding = true,
            ValueGroundingMaxProbes = 12
        };
    }

    private static string? Dialect(DatabaseEngineType engine) => DataSourceSqlDialect.Of(DataSourceType.Database, engine);

    private static (ValueGroundingService Service, Mock<IDbContextFactory<BeaconContext>> Factory) BuildService(
        Mock<IDataSourceProvider> provider,
        DataSourceType dataSourceType = DataSourceType.Database,
        DatabaseEngineType engine = DatabaseEngineType.PostgreSQL,
        string? configuredDatabase = null,
        string? hostManagedKey = null,
        IMcpStatementLog? statementLog = null,
        TimeSpan? probeTimeout = null,
        TimeSpan? probeSafetyCap = null,
        IProbeConcurrencyLeases? leases = null)
    {
        var dataSource = new DataSource
        {
            Id = DataSourceId,
            Name = "ds",
            DataSourceType = dataSourceType,
            EncryptedConnectionData = "encrypted",
            DatabaseEngineType = dataSourceType == DataSourceType.Database ? engine : null,
            HostManagedKey = hostManagedKey
        };

        var context = new ValueGroundingTestContext(
            BuildDbSet(new[] { dataSource }).Object,
            BuildDbSet(new[] { new ProjectDataSource { ProjectId = ProjectId, DataSourceId = DataSourceId } }).Object);

        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(context);

        var providerFactory = new Mock<IDataSourceProviderFactory>();
        providerFactory
            .Setup(x => x.GetProvider(It.IsAny<DataSourceType>()))
            .Returns(provider.Object);

        var service = new ValueGroundingService(
            factory.Object,
            providerFactory.Object,
            TestSqlGate.Create(hostGuard: new Beacon.Core.HostData.HostDataSourceGuard(new TestHostDataSources())),
            TestConfiguredDatabases.Of(configuredDatabase),
            TestRowSecurity.Resolver,
            new QueryGuardrailService(),
            statementLog ?? new McpStatementLog(),
            NullLogger<ValueGroundingService>.Instance,
            leases)
        {
            ProbeTimeout = probeTimeout ?? ValueGroundingService.DefaultProbeTimeout,
            ProbeSafetyCap = probeSafetyCap ?? ValueGroundingService.DefaultProbeSafetyCap
        };

        return (service, factory);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    private static Mock<DbSet<T>> BuildDbSet<T>(IEnumerable<T> data) where T : class
    {
        var queryable = data.AsQueryable();
        var set = new Mock<DbSet<T>>();
        set.As<IAsyncEnumerable<T>>()
            .Setup(x => x.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(() => new TestAsyncEnumerator<T>(data.GetEnumerator()));
        set.As<IQueryable<T>>().Setup(x => x.Provider).Returns(new TestAsyncQueryProvider<T>(queryable.Provider));
        set.As<IQueryable<T>>().Setup(x => x.Expression).Returns(queryable.Expression);
        set.As<IQueryable<T>>().Setup(x => x.ElementType).Returns(queryable.ElementType);
        set.As<IQueryable<T>>().Setup(x => x.GetEnumerator()).Returns(() => data.GetEnumerator());
        return set;
    }

    private sealed class ValueGroundingTestContext : BeaconContext
    {
        private static readonly DbContextOptions<ValueGroundingTestContext> Options =
            new DbContextOptionsBuilder<ValueGroundingTestContext>()
                .UseNpgsql("Host=localhost;Database=unused")
                .UseSnakeCaseNamingConvention()
                .Options;

        private readonly DbSet<DataSource> _dataSources;
        private readonly DbSet<ProjectDataSource> _links;

        public ValueGroundingTestContext(DbSet<DataSource> dataSources, DbSet<ProjectDataSource> links) : base(Options, "beacon")
        {
            _dataSources = dataSources;
            _links = links;
        }

        public override DbSet<TEntity> Set<TEntity>() where TEntity : class
        {
            if (typeof(TEntity) == typeof(DataSource))
            {
                return (DbSet<TEntity>)(object)_dataSources;
            }

            if (typeof(TEntity) == typeof(ProjectDataSource))
            {
                return (DbSet<TEntity>)(object)_links;
            }

            return base.Set<TEntity>();
        }

        public override int SaveChanges() => 0;

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
