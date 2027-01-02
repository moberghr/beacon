using System.Globalization;
using System.Reflection;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.Helpers;
using Beacon.Tests.Common;
using Beacon.Tests.Integration.Api;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Beacon.Tests.Integration;

/// <summary>
/// The nearest-neighbour statements on a real pgvector. For a narrow audience: a few public chunks among 5,000 nearly identical
/// ones that are nearer the question and for the project only, as a site of pages made from one template has. An HNSW index
/// scan, in any mode, can miss some or all of the public ones. Temporary tables with the columns the statement reads stand in
/// for Beacon's, so the database needs no migration. All of it, an extension created here included, is in a transaction that
/// is rolled back: the test finds the database as any other left it, and leaves it so.
/// </summary>
[TestFixture]
public class NarrowSearchPostgresTests
{
    private const int ProjectId = 4;

    // The extension is where the database has it: Beacon's migration puts it into its own schema, an administrator often into
    // public. The statement names its type and operator without a schema, as all of Beacon's do, and finds them through the
    // search path Beacon gives its connections (beacon, public); this connection has none of that, so it is told.
    private const string Extension = """
        CREATE EXTENSION IF NOT EXISTS vector;
        SELECT set_config('search_path', quote_ident(n.nspname), true)
        FROM pg_extension e
        JOIN pg_namespace n ON n.oid = e.extnamespace
        WHERE e.extname = 'vector';
        """;

    private const string Tables = """
        CREATE TEMP TABLE project_knowledge_sources (id int PRIMARY KEY, audience int NOT NULL, disabled_time timestamptz, archived_time timestamptz);
        CREATE TEMP TABLE project_imported_documents (id int PRIMARY KEY, knowledge_source_id int, host_audience int NOT NULL, archived_time timestamptz);
        CREATE TEMP TABLE mcp_doc_chunks (id int PRIMARY KEY, project_id int NOT NULL, imported_document_id int, source_section_id int NOT NULL DEFAULT 0);
        CREATE TEMP TABLE mcp_embeddings (id int GENERATED ALWAYS AS IDENTITY PRIMARY KEY, data_source_id int, project_id int, owner_type int NOT NULL, owner_id int NOT NULL,
            embedding_bytes bytea NOT NULL DEFAULT '', model varchar(200) NOT NULL DEFAULT 'bge-small-en-v1.5', dimensions int NOT NULL DEFAULT 384, embedding_version int NOT NULL DEFAULT 1,
            model_fingerprint varchar(64) NOT NULL DEFAULT 'running', content_hash varchar(64), created_time timestamptz NOT NULL DEFAULT now(), embedding vector(384));

        INSERT INTO project_knowledge_sources VALUES (1, 0, NULL, NULL), (2, 1, NULL, NULL), (3, 2, NULL, NULL), (4, 2, now(), NULL), (5, 2, NULL, now());
        INSERT INTO project_imported_documents VALUES (1, 1, 2, NULL), (2, 2, 0, NULL), (3, 3, 0, NULL), (4, 4, 2, NULL), (5, 5, 2, NULL), (6, NULL, 2, NULL), (7, NULL, 0, NULL), (8, 3, 0, now()), (9, 3, 0, NULL);
        """;

    private const string Crowd = "INSERT INTO mcp_doc_chunks SELECT g, 4, 1 FROM generate_series(10001, 15000) g;";

    // Chunk ids: 10,001 to 15,000 the crowd (document 1, project only), added after the others, whose links in the index it
    // then displaces. One chunk each: 2 signed-in; 3 and 6 public; 4, 5, 7 and 8 of a disabled source, a removed source, a
    // project-only host document and a removed document; 9 a public document in another project; 10 generated
    // documentation; 11 public without a vector; 1 names a public document and a section, so it is no valid chunk, and it is
    // the nearest but for the crowd. A metadata vector, of data source 7, has the owner id of chunk 3. Every vector is the
    // question's plus noise of its own from a hash, the same on every run: the crowd's is small, and that of the others grows
    // with the id.
    private const string Rows = """
        CREATE INDEX ON mcp_embeddings USING hnsw (embedding vector_cosine_ops);
        INSERT INTO mcp_doc_chunks VALUES (2, 4, 2), (3, 4, 3), (4, 4, 4), (5, 4, 5), (6, 4, 6), (7, 4, 7), (8, 4, 8), (9, 5, 9), (10, 4, NULL), (11, 4, 3);
        INSERT INTO mcp_doc_chunks VALUES (1, 4, 3, 77);
        INSERT INTO mcp_embeddings (data_source_id, project_id, owner_type, owner_id, embedding)
        SELECT CASE WHEN t.owner_type = 1 THEN 7 END, c.project_id, t.owner_type, c.id,
               CASE WHEN c.id = 11 THEN NULL ELSE
               (SELECT array_agg((CASE WHEN i = 1 THEN 1 ELSE 0 END) + (CASE WHEN c.id > 10000 THEN 0.002 ELSE 0.02 + c.id * 0.002 END) * hashint8(c.id * 1000::bigint + i) / 2147483648.0 ORDER BY i)
                FROM generate_series(1, 384) i)::real[]::vector(384) END
        FROM mcp_doc_chunks c
        JOIN (VALUES (3), (1)) t(owner_type) ON t.owner_type = 3 OR c.id = 3
        ORDER BY c.id;
        ANALYZE mcp_embeddings;
        """;

