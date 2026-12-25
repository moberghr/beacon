using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models.Ai;
using Beacon.Core.Services;
using Beacon.Tests.Common;

namespace Beacon.Tests.Integration;

/// <summary>
/// Verifies that handler LINQ queries translate to valid PostgreSQL SQL via ToQueryString().
/// Catches: unsupported LINQ methods, bad type conversions, provider-specific translation failures.
/// Does NOT catch: data-dependent runtime issues (e.g., Max() on empty sequences).
///
/// Each test mirrors a query from a handler in Beacon.Core/Handlers/.
/// If a handler query changes, the corresponding test should be updated.
/// </summary>
[TestFixture]
public class QueryTranslationTests : QueryTranslationTestBase
{
    // ─── Projects ────────────────────────────────────────────────────

    [Test]
    public void GetProjectsQuery_Translates()
    {
        AssertQueryTranslates(ctx => ctx.Projects
            .Where(p => p.ArchivedTime == null)
            .OrderByDescending(p => p.CreatedTime)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Description,
                DataSourceCount = p.DataSources.Count,
                RepositoryCount = p.Repositories.Count,
                LastScannedRepo = p.Repositories
                    .Where(r => r.LastScanAt != null)
                    .OrderByDescending(r => r.LastScanAt)
                    .Select(r => new { r.LastScanAt, r.ScanStatus })
                    .FirstOrDefault(),
                p.CreatedTime
            }));
    }

    [Test]
    public void GetProjectDetail_ProjectQuery_Translates()
    {
        AssertQueryTranslates(ctx => ctx.Projects
            .Where(p => p.Id == 1 && p.ArchivedTime == null)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Description,
                p.CreatedTime
            }));
    }

    [Test]
    public void GetProjectDetail_DataSourcesQuery_Translates()
    {
        AssertQueryTranslates(ctx => ctx.ProjectDataSources
            .Where(pds => pds.ProjectId == 1)
            .Select(pds => new
            {
                pds.DataSource.Name,
                pds.DataSource.DataSourceType,
                TableCount = ctx.DatabaseMetadata
                    .Count(dm => dm.DataSourceId == pds.DataSourceId && dm.ArchivedTime == null)
            }));
    }

    [Test]
    public void GetProjectDetail_RepositoriesQuery_Translates()
    {
        AssertQueryTranslates(ctx => ctx.GitHubRepositories
            .Where(r => r.ProjectId == 1)
            .Select(r => new
            {
                r.RepositoryUrl,
                r.ScanStatus,
                r.LastScanAt,
                r.TotalReferencesFound
            }));
    }

    // ─── Documentation Editing ───────────────────────────────────────

    [Test]
    public void UpdateDocumentationSection_Query_Translates()
    {
        AssertQueryTranslates(ctx => ctx.ProjectDocumentationSections
            .Where(x => x.Id == 1));
    }

    [Test]
    public void InstructDocumentation_SectionQuery_Translates()
    {
        AssertQueryTranslates(ctx => ctx.ProjectDocumentationSections
            .Where(x => x.Id == 1)
            .Select(x =>
                new
                {
                    x.Id,
                    x.Title,
                    x.Content,
                    x.SectionType,
                    x.Documentation.ProjectId
                }));
    }

    // The sections of retrieved doc chunks (KnowledgeGraphService.GetRelevantDocChunksAsync), inside the project (§1.12).
    [Test]
    public void DocChunkSections_Translates()
    {
        var sectionIds = new List<int> { 1, 2 };

        AssertQueryTranslates(ctx => KnowledgeGraphService.BuildDocChunkSectionsQuery(ctx, 1, sectionIds));

        using var context = NpgsqlTestContext.Create();
        var sql = KnowledgeGraphService.BuildDocChunkSectionsQuery(context, 1, sectionIds).ToQueryString();
        sql.Should().Contain("project_id = @");
    }

    // The projects whose stored documentation holds sections that can list discovered values (the row-data lock's
    // startup warning).
    [Test]
    public void ProjectsWithValueListingDocumentation_Translates()
    {
        var notListingValues = ProjectDocSectionTypes.NotListingValues.ToList();

        AssertQueryTranslates(ctx => ctx.ProjectDocumentationSections
            .Where(x => !notListingValues.Contains(x.SectionType))
            .Select(x => x.Documentation.ProjectId)
            .Distinct()
            .OrderBy(x => x));
    }

    // ─── User management / SSO ───────────────────────────────────────

    [Test]
    public void GetUserByExternalIdAndProviderQuery_Translates()
    {
        const string externalId = "sub-abc-123";
        const string identityProvider = "https://login.example.com/";

        AssertQueryTranslates(ctx => ctx.Users
            .Where(x => x.ExternalId == externalId)
            .Where(x => x.IdentityProvider == identityProvider)
            .Select(x =>
                new
                {
                    x.Id,
                    x.ExternalId,
                    x.IdentityProvider,
                    x.UserName,
                    x.Email,
                    x.IsEnabled,
                    Roles = x.UserRoles.Select(y => y.Role.Name).ToList()
                }));
    }

    [Test]
    public void GetUserByExternalIdAndProviderQuery_WithNullProvider_Translates()
    {
        const string externalId = "guid-internal-user";
        string? identityProvider = null;

        AssertQueryTranslates(ctx => ctx.Users
            .Where(x => x.ExternalId == externalId)
            .Where(x => x.IdentityProvider == identityProvider)
            .Select(x =>
                new
                {
                    x.Id,
                    x.ExternalId,
                    x.IdentityProvider
                }));
    }

    // ─── AiActor service queries ─────────────────────────────────────

    /// <summary>
    /// Mirrors <c>AiActorService.GetPendingPlansAsync</c>. The projection includes a
    /// nested entity reference (<c>p.AiActor.Name</c>) which forces an inner JOIN, and
    /// a client-side method call (<c>CountJsonArrayElements</c>) which EF must lift into
    /// the final client-side projection without breaking server SQL translation.
    /// </summary>
    [Test]
    public void GetPendingPlansAsync_Translates()
    {
        const int actorId = 42;
        var cutoff = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);

        AssertQueryTranslates(ctx => ctx.AiActorPlans
            .Where(p => p.AiActorId == actorId)
            .Where(p => p.Status == AiActorPlanStatus.PendingApproval)
            .Where(p => p.ProposedAt > cutoff)
            .OrderByDescending(p => p.ProposedAt)
            .Select(p =>
                new PendingPlanSummary
                {
                    PlanId = p.Id,
                    ActorId = p.AiActorId,
                    ActorName = p.AiActor.Name,
                    UserInstruction = p.UserInstruction,
                    Analysis = p.Analysis,
                    ActionCount = CountJsonArrayElements(p.ActionsJson),
                    ProposedAt = p.ProposedAt,
                    Version = p.Version,
                    TokensUsed = p.TokensUsed,
                    EstimatedCost = p.EstimatedCost
                }));

        // Sanity check: the produced SQL must reference the joined actor row and the
        // pending-status filter. If either disappears, the handler's behaviour silently
        // changed and the assertion above (translation succeeds) is not enough.
        var sql = Context.AiActorPlans
            .Where(p => p.AiActorId == actorId)
            .Where(p => p.Status == AiActorPlanStatus.PendingApproval)
            .Where(p => p.ProposedAt > cutoff)
            .OrderByDescending(p => p.ProposedAt)
            .Select(p =>
                new
                {
                    p.Id,
                    p.AiActorId,
                    ActorName = p.AiActor.Name,
                    p.ActionsJson,
                    p.ProposedAt
                })
            .ToQueryString();

        Assert.That(sql, Does.Contain("ai_actor"), "expected JOIN onto ai_actor for ActorName projection");
        Assert.That(sql, Does.Contain("ORDER BY"), "expected ORDER BY proposed_at");
        Assert.That(sql, Does.Contain("proposed_at > "), "expected the expiry filter: an expired plan is no longer pending");
    }

    /// <summary>
    /// Mirrors the pending-plan lookup at the end of an AI actor's cycle (<c>AiActorService.SaveCycleAsync</c>): the
    /// newest plan of the actor still pending and not expired, by id only.
    /// </summary>
    [Test]
    public void PendingPlanOfAnActor_Translates()
    {
        const int actorId = 42;
        var cutoff = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);

        var sql = Context.AiActorPlans
            .Where(x => x.AiActorId == actorId)
            .Where(x => x.Status == AiActorPlanStatus.PendingApproval)
            .Where(x => x.ProposedAt > cutoff)
            .OrderByDescending(x => x.ProposedAt)
            .Select(x => (int?)x.Id)
            .Take(1)
            .ToQueryString();

        Assert.That(sql, Does.Contain("a.status = 1"));
        Assert.That(sql, Does.Contain("a.proposed_at > "));
        Assert.That(sql, Does.Contain("LIMIT "));
    }

    /// <summary>
    /// Mirrors <c>AiActorService.GetQueryContextAsync</c>. The EF-translated portion is
    /// <c>Queries.Where(...).Include(Subscriptions).ThenInclude(QueryExecutionHistory).Include(Steps).ToListAsync</c>;
    /// the in-memory shaping into <c>AiActorPrompts.QueryContext</c> happens after the
    /// round-trip. The test guards the server LINQ part — if either Include chain breaks
    /// translation, <c>ToQueryString()</c> throws.
    /// </summary>
    [Test]
    public void GetQueryContextAsync_Translates()
    {
        const int actorId = 7;

        AssertQueryTranslates(ctx => ctx.Queries
            .Where(q => q.AiActorId == actorId)
            .Include(q => q.Subscriptions)
                .ThenInclude(s => s.QueryExecutionHistory)
            .Include(q => q.Steps));
    }

    /// <summary>
    /// Mirrors the smart-context projection in KnowledgeGraphService.GetSmartContextForAskAsync —
    /// nested SchemaColumn construction including the SampleValues / MaxLength columns added for
    /// M-Schema grounding. Guards against the record ctor breaking Npgsql translation.
    /// </summary>
    [Test]
    public void GetSmartContextForAsk_MetadataProjection_Translates()
    {
        const int dataSourceId = 7;

        AssertQueryTranslates(ctx => ctx.DatabaseMetadata
            .Where(m => m.DataSourceId == dataSourceId)
            .OrderBy(m => m.SchemaName).ThenBy(m => m.TableName)
            .Select(m => new
            {
                m.SchemaName,
                m.TableName,
                m.TableDescription,
                Columns = m.Columns.Select(c => new Beacon.AI.Services.Knowledge.SchemaColumn(
                    c.ColumnName, c.DataType, c.IsPrimaryKey, c.IsNullable,
                    c.ForeignKeyTable, c.ForeignKeyColumn, c.Description,
                    c.MaxLength, c.SampleValues
                )).ToList()
            }));
    }

    [Test]
    public void DataSourceKnowledge_SchemaTableCounts_Translates()
    {
        AssertQueryTranslates(ctx => ctx.DatabaseMetadata
            .Where(x => x.DataSourceId == 1)
            .GroupBy(x => x.SchemaName)
            .Select(x => new { SchemaName = x.Key, TableCount = x.Count() }));
    }

    [Test]
    public void DataSourceKnowledge_SchemaQualityAverages_Translates()
    {
        AssertQueryTranslates(ctx => ctx.DataQualityScores
            .Where(x => x.DataSourceId == 1)
            .GroupBy(x => x.SchemaName)
            .Select(x => new
            {
                SchemaName = x.Key,
                AverageScore = x.Average(y => (double?)y.Score),
                ScoreCount = x.Count()
            }));
    }

    [Test]
    public void TablesContext_NameFilterPushdown_Translates()
    {
        var nameList = new List<string> { "orders", "public.users" };

        AssertQueryTranslates(ctx => ctx.DatabaseMetadata
            .Where(m => m.DataSourceId == 1)
            .Where(m => nameList.Contains(m.TableName.ToLower())
                || nameList.Contains((m.SchemaName + "." + m.TableName).ToLower())));
    }

    // ─── Home trends (GetHomeTrendsHandler) ──────────────────────────

    /// <summary>
    /// Mirrors the per-day query-execution GroupBy in <c>GetHomeTrendsHandler</c>
    /// (<c>GroupBy(x => x.CreatedTime.Date)</c>). Grouping on a translated <c>date_trunc</c>-style
    /// key is a common Npgsql translation trap.
    /// </summary>
    [Test]
    public void GetHomeTrends_ExecDailyGroupByDate_Translates()
    {
        var now = DateTime.UtcNow;

        AssertQueryTranslates(ctx => ctx.QueryExecutionHistory
            .Where(x => x.CreatedTime >= now.AddDays(-14))
            .GroupBy(x => x.CreatedTime.Date)
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                }));
    }

    /// <summary>
    /// Mirrors the per-day notification GroupBy in <c>GetHomeTrendsHandler</c>
    /// (<c>GroupBy(x => x.SentAt.Date)</c>).
    /// </summary>
    [Test]
    public void GetHomeTrends_NotifDailyGroupByDate_Translates()
    {
        var now = DateTime.UtcNow;
        var windowStart = now.AddDays(-30);

        AssertQueryTranslates(ctx => ctx.Notifications
            .Where(x => x.SentAt >= windowStart)
            .GroupBy(x => x.SentAt.Date)
            .Select(x =>
                new
                {
                    Date = x.Key,
                    Count = x.Count()
                }));
    }

    // ─── MCP learning stats (GetLearningStatsHandler) ────────────────

    /// <summary>
    /// Mirrors the problem-tables aggregation in <c>GetLearningStatsHandler.GetProblemTablesAsync</c>.
    /// Groups by a nullable <c>TablesUsed</c> column (with a null filter + <c>!</c> key), counts total
    /// and error rows, filters the grouped result by count, and orders by a computed error ratio —
    /// an unusual GROUP BY / HAVING / ORDER BY shape that must survive Npgsql translation.
    /// </summary>
    [Test]
    public void GetLearningStats_ProblemTablesGroupBy_Translates()
    {
        AssertQueryTranslates(ctx => ctx.McpQuerySignals
            .Where(s => s.ProjectId == 1)
            .Where(s => s.TablesUsed != null)
            .GroupBy(s => s.TablesUsed!)
            .Select(g => new
            {
                Tables = g.Key,
                Total = g.Count(),
                Errors = g.Count(s => !s.IsSuccessful)
            })
            .Where(g => g.Total >= 3)
            .OrderByDescending(g => (double)g.Errors / g.Total)
            .Take(10));
    }

    // ─── Data quality overview (GetDataQualityOverviewHandler) ───────

    /// <summary>
    /// Mirrors the enabled-contract counts GroupBy in <c>GetDataQualityOverviewHandler</c>
    /// (<c>GroupBy(c => c.DataSourceId)</c> over enabled contracts).
    /// </summary>
    [Test]
    public void GetDataQualityOverview_ContractCountsGroupBy_Translates()
    {
        AssertQueryTranslates(ctx => ctx.DataContracts
            .Where(c => c.IsEnabled)
            .GroupBy(c => c.DataSourceId)
            .Select(g => new
            {
                DataSourceId = g.Key,
                Count = g.Count()
            }));
    }

    /// <summary>
    /// Mirrors the scores projection in <c>GetDataQualityOverviewHandler</c> that feeds the
    /// in-memory anonymous multi-key GroupBy (<c>new { DataSourceId, DataSourceName }</c>).
    /// The server-side portion is the projection including the joined <c>DataSource.Name</c>;
    /// this guards that the JOIN + projection translate.
    /// </summary>
    [Test]
    public void GetDataQualityOverview_ScoresProjection_Translates()
    {
        AssertQueryTranslates(ctx => ctx.DataQualityScores
            .Where(s => s.DataSourceId == 1)
            .Select(s => new
            {
                s.DataSourceId,
                DataSourceName = s.DataSource.Name,
                s.SchemaName,
                s.TableName,
                s.Score,
                s.EvaluatedAt,
                s.TrendDirection,
                s.PreviousScore,
                s.Id
            }));
    }

    // ─── Data-contract CustomSql checks (Create/Update/DeleteDataContractHandler) ───

    /// <summary>
    /// Mirrors the CustomSql check in <c>UpdateDataContractHandler</c> (before its transaction) and
    /// <c>DeleteDataContractHandler</c> (<c>AnyAsync</c> over the contract's CustomSql rules): the enum comparison must
    /// translate.
    /// </summary>
    [Test]
    public void UpdateDataContract_ExistingCustomSqlRules_Translates()
    {
        AssertQueryTranslates(ctx => ctx.DataContractRules
            .Where(x => x.DataContractId == 1)
            .Where(x => x.RuleType == DataContractRuleType.CustomSql));
    }

    // ─── Project search (KnowledgeGraphService.SearchProjectAsync) ───

    /// <summary>
    /// Translates the REAL table sub-query of <c>KnowledgeGraphService.SearchProjectAsync</c>
    /// (via the extracted <c>BuildMatchingTablesQuery</c>) and guards its deterministic
    /// ORDER BY hits, schema_name, table_name, data_source_id, id — the trailing unique keys stop
    /// same-named tables from different data sources reshuffling/dropping between pages.
    /// </summary>
    [Test]
    public void SearchProjectTablesOrdering_Translates()
    {
        var dsIds = new List<int> { 1, 2 };

        AssertQueryTranslates(ctx => Beacon.AI.Services.Knowledge.KnowledgeGraphService
            .BuildMatchingTablesQuery(ctx, dsIds, ["order"], 20));

        var sql = Beacon.AI.Services.Knowledge.KnowledgeGraphService
            .BuildMatchingTablesQuery(Context, dsIds, ["order"], 20)
            .ToQueryString();

        Assert.That(sql, Does.Contain("ORDER BY"), "expected deterministic ordering on the table sub-query");
        var orderBy = FinalOrderByLine(sql);
        Assert.That(orderBy, Does.Contain("schema_name"));
        Assert.That(orderBy, Does.Contain("table_name"));
        Assert.That(orderBy, Does.Contain("data_source_id"));
        Assert.That(orderBy.IndexOf("schema_name", StringComparison.Ordinal),
            Is.LessThan(orderBy.IndexOf("table_name", StringComparison.Ordinal)),
            "schema_name must be the primary sort key");
        Assert.That(orderBy.IndexOf("table_name", StringComparison.Ordinal),
            Is.LessThan(orderBy.IndexOf("data_source_id", StringComparison.Ordinal)),
            "table_name must sort before data_source_id");

        // The snake_case Npgsql provider emits the PK unquoted and alias-qualified (e.g. "d1.id"),
        // so assert on the final ORDER BY line: data_source_id immediately followed by the PK as
        // the last sort key.
        Assert.That(FinalOrderByLine(sql), Does.Match(@"data_source_id, \w+\.id$"),
            "data_source_id must sort before the unique PK, and the PK must be the final sort key");
    }

    /// <summary>
    /// Translates the REAL column sub-query of <c>KnowledgeGraphService.SearchProjectAsync</c>
    /// (via <c>BuildMatchingColumnsQuery</c>) and guards its deterministic
    /// ORDER BY hits, schema_name, table_name, column_name, data_source_id, id — the trailing unique
    /// keys stop same-named columns from different data sources reshuffling/dropping between pages.
    /// </summary>
    [Test]
    public void SearchProjectColumnsOrdering_Translates()
    {
        var dsIds = new List<int> { 1, 2 };

        AssertQueryTranslates(ctx => Beacon.AI.Services.Knowledge.KnowledgeGraphService
            .BuildMatchingColumnsQuery(ctx, dsIds, ["order"], 20));

        var sql = Beacon.AI.Services.Knowledge.KnowledgeGraphService
            .BuildMatchingColumnsQuery(Context, dsIds, ["order"], 20)
            .ToQueryString();

        Assert.That(sql, Does.Contain("ORDER BY"), "expected deterministic ordering on the column sub-query");
        var orderBy = FinalOrderByLine(sql);
        Assert.That(orderBy, Does.Contain("schema_name"));
        Assert.That(orderBy, Does.Contain("table_name"));
        Assert.That(orderBy, Does.Contain("column_name"));
        Assert.That(orderBy, Does.Contain("data_source_id"));
        Assert.That(orderBy.IndexOf("schema_name", StringComparison.Ordinal),
            Is.LessThan(orderBy.IndexOf("table_name", StringComparison.Ordinal)),
            "schema_name must sort before table_name");
        Assert.That(orderBy.IndexOf("table_name", StringComparison.Ordinal),
            Is.LessThan(orderBy.IndexOf("column_name", StringComparison.Ordinal)),
            "table_name must sort before column_name");
        Assert.That(orderBy.IndexOf("column_name", StringComparison.Ordinal),
            Is.LessThan(orderBy.IndexOf("data_source_id", StringComparison.Ordinal)),
            "column_name must sort before data_source_id");

        // The snake_case Npgsql provider emits the PK unquoted and alias-qualified (e.g. "d1.id"),
        // so assert on the final ORDER BY line: data_source_id immediately followed by the PK as
        // the last sort key.
        Assert.That(FinalOrderByLine(sql), Does.Match(@"data_source_id, \w+\.id$"),
            "data_source_id must sort before the unique PK, and the PK must be the final sort key");
    }

    /// <summary>
    /// Translates the REAL documentation sub-query of <c>KnowledgeGraphService.SearchProjectAsync</c>
    /// (via <c>BuildDocSectionsQuery</c>) and guards its deterministic ORDER BY title, id — the
    /// trailing PK stops same-titled sections reshuffling/dropping between pages.
    /// </summary>
    [Test]
    public void SearchProjectDocSectionsOrdering_Translates()
    {
        AssertQueryTranslates(ctx => Beacon.AI.Services.Knowledge.KnowledgeGraphService
            .BuildDocSectionsQuery(ctx, 1, ["revenue"], 10));

        var sql = Beacon.AI.Services.Knowledge.KnowledgeGraphService
            .BuildDocSectionsQuery(Context, 1, ["revenue"], 10)
            .ToQueryString();

        Assert.That(sql, Does.Contain("ORDER BY"), "expected deterministic ordering on the documentation sub-query");
        var orderBy = sql[sql.IndexOf("ORDER BY", StringComparison.Ordinal)..];
        Assert.That(orderBy, Does.Contain("title"));

        // The snake_case Npgsql provider emits the PK unquoted and alias-qualified (e.g. "d.id"),
        // so assert on the final ORDER BY line: title immediately followed by the PK as the last
        // sort key.
        Assert.That(FinalOrderByLine(sql), Does.Match(@"title, \w+\.id$"),
            "title must sort before the unique PK, and the PK must be the final sort key");
    }

    // The outermost ORDER BY clause of the generated SQL, cut at its end-of-line — the ordering the
    // database actually applies to the returned page.
    private static string FinalOrderByLine(string sql)
    {
        var start = sql.LastIndexOf("ORDER BY", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), "expected an ORDER BY clause");

        var end = sql.IndexOf('\n', start);
        return end < 0 ? sql[start..] : sql[start..end];
    }

    private static int CountJsonArrayElements(string json)
    {
        // Mirrors the private helper in AiActorService. EF Core treats this as a
        // client-evaluated call in the final projection — translation must still
        // succeed for the server-side columns it references.
        return string.IsNullOrEmpty(json) ? 0 : 1;
    }

}
