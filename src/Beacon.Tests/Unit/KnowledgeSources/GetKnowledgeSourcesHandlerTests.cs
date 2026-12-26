using FluentAssertions;
using NUnit.Framework;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The knowledge source list run through the real handler on both providers with the database answers scripted: a count,
/// then one page of 20 by default sorted by name, neither command ever naming the credentials column, and the rows mapped
/// with their scope split, their disabled time and their live document count.
/// </summary>
[TestFixture]
public class GetKnowledgeSourcesHandlerTests
{
    private static readonly DateTime Created = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Synced = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Disabled = new(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);

    [TestCase(false, "ORDER BY", "LIMIT @", "project_id = @")]
    [TestCase(true, "ORDER BY", "FETCH NEXT @", "[ProjectId] = @")]
    public async Task TheList_CountsThenPagesTwentyByDefault_SortedByName_AndNeverReadsTheCredentials(bool sqlServer, string order, string paging, string project)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).AnsweringCountsWithOne();

        var page = await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        capture.Commands.Should().HaveCount(2, "the count, then the page");
        capture.Commands.Should().OnlyContain(x => x.Contains(project));
        capture.Commands.Should().NotContain(x => x.Contains("encrypted", StringComparison.OrdinalIgnoreCase));
        capture.Commands[1].Should().Contain(order).And.Contain(paging);
        capture.Commands[1].Should().ContainEquivalentOf(sqlServer ? "[Name]" : "name");
        capture.CommandParameters[1].Values.Should().Contain(20, "the default page holds 20 sources");
        capture.CommandParameters[1].Values.Should().Contain(4);
        page.TotalCount.Should().Be(1);
    }

    [Test]
    public async Task ASecondPage_SkipsTheFirst()
    {
        var capture = new SqlCapture().AnsweringCountsWithOne();

        await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4, Page = 2 }, CancellationToken.None);

        capture.CommandParameters[1].Values.Should().Contain(20, "page 2 starts after the first 20");
    }

    [Test]
    public async Task TheRows_AreMapped_WithTheScopeSplit_TheDisabledTime_AndTheDocumentCount()
    {
        var capture = new SqlCapture()
            .ThenScalar(2)
            .ThenRows(
                [7, (int)KnowledgeSourceType.Confluence, "Engineering wiki", "https://acme.atlassian.net/wiki", DBNull.Value, "ENG,OPS", "runbook,loans", "12345", DBNull.Value, DBNull.Value, DBNull.Value, Synced, Synced.AddHours(-1), Disabled, (int)DocumentAudience.SignedIn, Created, 14, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value],
                [8, (int)KnowledgeSourceType.Confluence, "Support wiki", "https://acme.atlassian.net/wiki", DBNull.Value, "SUP", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, (int)DocumentAudience.Project, Created, 0, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value]);

        var page = await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        page.TotalCount.Should().Be(2);
        var first = page.Items[0];
        first.Id.Should().Be(7);
        first.Type.Should().Be(KnowledgeSourceType.Confluence);
        first.Name.Should().Be("Engineering wiki");
        first.BaseUrl.Should().Be("https://acme.atlassian.net/wiki");
        first.SpaceKeys.Should().Equal("ENG", "OPS");
        first.LabelFilter.Should().Equal("runbook", "loans");
        first.RootPageId.Should().Be("12345");
        first.LastSyncedTime.Should().Be(Synced);
        first.LastFullPassTime.Should().Be(Synced.AddHours(-1));
        first.DisabledTime.Should().Be(Disabled, "a disabled source says when");
        first.Audience.Should().Be(DocumentAudience.SignedIn);
        first.DocumentCount.Should().Be(14);
        var second = page.Items[1];
        second.SpaceKeys.Should().Equal("SUP");
        second.LabelFilter.Should().BeEmpty("a source without a label filter imports every label");
        second.RootPageId.Should().BeNull();
        second.DisabledTime.Should().BeNull("an enabled source has no disabled time");
        second.LastSyncedTime.Should().BeNull();
        second.DocumentCount.Should().Be(0);
        first.LastSyncTaskId.Should().BeNull("a source that never synced has no task");
        first.LastSyncState.Should().BeNull();
        first.LastSyncRequestedTime.Should().BeNull();
        first.LastSyncStartedTime.Should().BeNull();
        first.LastSyncFinishedTime.Should().BeNull();
        first.LastSyncFailureCode.Should().BeNull();
        first.LastSyncWarningCount.Should().BeNull();
    }

    [Test]
    public async Task APushSource_IsMapped_WithItsKeyAndTheApiKeysThatMayWrite_AndWithoutASite()
    {
        var capture = new SqlCapture()
            .ThenScalar(1)
            .ThenRows(PushRow(40), PushRow(41));

        var page = await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        var source = page.Items.Should().ContainSingle("two keys are two rows of one source").Subject;
        source.Type.Should().Be(KnowledgeSourceType.Push);
        source.PushKey.Should().Be("crm");
        source.ApiKeyIds.Should().Equal(40, 41);
        source.BaseUrl.Should().BeNull();
        source.SpaceKeys.Should().BeEmpty();
        source.DocumentCount.Should().Be(3);
    }

    private static object[] PushRow(int apiKeyId)
    {
        return
        [
            9, (int)KnowledgeSourceType.Push, "CRM", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, "crm", apiKeyId, 100 + apiKeyId, DBNull.Value, DBNull.Value, DBNull.Value, (int)DocumentAudience.Project, Created, 3,
            DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value
        ];
    }

    [Test]
    public async Task TheLastSync_IsMapped_ForAFailedOne_WithItsCode_AndForASucceededOneWithWarnings_WithTheirCount()
    {
        var capture = new SqlCapture()
            .ThenScalar(3)
            .ThenRows(
                Row(8, 42, BackgroundTaskState.Succeeded, DBNull.Value, 3),
                Row(7, 41, BackgroundTaskState.Failed, "site_unauthorized", DBNull.Value),
                Row(9, 43, BackgroundTaskState.Skipped, "forbidden", DBNull.Value));

        var page = await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        var failed = page.Items[1];
        failed.LastSyncTaskId.Should().Be(41);
        failed.LastSyncState.Should().Be(BackgroundTaskState.Failed);
        failed.LastSyncRequestedTime.Should().Be(Synced.AddMinutes(-2));
        failed.LastSyncStartedTime.Should().Be(Synced.AddMinutes(-1));
        failed.LastSyncFinishedTime.Should().Be(Synced);
        failed.LastSyncFailureCode.Should().Be("site_unauthorized");
        failed.LastSyncWarningCount.Should().BeNull();
        var warned = page.Items[0];
        warned.LastSyncState.Should().Be(BackgroundTaskState.Succeeded);
        warned.LastSyncFailureCode.Should().BeNull();
        warned.LastSyncWarningCount.Should().Be(3);
        var skipped = page.Items[2];
        skipped.LastSyncState.Should().Be(BackgroundTaskState.Skipped);
        skipped.LastSyncFailureCode.Should().Be("forbidden");
    }

    [Test]
    public async Task AWebsite_IsMapped_WithItsAddressAndHowItsPagesAreFound()
    {
        var row = Row(9, 41, BackgroundTaskState.Succeeded, DBNull.Value, DBNull.Value);
        row[1] = (int)KnowledgeSourceType.Website;
        row[3] = "https://docs.example.com/sitemap.xml";
        row[4] = (int)WebsiteReadMode.Sitemap;
        row[5] = DBNull.Value;
        var capture = new SqlCapture()
            .ThenScalar(1)
            .ThenRows(row);

        var page = await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        var source = page.Items.Single();
        source.BaseUrl.Should().Be("https://docs.example.com/sitemap.xml");
        source.WebsiteMode.Should().Be(WebsiteReadMode.Sitemap);
        source.SpaceKeys.Should().BeEmpty();
    }

    private static object[] Row(int id, int taskId, BackgroundTaskState state, object failureCode, object warningCount)
    {
        return
        [
            id, (int)KnowledgeSourceType.Confluence, "Wiki " + id, "https://acme.atlassian.net/wiki", DBNull.Value, "ENG", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, Synced, DBNull.Value, DBNull.Value, (int)DocumentAudience.Project, Created, 1,
            taskId, (int)state, Synced.AddMinutes(-2), Synced.AddMinutes(-1), Synced, failureCode, warningCount, 1
        ];
    }

    [Test]
    public async Task TheDocumentCount_IsACorrelatedCountOfTheSourcesLiveDocuments_InTheSamePageQuery()
    {
        var capture = new SqlCapture().AnsweringCountsWithOne();

        await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        capture.Commands[1].Should().Contain("project_imported_documents").And.Contain("knowledge_source_id")
            .And.Contain("archived_time IS NULL", "an archived document is not counted, nor an archived source listed");
    }

    [TestCase(false, "background_tasks", "ROW_NUMBER() OVER(PARTITION BY b.subject_id ORDER BY b.id DESC)", "b.kind = 6", "LEFT JOIN")]
    [TestCase(true, "BackgroundTasks", "ROW_NUMBER() OVER(PARTITION BY [b].[SubjectId] ORDER BY [b].[Id] DESC)", "[b].[Kind] = 6", "LEFT JOIN")]
    public async Task TheLastSync_IsTheNewestSyncTaskOfEachSource_ReadInThePageQuery_WithoutTheCredentials(bool sqlServer, string table, string newest, string kind, string join)
    {
        var capture = (sqlServer ? SqlCapture.OnSqlServer() : new SqlCapture()).AnsweringCountsWithOne();

        await new GetKnowledgeSourcesHandler(capture.Factory())
            .HandleAsync(new GetKnowledgeSourcesQuery { ProjectId = 4 }, CancellationToken.None);

        capture.Commands.Should().HaveCount(2, "the count, then one page query that carries the last sync: no statement per row");
        capture.Commands[1].Should().Contain(table).And.Contain(newest).And.Contain(kind).And.Contain(join);
        capture.Commands.Should().NotContain(x => x.Contains("encrypted", StringComparison.OrdinalIgnoreCase));
        capture.Commands.Should().NotContain(x => x.Contains("job_id", StringComparison.OrdinalIgnoreCase) || x.Contains("[JobId]"));
    }
}
