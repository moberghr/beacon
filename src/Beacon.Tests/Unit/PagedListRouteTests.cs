using System.Text.Json;
using Beacon.Core.Handlers.KnowledgeSources;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// Every route that answers a page takes <c>Page</c>, <c>PageSize</c> and <c>Sort</c>. A list query declared with a primary
/// constructor binds only that constructor's parameters, so its inherited paging is silently ignored. Read from the
/// committed OpenAPI document, which <c>OpenApiSnapshotTests</c> keeps equal to the served one.
/// </summary>
[TestFixture]
public class PagedListRouteTests
{
    private static readonly string[] PagingParameters = ["Page", "PageSize", "Sort"];

    [Test]
    public void EveryPagedListRoute_TakesPageSizeAndSort()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(OpenApiPath()));
        var routes = document.RootElement.GetProperty("paths").EnumerateObject()
            .Where(x => x.Value.TryGetProperty("get", out var operation) && AnswersAPage(operation))
            .ToList();
        var incomplete = routes
            .Where(x => PagingParameters.Except(QueryParametersOf(x.Value.GetProperty("get"))).Any())
            .Select(x => x.Name)
            .ToList();

        routes.Should().HaveCountGreaterThan(30, "the lists are recognised by their response schema");
        incomplete.Should().BeEmpty("a list query binds its properties: it has a parameterless constructor");
    }

    [Test]
    public async Task GetKnowledgeSourcesQuery_KeepsItsReleasedShape_AndBindsItsPaging()
    {
        // Released in 5.2 and 5.3 as a positional record: hosts may construct and deconstruct it.
        var released = new GetKnowledgeSourcesQuery(4);
        released.Deconstruct(out var projectId);
        projectId.Should().Be(4);

        GetKnowledgeSourcesQuery? bound = null;
        var endpoint = RequestDelegateFactory.Create(([AsParameters] GetKnowledgeSourcesQuery query) => { bound = query; });
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.QueryString = new QueryString("?projectId=7&page=3&pageSize=5&sort=name");
        await endpoint.RequestDelegate(http);

        bound.Should().Be(new GetKnowledgeSourcesQuery(7) { Page = 3, PageSize = 5, Sort = "name" });
    }

    private static bool AnswersAPage(JsonElement operation)
    {
        return operation.GetProperty("responses").TryGetProperty("200", out var ok)
            && ok.TryGetProperty("content", out var content)
            && content.TryGetProperty("application/json", out var json)
            && json.TryGetProperty("schema", out var schema)
            && schema.TryGetProperty("$ref", out var reference)
            && reference.GetString()!.Contains("/PagedListOf", StringComparison.Ordinal);
    }

    private static List<string> QueryParametersOf(JsonElement operation)
    {
        return operation.TryGetProperty("parameters", out var parameters)
            ? parameters.EnumerateArray()
                .Where(x => x.GetProperty("in").GetString() == "query")
                .Select(x => x.GetProperty("name").GetString()!)
                .ToList()
            : [];
    }

    private static string OpenApiPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "src", "Beacon.UI", "web", "openapi.json");
    }
}
