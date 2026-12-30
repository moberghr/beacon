using System.Text.RegularExpressions;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// A source scan of every place Beacon's own code reads or writes the tables of imported documents and their chunks
/// (§1.12, §1.18). A read that hands a document or chunk to a caller filters on <c>WhereServed(audience)</c>, or repeats it
/// in a raw statement; one that does not is listed with the reason it reaches no caller. The counts are exact: a new read
/// path fails here until it is reviewed.
/// </summary>
[TestFixture]
public class ImportedDocumentReadPathTests
{
    // Per production file: how often it names one of the tables, how often it reads a chunk's document through the
    // navigation, how many WhereServed filters it applies, and why that is enough.
    private static readonly Dictionary<string, (int Uses, int Navigations, int Filters, string Reason)> Reviewed = new(StringComparer.Ordinal)
    {
        ["src/Beacon.Core/HostDocs/ImportedDocumentQueries.cs"] = (3, 0, 3, "the shared reads: list, by id, by path or title"),
        ["src/Beacon.Core/HostDocs/ProjectBriefService.cs"] = (1, 0, 1, "the brief's document count; its list is the shared one"),
        ["src/Beacon.Core/Handlers/KnowledgeSources/GetQuestionAnswersHandler.cs"] = (1, 0, 1, "the question-and-answer list"),
        ["src/Beacon.Core/Handlers/KnowledgeSources/GetUploadedDocumentsHandler.cs"] = (1, 0, 1, "an upload source's document list"),
        ["src/Beacon.Core/Handlers/KnowledgeSources/UploadSource.cs"] = (2, 0, 0, "finds the document a DataSourceAdmin deletes; whether the source already holds the file name, answered to the DataSourceAdmin who uploads it"),
        ["src/Beacon.Core/KnowledgeSources/Uploads/DocumentUploadTaskExecutor.cs"] = (1, 0, 0, "whether the database refused the file name for another document's, answered as a code"),
        ["src/Beacon.MCP/Tools/GetContextTool.cs"] = (1, 0, 1, "get_context's document count; its list is the shared one"),
        ["src/Beacon.AI/Services/Knowledge/KnowledgeGraphService.AskContext.cs"] = (1, 8, 1, "the ask context's chunks, filtered, each with its document's title, path, source key and link"),
        ["src/Beacon.AI/Services/Knowledge/KnowledgeGraphService.Search.cs"] = (15, 12, 3, "the in-memory vector scan, the semantic hits and the keyword search are filtered; the keyword search reads chunks twice more, of a document it already filtered; the ten others are the joins of the five pgvector statements, which carry the filter (DocumentAudienceTests; the exact project statement of the row-data lock in RawEmbeddingStatementColumnTests and NarrowSearchPostgresTests)"),
        ["src/Beacon.AI/Services/Knowledge/DocChunkIndexingService.cs"] = (8, 4, 0, "indexing: writes chunks, embeds their text and finds vectors without one, answers no caller"),
        ["src/Beacon.Core/HostDocs/ImportedDocumentWriter.cs"] = (6, 0, 0, "the writer of documents and chunks, which also fills the canonical path of a document stored without one"),
        ["src/Beacon.Core/HostDocs/ImportedDocumentIndexing.cs"] = (1, 0, 0, "which documents have chunks without a vector: ids only, put on documents a filtered read already returned or on the one the caller wrote"),
        ["src/Beacon.Core/HostDocs/HostDocsSynchronizer.cs"] = (2, 0, 0, "the startup import's comparison with what is stored, and the count of open documents its Warning gives"),
        ["src/Beacon.Core/KnowledgeSources/KnowledgeSourceSyncService.cs"] = (1, 0, 0, "the sync's comparison with what is stored"),
        ["src/Beacon.Core/KnowledgeSources/Websites/WebsiteSyncService.cs"] = (1, 0, 0, "a website sync's comparison with what is stored: paths and links"),
        ["src/Beacon.Core/Handlers/KnowledgeSources/RemoveKnowledgeSourceHandler.cs"] = (3, 0, 0, "wipes a removed source's documents"),
        ["src/Beacon.Core/Handlers/KnowledgeSources/QuestionAnswerSource.cs"] = (1, 0, 0, "finds the pair a curator changes"),
        ["src/Beacon.Core/Handlers/KnowledgeSources/GetKnowledgeSourcesHandler.cs"] = (1, 0, 0, "how many documents a source holds, in the project's source list: a count, no document"),
        ["src/Beacon.Core/Authorization/ProjectAccess/ProjectResourceResolver.cs"] = (1, 0, 0, "the project a document id belongs to, for the access check"),
        ["src/Beacon.Core/Data/BeaconContext.cs"] = (2, 0, 0, "declares the sets"),
        ["src/Beacon.Core/Data/BeaconContext.McpDocChunk.cs"] = (0, 1, 0, "declares the relation")
    };

    private static readonly Regex TableUse = new(
        @"\.(?:ProjectImportedDocuments|McpDocChunks)\b|\bSet<(?:ProjectImportedDocument|McpDocChunk)>|\b(?:FROM|JOIN|UPDATE|INTO)\s+(?:beacon\.)?(?:project_imported_documents|mcp_doc_chunks)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(5));

    private static readonly Regex NavigationUse = new(@"\b[a-z]\w*!?\.ImportedDocument\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    private static readonly Regex ServedFilter = new(@"\.WhereServed\(", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    [Test]
    public void EveryUseOfTheDocumentTables_IsReviewed()
    {
        var found = ReadProductionSources()
            .Select(x => (File: x.Key, Uses: TableUse.Count(x.Value), Navigations: NavigationUse.Count(x.Value), Filters: ServedFilter.Count(x.Value)))
            .Where(x => x.Uses > 0 || x.Navigations > 0 || x.Filters > 0)
            .ToDictionary(x => x.File, x => (x.Uses, x.Navigations, x.Filters), StringComparer.Ordinal);

        found.Should().BeEquivalentTo(
            Reviewed.ToDictionary(x => x.Key, x => (x.Value.Uses, x.Value.Navigations, x.Value.Filters), StringComparer.Ordinal),
            "a new or moved read of imported documents or chunks states its audience with WhereServed, or is listed here with the reason it needs none");
    }

    // Production C# under src, without tests, migrations and build output, each file without its whole-line comments.
    private static Dictionary<string, string> ReadProductionSources()
    {
        var root = RepositoryRoot();

        return Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(x => Path.GetRelativePath(root, x).Replace('\\', '/'))
            .Where(x => !x.StartsWith("src/Beacon.Tests/", StringComparison.Ordinal))
            .Where(x => !x.Contains("/Migrations/", StringComparison.Ordinal))
            .Where(x => !x.Contains("/obj/", StringComparison.Ordinal))
            .Where(x => !x.Contains("/bin/", StringComparison.Ordinal))
            .ToDictionary(x => x, x => WithoutLineComments(File.ReadAllText(Path.Combine(root, x))), StringComparer.Ordinal);
    }

    private static string WithoutLineComments(string text)
    {
        return string.Join('\n', text
            .Split('\n')
            .Where(x => !x.TrimStart().StartsWith("//", StringComparison.Ordinal)));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");

        return directory!.FullName;
    }
}
