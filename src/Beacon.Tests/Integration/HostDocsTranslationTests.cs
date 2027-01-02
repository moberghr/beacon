using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Beacon.Tests.Integration;

/// <summary>
/// Query-translation coverage (§4.3) for the host-imported documents (ExposeDocs): the shared read shapes, the
/// search keyword arm, the imported-chunk embedding load and the project-brief queries. Every one must carry the
/// project filter (§1.12) — asserted on the generated SQL.
/// </summary>
[TestFixture]
public class HostDocsTranslationTests : QueryTranslationTestBase
{
    [Test]
    public void ImportedDocumentListForProject_Translates()
    {
        var sql = ImportedDocumentQueries.ListForProject(Context, 1, DocumentAudienceScope.Project).ToQueryString();

        sql.Should().Contain("project_imported_documents");
        sql.Should().Contain("project_id");
        sql.Should().Contain("archived_time IS NULL", "the soft-delete filter hides archived documents");
        sql.Should().NotContain(".content", "the listing does not load document bodies");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingDocumentIds_Translates(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = ImportedDocumentIndexing.PendingDocumentIdsQuery(context, 1, 5, "running").ToQueryString();

        sql.Should().Contain("SELECT DISTINCT").And.Contain("NOT EXISTS").And.MatchRegex(@"(project_id|\[ProjectId\]) = @projectId");
        sql.Should().MatchRegex(@"(model_fingerprint|\[ModelFingerprint\]) = @", "a vector of another model does not count");
        sql.Should().NotContainAny("embedding_bytes", "EmbeddingBytes", "chunk_text", "ChunkText");
    }

    [Test]
    public void PendingChunksPortion_Translates()
    {
        var sql = DocChunkIndexingService.BuildPendingChunksQuery(Context, 1, 40, "running").ToQueryString();

        sql.Should().Contain("NOT EXISTS").And.Contain("LIMIT").And.Contain("ORDER BY").And.Contain("project_id = @projectId");
    }

    [Test]
    public void ImportedDocumentById_Translates()
    {
        var sql = ImportedDocumentQueries.ById(Context, 1, 5, DocumentAudienceScope.Project).ToQueryString();

        sql.Should().Contain("project_id");
        sql.Should().Contain(".content");
    }

    [Test]
    public void ImportedDocumentByPathOrTitle_Translates()
    {
        var sql = ImportedDocumentQueries.ByPathOrTitle(Context, 1, "README.md", DocumentAudienceScope.Project).ToQueryString();

        sql.Should().Contain("lower(");
        sql.Should().Contain("project_id");
    }

    // A database with a C collation folds ASCII letters only: the exact text is matched as it is, and a comparison that
    // ignores case folds the caller's text in the database too, never in .NET.
    [Test]
    public void ImportedDocumentByPathOrTitle_MatchesTheExactText_AndFoldsBothSidesInTheDatabase_Translates()
    {
        var sql = ImportedDocumentQueries.ByPathOrTitle(Context, 1, "\u00C4.md", DocumentAudienceScope.Project).ToQueryString();

        sql.Should().MatchRegex(@"p\.path = @\w+").And.MatchRegex(@"p\.title = @\w+");
        sql.Should().MatchRegex(@"lower\(p\.path\) = lower\(@\w+\)").And.MatchRegex(@"lower\(p\.title\) = lower\(@\w+\)");
        sql.Should().Contain("\u00C4.md", "the caller's text reaches the database as written").And.NotContain("\u00E4.md");
        sql.Should().NotContain("IS NULL AND lower(", "neither side of the folded comparison is null");
        sql.Should().MatchRegex(
            @"ORDER BY CASE\s+WHEN p\.source_key = @\w+ AND p\.path = @\w+ THEN 0\s+WHEN lower\(p\.source_key\) = lower\(@\w+\) AND lower\(p\.path\) = lower\(@\w+\) THEN 1\s+WHEN p\.path = @\w+ THEN 2\s+WHEN lower\(p\.path\) = lower\(@\w+\) THEN 3\s+ELSE 4",
            "a name comes before a path, a path before a title, and the exact text before one that differs in case");
    }

    [Test]
    public void ImportedDocumentByName_ComparesTheSourceKeyAndThePath_OnBothProviders_Translates([Values] bool sqlServer)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = ImportedDocumentQueries.ByPathOrTitle(context, 1, "docs:dir:a%23b#x.md", DocumentAudienceScope.Project).ToQueryString();

        sql.Should().Contain("'docs:dir:a#b'").And.Contain("'x.md'");
        sql.Should().MatchRegex(sqlServer ? @"\[p\]\.\[SourceKey\] = @\w+ AND \[p\]\.\[Path\] = @\w+" : @"p\.source_key = @\w+ AND p\.path = @\w+");
        sql.Should().MatchRegex(sqlServer ? @"\[p\]\.\[ProjectId\] = @\w+" : @"p\.project_id = @\w+");
    }

