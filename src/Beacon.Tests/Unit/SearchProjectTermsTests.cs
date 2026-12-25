using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.HostDocs;
using Beacon.Tests.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// Project search (the MCP <c>search</c> tool) looks for the words of a query, not the whole query as one substring:
/// "how do I request annual leave" finds a document about annual leave.
/// </summary>
[TestFixture]
public class SearchProjectTermsTests
{
    [TestCase("how do I request annual leave", new[] { "request", "annual", "leave" })]
    [TestCase("Annual LEAVE", new[] { "annual", "leave" })]
    [TestCase("order_items", new[] { "order_items" })]
    [TestCase("dbo.orders, customer-id", new[] { "dbo", "orders", "customer", "id" })]
    [TestCase("leave leave annual", new[] { "leave", "annual" })]
    [TestCase("Godišnji odmor", new[] { "godišnji", "odmor" })]
    public void SearchTermsOf_SplitsTheQueryIntoWords(string query, string[] expected)
    {
        KnowledgeGraphService.SearchTermsOf(query).Should().Equal(expected);
    }

    [TestCase("how do I", "how do i")]
    [TestCase("  x  ", "x")]
    public void SearchTermsOf_QueryWithoutSearchableWords_SearchesTheWholeQuery(string query, string expected)
    {
        KnowledgeGraphService.SearchTermsOf(query).Should().Equal(expected);
    }

    [TestCase("")]
    [TestCase("   ")]
    public void SearchTermsOf_BlankQuery_HasNoTerms(string query)
    {
        KnowledgeGraphService.SearchTermsOf(query).Should().BeEmpty("a blank query must not become an empty term that every row contains");
    }

    [Test]
    public void SearchTermsOf_KeepsAtMostEightTerms()
    {
        var terms = KnowledgeGraphService.SearchTermsOf("one two three four five six seven eight nine ten");

        terms.Should().Equal("one", "two", "three", "four", "five", "six", "seven", "eight");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SearchProjectSubQueries_WithSeveralTerms_Translate(bool sqlServer)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        List<string> terms = ["annual", "leave"];

        var tables = KnowledgeGraphService.BuildMatchingTablesQuery(context, [1, 2], terms, 20).ToQueryString();
        var columns = KnowledgeGraphService.BuildMatchingColumnsQuery(context, [1, 2], terms, 20).ToQueryString();
        var sections = KnowledgeGraphService.BuildDocSectionsQuery(context, 1, terms, 10).ToQueryString();
        var documents = KnowledgeGraphService.BuildImportedDocsQuery(context, 1, terms, DocumentAudienceScope.Project, 10).ToQueryString();

        foreach (var sql in new[] { tables, columns, sections, documents })
        {
            var statement = Statement(sql);
            statement.Should().MatchRegex("(?i)count", "each row counts the terms it contains");
            statement.Should().MatchRegex(@"(?i)ORDER BY \(", "the term count is the first sort key");
            statement.Should().NotContain("annual", "the terms are parameters, never inlined");
        }

        documents.Should().Contain(sqlServer ? "[McpDocChunks]" : "mcp_doc_chunks");
    }

