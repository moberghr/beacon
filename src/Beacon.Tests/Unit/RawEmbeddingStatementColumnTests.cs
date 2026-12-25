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