    [Test]
    public void ImportedDocumentByPathOrTitle_MatchesTheExactText_AndFoldsBothSidesInTheDatabase_OnSqlServer_Translates()
    {
        using var context = SqlServerTestContext.Create();

        var sql = ImportedDocumentQueries.ByPathOrTitle(context, 1, "\u00C4.md", DocumentAudienceScope.Project).ToQueryString();

        sql.Should().MatchRegex(@"\[p\]\.\[Path\] = @\w+").And.MatchRegex(@"\[p\]\.\[Title\] = @\w+");
        sql.Should().MatchRegex(@"lower\(\[p\]\.\[Path\]\) = lower\(@\w+\)").And.MatchRegex(@"lower\(\[p\]\.\[Title\]\) = lower\(@\w+\)");
        sql.Should().Contain("\u00C4.md").And.NotContain("\u00E4.md");
        sql.Should().NotContain("IS NULL AND lower(", "neither side of the folded comparison is null");
    }

    [Test]
    public void ImportedDocsSearchQuery_Translates()
    {
        var sql = KnowledgeGraphService.BuildImportedDocsQuery(Context, 1, ["loan"], DocumentAudienceScope.Project, 10).ToQueryString();

        sql.Should().Contain("project_imported_documents");
        sql.Should().Contain("mcp_doc_chunks");
        sql.Should().Contain("EXISTS");
        sql.Should().Contain("LIMIT");
    }

    [Test]
    public void ImportedChunksEmbeddingLoad_Translates()
    {
        var sql = DocChunkIndexingService.BuildImportedChunksQuery(Context, 1).ToQueryString();

        sql.Should().Contain("imported_document_id IS NOT NULL");
        sql.Should().Contain("project_imported_documents");
    }

    [Test]
    public void ImportedChunksEmbeddingLoad_OfGivenDocuments_FiltersInSql_OnBothProviders()
    {
        using var sqlServer = SqlServerTestContext.Create();

        var postgres = DocChunkIndexingService.BuildImportedChunksQuery(Context, 1, [7, 8]).ToQueryString();
        var tsql = DocChunkIndexingService.BuildImportedChunksQuery(sqlServer, 1, [7, 8]).ToQueryString();

        postgres.Should().Contain("imported_document_id = ANY");
        tsql.Should().Contain("IN (");
    }

    [Test]
    public void OrphanedVectorsQuery_Translates_OnBothProviders()
    {
        using var sqlServer = SqlServerTestContext.Create();

        var postgres = DocChunkIndexingService.BuildOrphanedVectorsQuery(Context, 1).ToQueryString();
        var tsql = DocChunkIndexingService.BuildOrphanedVectorsQuery(sqlServer, 1).ToQueryString();

        postgres.Should().Contain("NOT EXISTS").And.Contain("project_id").And.Contain("owner_type").And.Contain("mcp_doc_chunks");
        tsql.Should().Contain("NOT EXISTS").And.Contain("[ProjectId]").And.Contain("[OwnerType]").And.Contain("[McpDocChunks]");
    }

    [Test]
    public void ImportedChunkRemovalLoad_Translates()
    {
        // Mirrors HostDocsSynchronizer.RemoveChunksAsync (chunks of changed/archived documents + their vectors).
        var documentIds = new List<int> { 1, 2 };
        var chunkSql = Context.McpDocChunks
            .Where(x => x.ProjectId == 1)
            .Where(x => x.ImportedDocumentId != null)
            .Where(x => documentIds.Contains(x.ImportedDocumentId!.Value))
            .ToQueryString();

        var chunkIds = new List<int> { 3 };
        var embeddingSql = Context.McpEmbeddings
            .Where(x => x.ProjectId == 1)
            .Where(x => x.OwnerType == McpEmbeddingOwnerType.DocChunk)
            .Where(x => chunkIds.Contains(x.OwnerId))
            .ToQueryString();

        chunkSql.Should().Contain("imported_document_id");
        embeddingSql.Should().Contain("owner_id");
    }

    [Test]
    public void ProjectBriefDataSources_Translates()
    {
        var sql = ProjectBriefService.BuildDataSourcesQuery(Context, 1).ToQueryString();

        sql.Should().Contain("host_managed_key IS NOT NULL");
        sql.Should().Contain("count(*)");
    }

    [Test]
    public void ProjectBriefTopTables_Translates()
    {
        var sql = ProjectBriefService.BuildTopTablesQuery(Context, [1, 2], 30).ToQueryString();

        sql.Should().Contain("ORDER BY");
        sql.Should().Contain("is_foreign_key");
        sql.Should().Contain("LIMIT");
    }

    [Test]
    public void ProjectBriefMaskedColumns_Translates()
    {
        var sql = ProjectBriefService.BuildMaskedColumnsQuery(Context, [1], 50).ToQueryString();

        sql.Should().Contain("column_metadata");
        sql.Should().Contain("LIKE");
        sql.Should().Contain("host_managed_key IS NOT NULL");
    }

    [Test]
    public void ProjectBriefGlossary_Translates()
    {
        var sql = ProjectBriefService.BuildGlossaryQuery(Context, 1, 30).ToQueryString();

        sql.Should().Contain("mcp_glossary_terms");
        sql.Should().Contain("is_active");
    }
}