    [TestCase("__init__", true)]
    [TestCase("_id_", true)]
    [TestCase("col_", true)]
    [TestCase("_private", true)]
    [TestCase("annual leave col_", true)]
    [TestCase("20___", true)]
    [TestCase("order_items my__table", false)]
    [TestCase("annual leave", false)]
    [TestCase("_", true)]
    [TestCase(@"\_", false, Description = "a query without words is one term, looked for as written")]
    [TestCase(@"_ \", false)]
    public void ReadsEscapedUnderscores_OnlyForATermThatBeginsOrEndsWithAnUnderscore(string query, bool expected)
    {
        KnowledgeGraphService.ReadsEscapedUnderscores(KnowledgeGraphService.SearchTermsOf(query)).Should().Be(expected);
    }

    // Text typed in an uploaded document is stored as "\_\_init\_\_". A backslash is the escape character of LIKE, so
    // the statement must compare by position, and take the backslash out of the stored text by a literal no engine
    // reads as anything else.
    [Test]
    public void ImportedDocsSearch_ForATermWithAnUnderscoreAtAnEnd_ReadsChunksUnescaped_OnBothProviders(
        [Values(false, true)] bool sqlServer,
        [Values("__init__", "_id_", "col_")] string term)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var chunkText = sqlServer ? "LOWER([m].[ChunkText])" : "lower(m.chunk_text)";
        var unescaped = sqlServer ? @"REPLACE(LOWER([m].[ChunkText]), N'\_', N'_')" : @"replace(lower(m.chunk_text), '\_', '_')";

        var sql = Statement(KnowledgeGraphService.BuildImportedDocsQuery(context, 1, [term, "leave"], DocumentAudienceScope.Project, 10).ToQueryString());
        var ordinary = Statement(KnowledgeGraphService.BuildImportedDocsQuery(context, 1, ["annual", "leave"], DocumentAudienceScope.Project, 10).ToQueryString());

        sql.Should().Contain(sqlServer ? $"CHARINDEX([t].[Value], {unescaped}) > 0" : $"strpos({unescaped}, t.value) > 0", "a term is looked for in the chunk's text without the backslashes");
        sql.Should().NotContain(term, "the terms are parameters, never inlined");
        sql.Should().NotMatchRegex(@"(?i)\bLIKE\s+(?!N'')", "no term is a LIKE pattern, in which a backslash or an underscore would mean something else");
        sql.Should().NotMatchRegex(@"(?i)\bESCAPE\b");
        ordinary.Should().NotContainEquivalentOf("replace(", "a search without such a term sends the statement it always did");

        // Nothing else differs: every read of a chunk's text for a term is unescaped, the document's title and path, the
        // project and audience filters, the order and the columns are the ordinary statement's.
        Unaliased(sql).Replace(Unaliased(unescaped), Unaliased(chunkText), StringComparison.Ordinal).Should().Be(Unaliased(ordinary));
        Occurrences(Unaliased(sql), Unaliased(unescaped)).Should().Be(Occurrences(Unaliased(ordinary), Unaliased(chunkText)), "no read of a chunk's text for a term is left as stored")
            .And.BeGreaterThan(0);
    }

    [TestCase("order_items")]
    [TestCase("my__table")]
    [TestCase("annual")]
    public void ImportedDocsSearch_ForAnyOtherTerm_SendsTheSameStatement_OnBothProviders(string term)
    {
        foreach (var sqlServer in new[] { false, true })
        {
            using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();

            var sql = Statement(KnowledgeGraphService.BuildImportedDocsQuery(context, 1, [term], DocumentAudienceScope.Project, 10).ToQueryString());
            var ordinary = Statement(KnowledgeGraphService.BuildImportedDocsQuery(context, 1, ["leave"], DocumentAudienceScope.Project, 10).ToQueryString());

            sql.Should().Be(ordinary);
            sql.Should().NotContainEquivalentOf("replace(");
        }
    }

    // The other kinds of search result are not Markdown an upload escaped: their statements never change.
    [Test]
    public void TheOtherSearchSubQueries_AreNotRewritten([Values(false, true)] bool sqlServer)
    {
        using var context = sqlServer ? (BeaconContext)SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        List<string> terms = ["__init__"];

        var statements = new[]
        {
            KnowledgeGraphService.BuildMatchingTablesQuery(context, [1], terms, 20).ToQueryString(),
            KnowledgeGraphService.BuildMatchingColumnsQuery(context, [1], terms, 20).ToQueryString(),
            KnowledgeGraphService.BuildDocSectionsQuery(context, 1, terms, 10).ToQueryString()
        };

        statements.Should().AllSatisfy(x => x.Should().NotContainEquivalentOf("replace("));
    }

    [TestCase(@"Call \_\_init\_\_ first.", "__init__", true)]
    [TestCase(@"The \_id\_ column.", "_id_", true)]
    [TestCase(@"Named col\_ here.", "col_", true)]
    [TestCase(@"Signed in 20\_\_\_.", "20___", true)]
    [TestCase("Call __init__ first.", "__init__", true, Description = "the plain form is still found")]
    [TestCase(@"Call \_\_INIT\_\_ first.", "__init__", true)]
    [TestCase(@"Call \_\_init\_\_ first.", "init", true)]
    [TestCase(@"Call \_\_init\_\_ first.", "__main__", false)]
    [TestCase(@"Call init first.", "__init__", false, Description = "the underscores are part of the term")]
    [TestCase(@"A path a\\_b.", "a_b", false, Description = "a backslash the author typed stays one")]
    public void ContainsAnyTerm_ReadsAnImportedChunkUnescaped(string chunkText, string query, bool expected)
    {
        var terms = KnowledgeGraphService.SearchTermsOf(query);
        var imported = new AskDocChunkRow(1, chunkText, null, 0, "Guide", "guide.docx", "upload:1", null, 5);

        KnowledgeGraphService.ContainsAnyTerm(imported, terms).Should().Be(expected);
    }

    // Generated documentation is found by BuildDocSectionsQuery, which reads it as stored: its chunk says the same.
    [Test]
    public void ContainsAnyTerm_ReadsAChunkOfGeneratedDocumentationAsStored()
    {
        var section = new AskDocChunkRow(1, @"Call \_\_init\_\_ first.", null, 7, null, null, null, null, null);

        KnowledgeGraphService.ContainsAnyTerm(section, ["__init__"]).Should().BeFalse();
        KnowledgeGraphService.ContainsAnyTerm(section, ["init"]).Should().BeTrue();
    }

    // The same statement with every table alias numbered alike, so that two statements can be compared.
    private static string Unaliased(string sql) => System.Text.RegularExpressions.Regex.Replace(sql, @"\b([a-z])\d*\b(?=\]?\.|\(value\)|\]\(\[Value\]\))", "$1", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;

    // ToQueryString() prints the parameter values above the statement (Npgsql as "-- " comments, SQL Server as DECLAREs).
    private static string Statement(string sql) =>
        string.Join('\n', sql.Split('\n').Where(x => !x.StartsWith("-- ")).Where(x => !x.StartsWith("DECLARE ")));
}
