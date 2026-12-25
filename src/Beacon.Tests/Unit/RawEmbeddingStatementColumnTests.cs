using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Core.Services.Metadata;
using Beacon.Core.Services.Security;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// The PostgreSQL nearest-neighbour statements materialize <see cref="McpEmbedding"/> from raw SQL, and EF refuses a result
/// without every mapped column; the callers then fall back, so the vector arm finds nothing. Each scope's statement, as the
/// service sends it, must select exactly the columns the entity maps. Nothing reaches a database (§4.7).
/// </summary>
[TestFixture]
public class RawEmbeddingStatementColumnTests
{
    private const int ProjectId = 41;
    private const int DataSourceId = 7;

    [Test]
    public async Task DataSourceScope_SelectsEveryMappedColumn()
    {
        var capture = new SqlCapture();
        var service = Service(capture);
        await using var context = await capture.Factory().CreateDbContextAsync();

        await service.ApplyProjectSemanticFusionAsync(context, [], "orders", ProjectId, [DataSourceId], DocumentAudienceScope.Project, maxResults: 5, CancellationToken.None);

        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("data_source_id = ANY(").And.NotContain("project_id = @");
        AssertSelectsEveryMappedColumn(sql);
    }

    [Test]
    public async Task DataSourceAndProjectScope_SelectsEveryMappedColumn()
    {
        var capture = new SqlCapture().ThenNoRows();

        await Service(capture).GetRelevantPatternsAsync(DataSourceId, ProjectId, ["public.orders"], "how many orders?");

        capture.Commands.Should().HaveCount(2, "the pattern bank, then the nearest-neighbour statement");
        capture.Commands[1].Should().Contain("data_source_id = ANY(").And.Contain("project_id = @");
        AssertSelectsEveryMappedColumn(capture.Commands[1]);
    }

    [Test]
    public async Task ProjectScope_SelectsEveryMappedColumn_ForEveryAudience([Values] DocumentAudience audience)
    {
        var capture = new SqlCapture();

        await Service(capture).GetRelevantDocChunksAsync(ProjectId, "quarterly close", DocumentAudienceScope.Of(audience), topK: 3);

        var sql = capture.Commands.Should().ContainSingle().Subject;
        sql.Should().Contain("project_id = @").And.NotContain("data_source_id = ANY(");
        AssertSelectsEveryMappedColumn(sql);
    }

    // The retrieval of the row-data lock reads more rows than it returns, so on PostgreSQL it ranks the project's served
    // chunks exactly (an index scan would hand back too few of them), with the served condition in the statement itself.
    // The limit is the bounded number of candidates, never the whole project. The plain retrieval's statement is unchanged.
    [Test]
    public async Task ProjectScope_WithoutListedValues_IsAnExactSearchOverTheServedChunks_ForEveryAudience([Values] DocumentAudience audience)
    {
        var plain = new SqlCapture();
        var locked = new SqlCapture();

        await Service(plain).GetRelevantDocChunksAsync(ProjectId, "quarterly close", DocumentAudienceScope.Of(audience), topK: 3);
        await Service(locked).GetRelevantDocChunksWithoutListedValuesAsync(ProjectId, "quarterly close", DocumentAudienceScope.Of(audience), topK: 3);

        var sql = locked.Commands.Should().ContainSingle().Subject;
        AssertSelectsEveryMappedColumn(sql);
        sql.Should().Contain("project_id = @").And.NotContain("data_source_id = ANY(");
        sql.Should().MatchRegex(@"ORDER BY \(embedding <=> @\w+::vector\(384\)\) \+ 0\s+LIMIT @\w+\s*$", "sorted by an expression the index cannot answer");
        sql.Should().MatchRegex(@"WHERE c\.id = mcp_embeddings\.owner_id\s+AND c\.project_id = @\w+", "the chunk itself is the project's, whatever its vector's row says");
        sql.Should().Contain("FROM mcp_doc_chunks c").And.Contain("c.source_section_id = 0").And.Contain("d.archived_time IS NULL")
            .And.Contain("s.disabled_time IS NULL").And.Contain("s.audience = ANY(").And.Contain("d.host_audience = ANY(");
        locked.CommandParameters[0].Values.OfType<int>().Should().Contain(KnowledgeGraphService.WithoutListedValuesCandidates(3));

        var plainSql = plain.Commands.Should().ContainSingle().Subject;
        if (audience == DocumentAudience.Project)
        {
            plainSql.Should().MatchRegex(@"ORDER BY embedding <=> @\w+::vector\(384\)\s+LIMIT @\w+\s*$", "without the lock the statement is the indexed one, as before");
            plain.CommandParameters[0].Values.OfType<int>().Should().NotContain(KnowledgeGraphService.WithoutListedValuesCandidates(3));
            sql.Should().Contain("c.imported_document_id IS NULL");
            return;
        }

        sql.Should().Be(plainSql, "a narrow audience's search is exact already");
    }

    private static void AssertSelectsEveryMappedColumn(string sql)
    {
        var select = Regex.Match(sql, @"^\s*SELECT\s+(?<columns>[\w\s,]+?)\s+FROM\s+mcp_embeddings\b", RegexOptions.None, TimeSpan.FromSeconds(1));
        select.Success.Should().BeTrue("the statement reads mcp_embeddings with a plain column list");
        var selected = select.Groups["columns"].Value.Split(',', StringSplitOptions.TrimEntries);

        using var context = NpgsqlTestContext.Create();
        var mapped = context.Model.FindEntityType(typeof(McpEmbedding))!
            .GetProperties()
            .Select(x => x.GetColumnName())
            .ToList();

        selected.Should().BeEquivalentTo(mapped, "EF refuses a raw result without every mapped column");
    }

    private static KnowledgeGraphService Service(SqlCapture capture)
    {
        var settings = SettingsProviderMock.Create(new McpSettingsData { EnableSemanticRetrieval = true });

        return new KnowledgeGraphService(
            capture.Factory(),
            settings.Object,
            SettingsProviderMock.Unshared(settings.Object),
            new FakeEmbeddingService(),
            Mock.Of<ISchemaGraphService>(),
            Mock.Of<IValueGroundingService>(),
            TestConfiguredDatabases.None,
            new QueryGuardrailService(),
            NullLogger<KnowledgeGraphService>.Instance);
    }
}