    // Chunk 12 is generated documentation of another project, but its vector's row says the caller's project and is as near
    // as chunk 2's: only the statement's own check of the chunk's project keeps it out.
    private const string VectorOfAnotherProjectsChunk = """
        INSERT INTO mcp_doc_chunks VALUES (12, 5, NULL);
        INSERT INTO mcp_embeddings (project_id, owner_type, owner_id, embedding)
        SELECT 4, 3, 12, embedding FROM mcp_embeddings WHERE owner_type = 3 AND owner_id = 2;
        """;

    // The index is the only plan these settings leave cheap, so only the statement's own shape keeps it out.
    private const string FavourTheIndex = "SET enable_seqscan = off; SET enable_sort = off; SET enable_bitmapscan = off;";

    [TestCase(DocumentAudience.Public, new[] { 3, 6 })]
    [TestCase(DocumentAudience.SignedIn, new[] { 2, 3, 6 })]
    public async Task ANarrowSearch_FindsItsDocuments_Among5000NearCopies(DocumentAudience audience, int[] expected)
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Crowd, Rows, FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);

        var hits = await NearestAsync(context, [], [McpEmbeddingOwnerType.DocChunk], DocumentAudienceScope.Of(audience), ProjectId);

        hits.Select(x => x.OwnerId).Should().Equal(expected, "every served chunk, nearest first");
        hits.Select(x => x.Similarity).Should().BeInDescendingOrder().And.OnlyContain(x => x > 0.9 && x < 1);
    }

    // What a project caller's searches send: by project, by data source, and by both. Without the crowd, so the approximate
    // index has all of them; a chunk of a disabled or removed source or of a removed document is in none.
    [Test]
    public async Task TheProjectStatements_ReturnTheirRowsWithASimilarity()
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Rows, FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);
        McpEmbeddingOwnerType[] chunks = [McpEmbeddingOwnerType.DocChunk];
        McpEmbeddingOwnerType[] columns = [McpEmbeddingOwnerType.MetadataColumn];

        var byProject = await NearestAsync(context, [], chunks, DocumentAudienceScope.Project, ProjectId);
        var byDataSource = await NearestAsync(context, [7], columns, DocumentAudienceScope.Project, null);
        var byBoth = await NearestAsync(context, [7], columns, DocumentAudienceScope.Project, ProjectId);
        var byBothElsewhere = await NearestAsync(context, [7], columns, DocumentAudienceScope.Project, ProjectId + 1);

        byProject.Select(x => x.OwnerId).Should().Equal(2, 3, 6, 7, 10);
        byProject.Select(x => x.Similarity).Should().BeInDescendingOrder().And.OnlyContain(x => x > 0.9 && x < 1);
        byDataSource.Should().ContainSingle().Which.OwnerId.Should().Be(3);
        byBoth.Should().Equal(byDataSource);
        byBothElsewhere.Should().BeEmpty();
    }

    // With room for one hit: the nearest chunk names a section and a document, so none of a project caller's statements gives
    // it that place. Beacon's chunk vectors have no data source; these do, so that every statement reads them.
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task TheProjectStatements_GiveNoPlaceToAChunkNamingASectionAndADocument(bool byProject, bool byDataSource)
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Rows, "UPDATE mcp_embeddings SET data_source_id = 7;", FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);
        var nearest = await context.Database
            .SqlQueryRaw<int>("SELECT owner_id AS \"Value\" FROM mcp_embeddings WHERE owner_type = 3 AND embedding IS NOT NULL ORDER BY embedding <=> ('[1' || repeat(',0', 383) || ']')::vector(384) LIMIT 2")
            .ToListAsync();
        nearest.Should().Equal([1, 2], "without the condition the chunk naming both would take the place");

        var hits = await NearestAsync(context, byDataSource ? [7] : [], [McpEmbeddingOwnerType.DocChunk], DocumentAudienceScope.Project, byProject ? ProjectId : null, limit: 1);

        hits.Select(x => x.OwnerId).Should().Equal(2);
    }

    // Every statement after a change of model: chunk 2's (or, for the public, chunk 3's) vector is the nearest and of another
    // model, so with room for one hit the place goes to the next chunk; with room for all it is in none.
    [TestCase("model_fingerprint = 'before'")]
    [TestCase("model_fingerprint = ''")]
    [TestCase("model = 'another-model'")]
    [TestCase("embedding_version = 2")]
    public async Task NoStatement_GivesAPlaceToAVectorOfAnotherModel(string change)
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Rows, "UPDATE mcp_embeddings SET data_source_id = 7;", $"UPDATE mcp_embeddings SET {change} WHERE owner_id IN (2, 3);", FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);
        McpEmbeddingOwnerType[] chunks = [McpEmbeddingOwnerType.DocChunk];
        var searches = new Func<int, Task<List<(int OwnerId, double? Similarity)>>>[]
        {
            x => NearestAsync(context, [], chunks, DocumentAudienceScope.Project, ProjectId, x),
            x => NearestAsync(context, [7], chunks, DocumentAudienceScope.Project, null, x),
            x => NearestAsync(context, [7], chunks, DocumentAudienceScope.Project, ProjectId, x),
            x => NearestAsync(context, [], chunks, DocumentAudienceScope.Public, ProjectId, x),
            x => NearestExactAsync(context, DocumentAudienceScope.Project, x)
        };
        foreach (var search in searches)
        {
            (await search(1)).Select(x => x.OwnerId).Should().Equal(6);
            (await search(10)).Select(x => x.OwnerId).Should().NotContain([2, 3]);
        }
    }

    // The narrow search stays exact among the vectors of another model too: 5,000 of them nearer the question.
    [Test]
    public async Task ANarrowSearch_FindsItsDocuments_Among5000VectorsOfAnotherModel()
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Crowd, "UPDATE mcp_doc_chunks SET imported_document_id = 3;", Rows, "UPDATE mcp_embeddings SET model_fingerprint = 'before' WHERE owner_id > 10000;", FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);

        var hits = await NearestAsync(context, [], [McpEmbeddingOwnerType.DocChunk], DocumentAudienceScope.Public, ProjectId);

        hits.Select(x => x.OwnerId).Should().Equal(3, 6);
    }

    // The retrieval of the row-data lock asks for more rows than it returns, to find the chunks it may send below the ones
    // it drops. Among 5,000 near copies the indexed statement hands back only its own short candidate list, whatever the
    // limit; the exact one returns every served chunk of the project, nearest first, and nothing the project statement
    // would not serve: no chunk of a disabled or removed source, of a removed document, of another project, without a
    // vector, or naming a section and a document.
    [Test]
    public async Task TheExactProjectSearch_ReturnsEveryServedChunk_WhereTheIndexedOneStopsShort()
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Crowd, Rows, VectorOfAnotherProjectsChunk, FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);

        var indexed = await NearestAsync(context, [], [McpEmbeddingOwnerType.DocChunk], DocumentAudienceScope.Project, ProjectId, limit: 6000);
        var exact = await NearestExactAsync(context, DocumentAudienceScope.Project, limit: 6000);
        var nearest = await NearestExactAsync(context, DocumentAudienceScope.Project, limit: 5003);

        indexed.Count.Should().BeLessThan(5005, "an index scan returns no more than its candidate list");
        exact.Should().HaveCount(5005, "the 5,000 copies and chunks 2, 3, 6, 7 and 10");
        exact.Select(x => x.OwnerId).Should().Contain([2, 3, 6, 7, 10]).And.NotContain([1, 4, 5, 8, 9, 11]);
        exact.Select(x => x.OwnerId).Should().NotContain(12, "a vector that says this project is not served while its chunk is another project's");
        exact.Take(5000).Should().OnlyContain(x => x.OwnerId > 10000, "the copies are the nearest");
        exact.Skip(5000).Select(x => x.OwnerId).Should().Equal(2, 3, 6, 7, 10);
        exact.Skip(5000).Select(x => x.Similarity).Should().BeInDescendingOrder().And.OnlyContain(x => x > 0.9 && x < 1);
        nearest.Select(x => x.OwnerId).Should().Equal(exact.Take(5003).Select(x => x.OwnerId), "the limit cuts the same ranking");
    }

    // A narrow audience's exact search is the one it always had.
    [TestCase(DocumentAudience.Public, new[] { 3, 6 })]
    [TestCase(DocumentAudience.SignedIn, new[] { 2, 3, 6 })]
    public async Task TheExactSearch_ForANarrowAudience_ReturnsItsDocumentsOnly(DocumentAudience audience, int[] expected)
    {
        await using var context = await ConnectAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        foreach (var sql in new[] { Extension, Tables, Crowd, Rows, FavourTheIndex })
        {
            await context.Database.ExecuteSqlRawAsync(sql);
        }

        await WriteEmbeddingBytesAsync(context);

        var hits = await NearestExactAsync(context, DocumentAudienceScope.Of(audience), limit: 6000);

        hits.Select(x => x.OwnerId).Should().Equal(expected);
    }

    private static async Task<List<(int OwnerId, double? Similarity)>> NearestExactAsync(NpgsqlTestContext context, DocumentAudienceScope audience, int limit)
    {
        var question = new float[384];
        question[0] = 1;
        var nearest = typeof(KnowledgeGraphService).GetMethod("GetNearestChunksExactPostgresAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var search = (Task)nearest.Invoke(null, [context, question, "running", ProjectId, audience, limit, CancellationToken.None])!;
        await search;

        return ((System.Collections.IEnumerable)search.GetType().GetProperty("Result")!.GetValue(search)!)
            .Cast<object>()
            .Select(x => ((int)x.GetType().GetProperty("OwnerId")!.GetValue(x)!, (double?)x.GetType().GetProperty("Similarity")!.GetValue(x)))
            .ToList();
    }

    private static async Task<List<(int OwnerId, double? Similarity)>> NearestAsync(
        NpgsqlTestContext context, int[] dataSourceIds, McpEmbeddingOwnerType[] ownerTypes, DocumentAudienceScope audience, int? projectId, int limit = 10)
    {
        var question = new float[384];
        question[0] = 1;
        var types = ownerTypes.Select(x => (int)x).ToArray();
        var nearest = typeof(KnowledgeGraphService).GetMethod("GetNearestPostgresAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var search = (Task)nearest.Invoke(null, [context, question, "running", dataSourceIds, types, audience, limit, CancellationToken.None, projectId])!;
        await search;

        return ((System.Collections.IEnumerable)search.GetType().GetProperty("Result")!.GetValue(search)!)
            .Cast<object>()
            .Select(x => ((int)x.GetType().GetProperty("OwnerId")!.GetValue(x)!, (double?)x.GetType().GetProperty("Similarity")!.GetValue(x)))
            .ToList();
    }

    // Beacon stores each vector twice; a hit's similarity is computed from the bytes. The crowd keeps none.
    private static async Task WriteEmbeddingBytesAsync(NpgsqlTestContext context)
    {
        var vectors = await context.Database
            .SqlQueryRaw<StoredVector>("SELECT id, embedding::text AS text FROM mcp_embeddings WHERE owner_id <= 10 ORDER BY id")
            .ToListAsync();
        foreach (var vector in vectors)
        {
            var values = vector.Text.Trim('[', ']').Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            await context.Database.ExecuteSqlAsync($"UPDATE mcp_embeddings SET embedding_bytes = {EmbeddingCodec.ToBytes(values)} WHERE id = {vector.Id}");
        }
    }

    private sealed record StoredVector(int Id, string Text);

    private static async Task<NpgsqlTestContext> ConnectAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(BeaconWebApplicationFactory.TestConnectionStringEnvVar);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            if (Environment.GetEnvironmentVariable("BEACON_REQUIRE_HOST_TESTS") == "1")
            {
                Assert.Fail($"{BeaconWebApplicationFactory.TestConnectionStringEnvVar} is not set.");
            }

            Assert.Inconclusive($"Needs a PostgreSQL with pgvector in {BeaconWebApplicationFactory.TestConnectionStringEnvVar}.");
        }

        // Unpooled: the settings are this connection's, and end with it.
        var context = new NpgsqlTestContext(new DbContextOptionsBuilder<NpgsqlTestContext>()
            .UseNpgsql(connectionString + ";Pooling=false")
            .UseSnakeCaseNamingConvention()
            .Options);
        await context.Database.OpenConnectionAsync();

        return context;
    }
}
