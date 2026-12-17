using System.Data.Common;
using System.Text.Json;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Enums;
using Beacon.Core.Models;
using Beacon.Core.SavedQueries;
using Beacon.MCP.SavedQueries;
using Beacon.MCP.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using Moq;
using NUnit.Framework;
using static Beacon.Tests.Unit.SavedQueryTools.SavedQueryTestData;
using Beacon.Core.Mcp;

namespace Beacon.Tests.Unit.SavedQueryTools;

[TestFixture]
public class SavedQueryToolServiceTests
{
    private DocsStore _auditStore = null!;
    private Mock<ISavedQueryToolSource> _source = null!;
    private Mock<ISavedQueryToolExecutor> _executor = null!;
    private List<SavedQueryToolDefinition> _tools = null!;

    [SetUp]
    public void SetUp()
    {
        _auditStore = new DocsStore();
        _tools = [];
        _source = new Mock<ISavedQueryToolSource>();
        _source
            .Setup(x => x.GetToolsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<int> projects, CancellationToken _) =>
                _tools
                    .Where(x => x.ProjectIds.Any(projects.Contains))
                    .Select(x => x with { ProjectIds = x.ProjectIds.Where(projects.Contains).ToList() })
                    .ToList());
        _executor = new Mock<ISavedQueryToolExecutor>();
        _executor
            .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SavedQueryToolExecution(true, null, [new Dictionary<string, object?> { ["month"] = "2026-01", ["total"] = 42m }], false, 1000, ["loans"], 10));
    }

    private List<McpAuditLog> Audits => _auditStore.ListFor<McpAuditLog>();

    [Test]
    public async Task UpToTheLimit_EachToolIsListedByName()
    {
        _tools.Add(LoanBook([1]));
        _tools.Add(Tool("arrears", [Step(1, 10, "SELECT 1")], [1], queryId: 2));

        var tools = await Service([1]).ListToolsAsync(CancellationToken.None);

        tools.Select(x => x.Name).Should().Equal("q_loan_book", "q_arrears");
        tools[0].Annotations!.ReadOnlyHint.Should().BeTrue();
        tools[0].Annotations!.OpenWorldHint.Should().BeFalse();
        tools[0].InputSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()).Should().Equal("from", "to");
    }

    [Test]
    public async Task PastTheLimit_TheCatalogToolsAreListedInstead()
    {
        _tools.Add(LoanBook([1]));
        _tools.Add(Tool("arrears", [Step(1, 10, "SELECT 1")], [1], queryId: 2));

        var tools = await Service([1], namedToolLimit: 1).ListToolsAsync(CancellationToken.None);

        tools.Select(x => x.Name).Should().Equal(SavedQueryToolService.SearchToolName, SavedQueryToolService.RunToolName);
    }

    [Test]
    public async Task ACallerWithoutProjects_SeesNothing_AndTheSourceIsNotAsked()
    {
        _tools.Add(LoanBook([1]));

        var tools = await Service([]).ListToolsAsync(CancellationToken.None);

        tools.Should().BeEmpty();
        _source.Verify(x => x.GetToolsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task TheSource_IsAskedForTheCallersProjectsOnly()
    {
        _tools.Add(LoanBook([1, 2]));

        await Service([2]).ListToolsAsync(CancellationToken.None);

        _source.Verify(x => x.GetToolsAsync(It.Is<IReadOnlyCollection<int>>(y => y.SequenceEqual(new[] { 2 })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ASavedQuery_IsVisibleOnlyWhereTheCallerMayRunStoredSql()
    {
        // The caller reads projects 1 and 2 but may run stored SQL in project 1 only.
        _tools.Add(LoanBook([1, 2]));
        var access = new ProjectAccessScope(
            false,
            new Dictionary<ProjectAction, ProjectSet>
            {
                [ProjectAction.Read] = new([1, 2], false, []),
                [ProjectAction.Run] = new([1], false, [])
            },
            new Dictionary<int, ProjectGrant>
            {
                [1] = new(ProjectRole.Viewer, new HashSet<ProjectAction> { ProjectAction.Read, ProjectAction.Run }),
                [2] = new(ProjectRole.Viewer, new HashSet<ProjectAction> { ProjectAction.Read })
            });
        var service = Service([1, 2], access: access);

        var tools = await service.ListToolsAsync(CancellationToken.None);
        var elsewhere = await service.CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01", "project_id": 2 }"""), CancellationToken.None);

        _source.Verify(x => x.GetToolsAsync(It.Is<IReadOnlyCollection<int>>(y => y.SequenceEqual(new[] { 1 })), It.IsAny<CancellationToken>()), Times.Exactly(2));
        tools.Should().ContainSingle().Which.Name.Should().Be("q_loan_book");
        Text(elsewhere).Should().StartWith("Access denied");
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task ACallerThatMayRunNoStoredSql_SeesNoSavedQueries_AndTheSourceIsNotAsked()
    {
        _tools.Add(LoanBook([1]));

        var tools = await Service([1], access: ProjectAccessScope.None).ListToolsAsync(CancellationToken.None);

        tools.Should().BeEmpty();
        _source.Verify(x => x.GetToolsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task ACall_RunsTheToolWithConvertedArguments_AndAuditsIt()
    {
        _tools.Add(LoanBook([1]));

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        Text(result).Should().Contain("q_loan_book").And.Contain("approved version 3").And.Contain("42");
        var structured = result.StructuredContent!.Value;
        structured.GetProperty("rowCount").GetInt32().Should().Be(1);
        structured.GetProperty("truncated").GetBoolean().Should().BeFalse();
        structured.GetProperty("queryVersionId").GetInt32().Should().Be(100);
        structured.GetProperty("columns")[1].GetProperty("name").GetString().Should().Be("total");
        structured.GetProperty("columns")[1].GetProperty("type").GetString().Should().Be("number");
        structured.GetProperty("rows")[0].GetProperty("total").GetDecimal().Should().Be(42m);

        _executor.Verify(x => x.ExecuteAsync(
            It.Is<SavedQueryToolDefinition>(y => y.McpToolName == "loan_book"),
            1,
            It.Is<IReadOnlyDictionary<string, object?>>(y => (DateTime)y["from"]! == new DateTime(2026, 1, 1)),
            It.IsAny<CancellationToken>()), Times.Once);

        var audit = Audits.Should().ContainSingle().Subject;
        audit.Tool.Should().Be("q_loan_book");
        audit.ProjectId.Should().Be(1);
        audit.DataSourceId.Should().Be(10);
        audit.ResultRowCount.Should().Be(1);
        audit.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task InvalidArguments_AreAToolError_AndAudited()
    {
        _tools.Add(LoanBook([1]));

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("Missing required argument 'to'");
        Audits.Should().ContainSingle(x => x.Tool == "q_loan_book" && x.ErrorMessage != null);
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task InvalidArguments_AreAuditedUnderTheResolvedProjectsRetention_NotTheGlobalOne()
    {
        // Global retention keeps content; project 2 does not. The call names project 2, so its setting must win even
        // though the arguments fail validation.
        _tools.Add(LoanBook([1, 2]));
        var service = Service([1, 2], projectSettings: new Dictionary<int, McpSettingsData> { [2] = new() { RetainQueryContent = false } });

        await service.CallAsync("q_loan_book", Json("""{ "from": "secret-date-value", "project_id": 2 }"""), CancellationToken.None);

        var audit = Audits.Should().ContainSingle().Subject;
        audit.ProjectId.Should().Be(2);
        audit.Parameters.Should().NotContain("secret-date-value");
        Beacon.Core.Services.Retention.McpContentRedactor.IsStructuralAuditParameters(audit.Parameters).Should().BeTrue();
    }

    [Test]
    public async Task WhenTheProjectCannotBeEstablished_TheAuditIsStructural_EvenWithGlobalRetentionOn()
    {
        _tools.Add(LoanBook([1, 2]));
        var service = Service([1, 2]);

        await service.CallAsync("q_loan_book", Json("""{ "from": "secret-date-value", "to": "2026-02-01" }"""), CancellationToken.None);
        await service.CallAsync("q_loan_book", Json("""{ "from": "secret-date-value", "project_id": "two" }"""), CancellationToken.None);

        Audits.Should().HaveCount(2);
        Audits.Should().OnlyContain(x => x.ProjectId == null);
        Audits.Should().OnlyContain(x => !x.Parameters!.Contains("secret-date-value"));
        Audits.Should().OnlyContain(x => Beacon.Core.Services.Retention.McpContentRedactor.IsStructuralAuditParameters(x.Parameters));
    }

    [Test]
    public async Task AToolOutsideTheCallersProjects_IsUnknown_AndAudited()
    {
        _tools.Add(LoanBook([2]));

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("Unknown saved-query tool");
        Audits.Should().ContainSingle(x => x.Tool == "q_loan_book" && x.ErrorMessage != null);
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task AToolInSeveralProjects_NeedsProjectId_AndRejectsAnotherProject()
    {
        _tools.Add(LoanBook([1, 2]));
        var service = Service([1, 2]);

        var ambiguous = await service.CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);
        var foreign = await service.CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01", "project_id": 3 }"""), CancellationToken.None);
        var picked = await service.CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01", "project_id": 2 }"""), CancellationToken.None);

        Text(ambiguous).Should().Contain("Pass project_id");
        Text(foreign).Should().Contain("Access denied");
        picked.IsError.Should().NotBe(true);
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), 2, It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Once);
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), 3, It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
        Audits.Should().HaveCount(3);
    }

    [Test]
    public async Task AFailedExecution_IsAToolError_AndAuditedWithTheError()
    {
        _tools.Add(LoanBook([1]));
        _executor
            .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SavedQueryToolExecution.Failed("Step 1 failed validation: write statement", ["loans"], 10));

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("Step 1 failed validation");
        Audits.Should().ContainSingle().Which.ErrorMessage.Should().Contain("Step 1 failed validation");
    }

    [Test]
    public async Task AnExecutorException_IsAuditedAndSurfacedSafely()
    {
        _tools.Add(LoanBook([1]));
        _executor
            .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new NullReferenceException("internal detail"));

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().NotContain("internal detail");
        Audits.Should().ContainSingle().Which.ErrorMessage.Should().Be("internal detail");
    }

    // A database error can quote row values: thrown as is or wrapped in another exception, its text reaches neither the
    // caller nor the audit row unredacted.
    [TestCase(false)]
    [TestCase(true)]
    public async Task ADatabaseErrorInTheChain_IsRedactedForTheCallerAndTheAudit(bool wrapped)
    {
        _tools.Add(LoanBook([1]));
        const string raw = "23505: duplicate key value violates unique constraint \"loans_borrower_key\" DETAIL: Key (borrower_email)=(ada@example.com) already exists.";
        var database = new FakeDbException(raw);
        Exception thrown = wrapped ? new InvalidOperationException(raw, database) : database;
        _executor
            .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(thrown);

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().StartWith("Query failed: Database error 23505 (integrity constraint violation)").And.NotContain("ada@example.com");
        Audits.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Database error 23505 (integrity constraint violation)").And.NotContain("ada@example.com");
    }

    // An offset is the same instant whether the time follows a 'T' or a space, never read through the server's time
    // zone; a bare value stays unspecified. A '+' decoded as a space leaves no offset to read: refused, not guessed.
    [TestCase("2026-01-31T10:00:00+02:00")]
    [TestCase("2026-01-31 10:00:00+02:00")]
    [TestCase("2026-01-31 10:00:00 +02:00")]
    [TestCase("2026-01-31 08:00:00Z")]
    public async Task ADateTimeWithAnOffset_BindsTheUtcInstant_WhateverSeparatesDateAndTime(string to)
    {
        _tools.Add(LoanBook([1]));
        IReadOnlyDictionary<string, object?>? bound = null;
        _executor
            .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Callback((SavedQueryToolDefinition _, int _, IReadOnlyDictionary<string, object?> values, CancellationToken _) => bound = values)
            .ReturnsAsync(new SavedQueryToolExecution(true, null, [], false, 1000, ["loans"], 10));

        var result = await Service([1]).CallAsync("q_loan_book", Json($$"""{ "from": "2026-01-01 10:00:00", "to": "{{to}}" }"""), CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        bound!["to"].Should().Be(new DateTime(2026, 1, 31, 8, 0, 0, DateTimeKind.Utc));
        ((DateTime)bound["to"]!).Kind.Should().Be(DateTimeKind.Utc);
        bound["from"].Should().Be(new DateTime(2026, 1, 1, 10, 0, 0));
        ((DateTime)bound["from"]!).Kind.Should().Be(DateTimeKind.Unspecified);
    }

    [Test]
    public async Task AnOffsetWhosePlusWasDecodedAsASpace_IsRefused_NotReadAsAnotherTime()
    {
        _tools.Add(LoanBook([1]));

        var result = await Service([1]).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-01-31T10:00:00 02:00" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("'to' must be an ISO 8601 date or date-time string");
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
        Audits.Should().ContainSingle().Which.ErrorMessage.Should().Contain("'to' must be an ISO 8601");
    }

    [Test]
    public async Task InCatalogMode_SearchFindsAToolAndRunSavedQueryRunsIt_AuditedUnderItsToolName()
    {
        _tools.Add(LoanBook([1]));
        _tools.Add(Tool("arrears", [Step(1, 10, "SELECT 1")], [1], queryId: 2));
        var service = Service([1], namedToolLimit: 1);

        var search = await service.CallAsync(SavedQueryToolService.SearchToolName, Json("""{ "query": "loan" }"""), CancellationToken.None);
        var run = await service.CallAsync(SavedQueryToolService.RunToolName, Json("""{ "name": "loan_book", "arguments": { "from": "2026-01-01", "to": "2026-02-01" } }"""), CancellationToken.None);

        var found = search.StructuredContent!.Value.GetProperty("tools");
        found.GetArrayLength().Should().Be(1);
        found[0].GetProperty("name").GetString().Should().Be("loan_book");
        found[0].GetProperty("input_schema").GetProperty("required").GetArrayLength().Should().Be(2);
        run.IsError.Should().NotBe(true, Text(run));
        Audits.Select(x => x.Tool).Should().Equal(SavedQueryToolService.SearchToolName, "q_loan_book");
    }

    [Test]
    public async Task RunSavedQuery_WithAnUnknownName_IsAuditedAsRunSavedQuery()
    {
        _tools.Add(LoanBook([1]));

        var result = await Service([1], namedToolLimit: 0).CallAsync(SavedQueryToolService.RunToolName, Json("""{ "name": "nope" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Audits.Should().ContainSingle(x => x.Tool == SavedQueryToolService.RunToolName);
    }

    [TestCase("""{ "name": "loan_book", "arguments": "{\"from\":\"2026-01-01\",\"to\":\"2026-02-01\"}" }""")]
    [TestCase("""{ "name": "loan_book", "arguments": ["2026-01-01", "2026-02-01"] }""")]
    [TestCase("""{ "name": "loan_book", "arguments": 1 }""")]
    public async Task RunSavedQuery_WithArgumentsThatAreNotAnObject_IsRefused_NotRunWithout_AndAudited(string json)
    {
        _tools.Add(LoanBook([1]));

        var result = await Service([1], namedToolLimit: 0).CallAsync(SavedQueryToolService.RunToolName, Json(json), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().StartWith("Invalid arguments: 'arguments' must be a JSON object");
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
        // No project is established yet, so the row records the error's class, not its text.
        Audits.Should().ContainSingle(x => x.Tool == SavedQueryToolService.RunToolName)
            .Which.ErrorMessage.Should().Be("validation");
    }

    [TestCase("""{ "name": "loan_book", "arguments": null }""")]
    [TestCase("""{ "name": "loan_book" }""")]
    public async Task RunSavedQuery_WithNullOrNoArguments_ReachesTheQuerysOwnArgumentCheck(string json)
    {
        _tools.Add(LoanBook([1]));

        var result = await Service([1], namedToolLimit: 0).CallAsync(SavedQueryToolService.RunToolName, Json(json), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().NotContain("'arguments' must be a JSON object");
        Audits.Should().ContainSingle(x => x.Tool == "q_loan_book");
    }

    // MaxConcurrentQueriesPerKey: a run over the caller's limit is refused before the executor, and audited (§1.7).
    [Test]
    public async Task ARunOverTheConcurrencyLimit_IsRefusedBeforeTheExecutor_AndAudited()
    {
        _tools.Add(LoanBook([1]));
        var limiter = new McpQueryConcurrencyLimiter();
        using var running = limiter.TryAcquire("user:11", 1);
        var settings = new Dictionary<int, McpSettingsData> { [1] = new McpSettingsData { RetainQueryContent = true, MaxConcurrentQueriesPerKey = 1 } };

        var result = await Service([1], projectSettings: settings, limiter: limiter).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be(McpQueryConcurrencyLimiter.RefusalMessage);
        _executor.Verify(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()), Times.Never);
        Audits.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Tool = "q_loan_book", ErrorMessage = McpQueryConcurrencyLimiter.RefusalMessage, ProjectId = (int?)1 },
            x => x.ExcludingMissingMembers());
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ARun_ReleasesItsSlot_WhetherTheExecutorSucceedsOrThrows(bool executorThrows)
    {
        _tools.Add(LoanBook([1]));
        var limiter = new McpQueryConcurrencyLimiter();
        if (executorThrows)
        {
            _executor
                .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("the warehouse went away"));
        }

        var result = await Service([1], limiter: limiter).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        (result.IsError ?? false).Should().Be(executorThrows);
        limiter.InFlight("user:11").Should().Be(0);
    }

    // MaxResultBytes: the project's resolved budget bounds what is returned; a larger result comes back with fewer rows,
    // marked as truncated by size, never as a failure.
    [Test]
    public async Task AResultOverTheProjectsMaxResultBytes_ReturnsFewerRows_TruncatedBySize()
    {
        _tools.Add(LoanBook([1]));
        var rows = Enumerable.Range(1, 40)
            .Select(x => new Dictionary<string, object?> { ["id"] = x, ["note"] = new string('x', 500) })
            .ToList();
        _executor
            .Setup(x => x.ExecuteAsync(It.IsAny<SavedQueryToolDefinition>(), It.IsAny<int>(), It.IsAny<IReadOnlyDictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SavedQueryToolExecution(true, null, rows, false, 1000, ["loans"], 10));
        var settings = new Dictionary<int, McpSettingsData> { [1] = new McpSettingsData { RetainQueryContent = true, MaxResultBytes = 4096 } };

        var result = await Service([1], projectSettings: settings).CallAsync("q_loan_book", Json("""{ "from": "2026-01-01", "to": "2026-02-01" }"""), CancellationToken.None);

        result.IsError.Should().NotBe(true);
        Text(result).Should().Contain("_Further rows omitted — response size budget reached._");
        var structured = result.StructuredContent!.Value;
        structured.GetProperty("truncated").GetBoolean().Should().BeTrue();
        structured.GetProperty("rowsOmittedForSize").GetBoolean().Should().BeTrue();
        structured.GetProperty("rows").GetArrayLength().Should().BeInRange(1, 39);
        (System.Text.Encoding.UTF8.GetByteCount(Text(result)) + System.Text.Encoding.UTF8.GetByteCount(structured.GetRawText()))
            .Should().BeLessThanOrEqualTo(4096, "the text and the structured payload together stay within MaxResultBytes");
    }

    [TestCase("q_anything", true)]
    [TestCase("search_saved_queries", true)]
    [TestCase("run_saved_query", true)]
    [TestCase("query", false)]
    [TestCase("api_thing", false)]
    [TestCase(null, false)]
    public void Handles_OnlyItsOwnNames(string? name, bool expected)
    {
        SavedQueryToolService.Handles(name).Should().Be(expected);
    }

    private static SavedQueryToolDefinition LoanBook(IReadOnlyList<int> projects) =>
        Tool("loan_book", [Step(1, 10, "SELECT * FROM loans WHERE issued >= {from} AND issued < {to}", Parameter("from", ParameterType.DateTime), Parameter("to", ParameterType.DateTime))], projects);

    // The caller's project access defaults to reading and running stored SQL in each of its projects.
    private SavedQueryToolService Service(
        List<int> allowedProjects,
        int namedToolLimit = 25,
        IReadOnlyDictionary<int, McpSettingsData>? projectSettings = null,
        ProjectAccessScope? access = null,
        McpQueryConcurrencyLimiter? limiter = null)
    {
        var projectContext = new McpProjectContext { AllowedProjectIds = allowedProjects, UserId = 11 };
        var settingsProvider = SettingsProviderMock.Create(new McpSettingsData { RetainQueryContent = true }, projectSettings: projectSettings);
        var audit = new McpAuditService(
            _auditStore.Factory().Object,
            settingsProvider.Object,
            new HttpContextAccessor(),
            Options.Create(new McpDeploymentOptions()),
            NullLogger<McpAuditService>.Instance, new McpAuditOutcome(), Options.Create(new BeaconTelemetryOptions()), NullLoggerFactory.Instance, TestMcpAudit.ContentHasher, new McpStatementLog());
        var configuration = new BeaconConfiguration { SavedQueryTools = new SavedQueryToolOptions { NamedToolLimit = namedToolLimit } };

        var evaluator = TestProjectAccess.Evaluator(access ?? TestProjectAccess.ReadableIn([.. allowedProjects]));

        return new SavedQueryToolService(_source.Object, _executor.Object, projectContext, evaluator, audit, SettingsProviderMock.Unshared(settingsProvider.Object), limiter ?? new McpQueryConcurrencyLimiter(), NullLogger<SavedQueryToolService>.Instance, configuration);
    }

    private static Dictionary<string, JsonElement> Json(string json) =>
        JsonDocument.Parse(json).RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(x => x.Text));

    private sealed class FakeDbException(string message) : DbException(message);
}
