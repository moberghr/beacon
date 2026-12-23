using System.Text.Json;
using FluentAssertions;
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
        incomplete.Should().BeEmpty("a list query declares its filters as init properties, never in a primary constructor");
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
