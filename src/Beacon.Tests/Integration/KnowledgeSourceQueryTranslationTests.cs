using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Beacon.Core.Data.Enums;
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
}
