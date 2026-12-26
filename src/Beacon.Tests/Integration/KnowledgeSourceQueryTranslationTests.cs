using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Tests.Common;

namespace Beacon.Tests.Integration;

/// <summary>
/// Translation tests for the knowledge source tables. Mirror the list and sync queries of the knowledge source slice.
/// </summary>
[TestFixture]
public class KnowledgeSourceQueryTranslationTests : QueryTranslationTestBase
{
    [Test]
    public void KnowledgeSourceList_Translates()
    {
        var projectId = 1;

        var sql = Context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == projectId)
            .OrderByDescending(x => x.CreatedTime)
            .Select(x =>
                new
                {
                    x.Id,
                    x.Name,
                    x.BaseUrl,
                    x.SpaceKeys,
                    x.LastSyncedTime,
                    x.DisabledTime
                })
            .Take(20)
            .ToQueryString();

        sql.Should().Contain("project_knowledge_sources");
        sql.Should().Contain("archived_time IS NULL");
        sql.Should().Contain("project_id");
        sql.Should().NotContain("encrypted_credentials");
    }

    [Test]
    public void KnowledgeSourceEnabledConfluenceSources_Translates()
    {
        var sql = Context.ProjectKnowledgeSources
            .Where(x => x.Type == KnowledgeSourceType.Confluence)
            .Where(x => x.DisabledTime == null)
            .Select(x =>
                new
                {
                    x.Id,
                    x.ProjectId,
                    x.CreatedByUserId,
                    x.LastSyncedTime,
                    x.LastFullPassTime
                })
            .ToQueryString();

        sql.Should().Contain("disabled_time IS NULL");
        sql.Should().Contain("archived_time IS NULL");
        sql.Should().Contain("last_full_pass_time");
        sql.Should().Contain("created_by_user_id");
    }

    // Mirrors PushSourceAccess.RequireWritableAsync.
    [TestCase(false)]
    [TestCase(true)]
    public void PushSourceAccess_Translates(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == 1)
            .Where(x => x.Type == KnowledgeSourceType.Push)
            .Where(x => x.PushKey == "crm")
            .Select(x =>
                new
                {
                    x.Id,
                    x.DisabledTime,
                    IsAllowed = context.ProjectKnowledgeSourceApiKeys
                        .Where(y => y.KnowledgeSourceId == x.Id)
                        .Where(y => y.ApiKeyId == 40)
                        .Any()
                })
            .ToQueryString();

        sql.Should().Contain("EXISTS");
        sql.Should().Contain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        sql.Should().Contain(sqlServer ? "[PushKey] = N'crm'" : "push_key = 'crm'");
    }

    // Mirrors PushSourceInput.RequireUsableKeysAsync.
    [TestCase(false)]
    [TestCase(true)]
    public void PushSourceUsableKeys_Translates(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        List<int> apiKeyIds = [40, 41];
        var now = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc);

        var sql = context.ApiKeyCredentials
            .Where(x => apiKeyIds.Contains(x.Id))
            .Where(x => !x.IsRevoked)
            .Where(x => x.ExpiresAt == null || x.ExpiresAt > now)
            .Where(x => x.MaxDocumentAudience == DocumentAudience.Project)
            .Select(x =>
                new
                {
                    x.Scopes,
                    x.AllowedProjectIds
                })
            .ToQueryString();

        sql.Should().Contain(sqlServer ? "[ExpiresAt] IS NULL" : "expires_at IS NULL");
        sql.Should().Contain(sqlServer ? "[IsRevoked]" : "is_revoked");
        sql.Should().Contain(sqlServer ? "[MaxDocumentAudience] = 0" : "max_document_audience = 0");
    }

    // What ImportedDocumentWriter reads for a partial set: archived rows included, without their text.
    [TestCase(false)]
    [TestCase(true)]
    public void ImportedDocumentRowsByPath_Translates(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();
        var stored = DocumentsOfAPushSource(context);

        var named = ImportedDocumentWriter.ByCanonicalPathQuery(stored, ["GUIDE.MD", "\u00C4.MD"]).ToQueryString();
        var unfilled = ImportedDocumentWriter.WithoutCanonicalPathQuery(stored).ToQueryString();

        named.Should().Contain(sqlServer ? "[CanonicalPath] IN (@" : "canonical_path = ANY (@");
        named.Should().NotContain("IS NULL", "one seek of the index").And.NotContain("OPENJSON", "SQL Server seeks a list of parameters");
        unfilled.Should().Contain(sqlServer ? "[CanonicalPath] IS NULL" : "canonical_path IS NULL");
        foreach (var sql in new[] { named, unfilled })
        {
            sql.Should().Contain(sqlServer ? "LOWER([p].[SourceKey])" : "lower(p.source_key)");
            sql.Should().Contain(sqlServer ? "[ContentBytes]" : "content_bytes");
            sql.Should().NotContain(sqlServer ? "[Content]" : "p.content,").And.NotContain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
            sql.Should().NotContain(sqlServer ? "LOWER([p].[Path])" : "lower(p.path)", "a database folds other letters than the writer");
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ImportedDocumentLiveCountAndBytes_Translates(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = ImportedDocumentWriter.LiveDocumentsQuery(DocumentsOfAPushSource(context)).ToQueryString();

        sql.Should().Contain(sqlServer ? "COUNT(*)" : "count(*)");
        sql.Should().MatchRegex(sqlServer ? @"SUM\(CAST\((COALESCE|ISNULL)\(\[p\]\.\[ContentBytes\], 0\) AS bigint\)\)" : @"sum\(COALESCE\(p\.content_bytes, 0\)::bigint\)", "the sum may pass an int");
        sql.Should().Contain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        sql.Should().Contain(sqlServer ? "GROUP BY [p].[SourceKey]" : "GROUP BY p.source_key");
    }

    // The upload's question whether a file name is taken, asked under the source's row too.
    [TestCase(false)]
    [TestCase(true)]
    public async Task UploadHoldsFileName_Translates_AndReadsOnlyThatNamesRows(bool sqlServer)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).ThenRows(["\u00C4.md"], ["other.md"]);
        await using var context = await capture.Factory().CreateDbContextAsync();

        var holds = await UploadSource.HoldsAsync(context, 1, 12, "\u00E4.MD", CancellationToken.None);

        holds.Should().BeTrue("the names are compared as the writer compares them");
        capture.Commands.Should().ContainSingle().Which.Should()
            .Contain(sqlServer ? "[CanonicalPath] IS NULL OR [p].[CanonicalPath] = @" : "canonical_path IS NULL OR p.canonical_path = @")
            .And.Contain(sqlServer ? "[ProjectId] = @" : "project_id = @");
        capture.CommandParameters[0].Values.Should().Contain("\u00C4.MD");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void QuestionAnswerList_Translates_AndServesOnlyALiveEnabledSourcesPairs(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = GetQuestionAnswersHandler.ListQuery(context, 1, "Arrears", DocumentAudienceScope.Project)
            .OrderBy(x => x.Question)
            .Take(20)
            .ToQueryString();

        sql.Should().Contain(sqlServer ? "[Type] = 3" : "type = 3");
        sql.Should().Contain(sqlServer ? "[DisabledTime] IS NULL" : "disabled_time IS NULL");
        sql.Should().Contain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        sql.Should().Contain("arrears", "the search ignores case").And.NotContain("WHERE FALSE");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UploadedDocumentList_Translates_AndServesOnlyALiveEnabledSourcesDocuments(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = GetUploadedDocumentsHandler.ListQuery(context, 7, DocumentAudienceScope.Project)
            .OrderBy(x => x.FileName)
            .Take(20)
            .ToQueryString();

        sql.Should().Contain(sqlServer ? "[Type] = 4" : "type = 4");
        sql.Should().Contain(sqlServer ? "[DisabledTime] IS NULL" : "disabled_time IS NULL");
        sql.Should().Contain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        sql.Should().NotContain(sqlServer ? "[Content]" : "p.content,", "the list never reads the text").And.NotContain("WHERE FALSE");
    }

    // Only a task seen to have ended frees its file: one the statement cannot see yet is not taken for none.
    [TestCase(false)]
    [TestCase(true)]
    public void LeftUploads_Translate_AndNeedATaskThatEnded(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = WaitingUploadCleanup.OrphansOf(context, 7, TimeProvider.System).ToQueryString();

        sql.Should().Contain(sqlServer ? "[TaskId] IS NULL OR EXISTS (" : "task_id IS NULL OR EXISTS (").And.NotContain("NOT EXISTS");
        sql.Should().Contain(sqlServer ? "[State] NOT IN (0, 1)" : "state NOT IN (0, 1)");
        sql.Should().Contain(sqlServer ? "[CreatedTime] <" : "created_time <");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void KnowledgeSuggestionList_Translates_AndLeavesClearedRowsOut(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = GetKnowledgeSuggestionsHandler.ListQuery(context, 1, KnowledgeSuggestionKind.Gap)
            .ApplyListRequest(new GetKnowledgeSuggestionsQuery { ProjectId = 1 }, GetKnowledgeSuggestionsHandler.DefaultSort)
            .ToQueryString();

        sql.Should().Contain(sqlServer ? "[Question] <> N''" : "question <> ''");
        sql.Should().MatchRegex(sqlServer ? @"ORDER BY .*\[ReportCount\] DESC, .*\[LastReportedTime\] DESC, .*\[Id\]" : "ORDER BY .*report_count DESC, .*last_reported_time DESC, .*id");
    }

    // Mirrors QuestionAnswerSource.RequirePairAsync and the names EnsureAsync reads.
    [TestCase(false)]
    [TestCase(true)]
    public void QuestionAnswerPairAndSourceNames_Translate(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var pair = context.ProjectImportedDocuments
            .Where(x => x.ProjectId == 1)
            .Where(x => x.Id == 2)
            .Where(x => x.KnowledgeSource!.Type == KnowledgeSourceType.QuestionAnswers)
            .Select(x =>
                new
                {
                    x.Path,
                    KnowledgeSourceId = x.KnowledgeSource!.Id,
                    x.KnowledgeSource.DisabledTime
                })
            .ToQueryString();
        var names = context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == 1)
            .Where(x => x.Name.StartsWith(QuestionAnswerSource.Name))
            .Select(x => x.Name)
            .ToQueryString();

        pair.Should().Contain(sqlServer ? "[Type] = 3" : "type = 3");
        pair.Should().Contain(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL");
        names.Should().Contain("LIKE");
    }

    [Test]
    public void KnowledgeSourceDocuments_Translates()
    {
        var sourceId = 7;

        var sql = Context.ProjectImportedDocuments
            .Where(x => x.KnowledgeSourceId == sourceId)
            .Select(x =>
                new
                {
                    x.Path,
                    x.ContentHash,
                    x.SourceUrl,
                    x.SourceVersion,
                    x.SourceModifiedTime
                })
            .ToQueryString();

        sql.Should().Contain("knowledge_source_id");
        sql.Should().Contain("source_url");
        sql.Should().Contain("source_version");
        sql.Should().Contain("source_modified_time");
        sql.Should().Contain("archived_time IS NULL");
    }

    [Test]
    public void KnowledgeSourceDocumentsIncludingArchived_Translates()
    {
        var sourceId = 7;

        var sql = Context.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.KnowledgeSourceId == sourceId)
            .Select(x => x.Path)
            .ToQueryString();

        sql.Should().Contain("knowledge_source_id");
        sql.Should().NotContain("archived_time IS NULL");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OpenHostDocumentsOutside_Translates(bool sqlServer)
    {
        using BeaconContext context = sqlServer ? SqlServerTestContext.Create() : NpgsqlTestContext.Create();

        var sql = HostDocsSynchronizer.OpenDocumentsOutside(context, [7, 8]).ToQueryString();
        var none = HostDocsSynchronizer.OpenDocumentsOutside(context, []).ToQueryString();

        foreach (var statement in new[] { sql, none })
        {
            statement.Should().Contain("GROUP BY").And.Contain("ORDER BY").And.ContainEquivalentOf("COUNT(*)");
            statement.Should().Contain(sqlServer ? "[KnowledgeSourceId] IS NULL" : "knowledge_source_id IS NULL");
            statement.Should().Contain(sqlServer ? "[HostAudience] <> 0" : "host_audience <> 0");
            statement.Split(sqlServer ? "[ArchivedTime] IS NULL" : "archived_time IS NULL").Length.Should().BeGreaterThan(2, "neither an archived document nor an archived project counts");
        }

        sql.Should().Contain("NOT");
    }

    private static IQueryable<ProjectImportedDocument> DocumentsOfAPushSource(BeaconContext context)
    {
        List<string> sourceKeys = ["push:12"];

        return context.ProjectImportedDocuments
            .IgnoreQueryFilters()
            .Where(x => x.ProjectId == 1)
            .Where(x => sourceKeys.Contains(x.SourceKey.ToLower()));
    }
}
