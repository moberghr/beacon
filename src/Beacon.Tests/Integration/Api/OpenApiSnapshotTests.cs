using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;

namespace Beacon.Tests.Integration.Api;

/// <summary>
/// The React app generates its API types from <c>src/Beacon.UI/web/openapi.json</c>, not from a running host. This test
/// keeps that file equal to the document the host serves, so an endpoint, request or result that changes without the
/// snapshot fails here. Re-record with <c>BEACON_RECORD_OPENAPI=1 dotnet test --filter OpenApiSnapshotTests</c> (with
/// <c>BEACON_TEST_CONNECTION_STRING</c> naming a PostgreSQL database the host can start on), then
/// run <c>npm run codegen</c> in <c>src/Beacon.UI/web</c> and commit both files.
/// </summary>
[TestFixture]
[Category("Phase1Contract")]
public class OpenApiSnapshotTests
{
    private const string RecordVariable = "BEACON_RECORD_OPENAPI";
    private const string RequireVariable = "BEACON_REQUIRE_HOST_TESTS";

    private static readonly JsonSerializerOptions SnapshotFormat = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private BeaconWebApplicationFactory? _factory;
    private WebApplicationFactory<Program>? _host;
    private HttpClient? _client;

    // The host needs a database to start. Without one configured the fixture is skipped, as the other host tests are on
    // a machine without PostgreSQL; with one, or where BEACON_REQUIRE_HOST_TESTS is set (the pull request build), a host
    // that cannot start fails: an inconclusive run would let a stale snapshot through.
    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
#if NET11_0_OR_GREATER
        // ASP.NET Core 11 writes OpenAPI 3.2, ASP.NET Core 10 writes 3.1: the snapshot is the net10.0 document, as the
        // migrations are scaffolded with net10.0. The same endpoints are mapped on both.
        Assert.Ignore("The OpenAPI snapshot is recorded and compared on net10.0.");
#endif
        var hasDatabase = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable(BeaconWebApplicationFactory.TestConnectionStringEnvVar));
        var required = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RequireVariable));
        if (!hasDatabase && !required)
        {
            Assert.Ignore($"No test database: set {BeaconWebApplicationFactory.TestConnectionStringEnvVar} to compare the OpenAPI snapshot.");
        }

        _factory = new BeaconWebApplicationFactory();
        // The whole surface, as in OpenApiContractTests: these endpoints are mapped only on a host that turned them on.
        _host = _factory.WithWebHostBuilder(x => x
            .UseSetting("Beacon:Migrations:Enabled", "true")
            .UseSetting("Beacon:KnowledgeSources:Enabled", "true")
            .UseSetting("Beacon:KnowledgeSources:Push:Enabled", "true")
            .UseSetting("Beacon:KnowledgeSources:QuestionAnswers:Enabled", "true")
            .UseSetting("Beacon:KnowledgeSources:Upload:Enabled", "true")
            // The sample lists /openapi among Beacon's own paths, where a database without users answers every request
            // with the first-run setup redirect. Here the document is a plain host route (it is anonymous in this host).
            .UseSetting("Beacon:Authentication:AdditionalPaths:1", "/warp")
            .UseSetting("Beacon:Embed:Enabled", "true")
            .UseSetting("Beacon:Embed:SigningKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        _client = _host.CreateClient();

        // The sample host does not migrate Beacon's schema itself, and serving any Beacon route reads it.
        Beacon.Core.ServiceConfiguration.UseBeacon(_host.Services, createSchema: true);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        _client?.Dispose();
        _host?.Dispose();
        _factory?.Dispose();
    }

    [Test]
    public async Task CommittedSnapshot_MatchesTheServedDocument()
    {
        var served = Normalize(await _client!.GetStringAsync("/openapi/v1.json"));
        var path = SnapshotPath();

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RecordVariable)))
        {
            await File.WriteAllTextAsync(path, served, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Pass($"Recorded {path}.");
        }

        File.Exists(path).Should().BeTrue($"the snapshot is committed at {path}; record it with {RecordVariable}=1");
        var committed = Normalize(await File.ReadAllTextAsync(path));

        (committed == served).Should().BeTrue(
            $"src/Beacon.UI/web/openapi.json must equal the served OpenAPI document ({FirstDifference(committed, served)}). "
            + $"Re-record with {RecordVariable}=1, run `npm run codegen` in src/Beacon.UI/web and commit both files.");
    }

    // The document's own order is kept (it follows the endpoint mapping, which is stable); only the formatting is fixed.
    private static string Normalize(string json)
    {
        var node = JsonNode.Parse(json) ?? throw new InvalidOperationException("The OpenAPI document is empty.");
        // The host's address differs per run and is no part of the contract.
        (node as JsonObject)?.Remove("servers");

        return node.ToJsonString(SnapshotFormat).ReplaceLineEndings("\n") + "\n";
    }

    private static string FirstDifference(string committed, string served)
    {
        var committedLines = committed.Split('\n');
        var servedLines = served.Split('\n');
        var shared = Math.Min(committedLines.Length, servedLines.Length);
        for (var i = 0; i < shared; i++)
        {
            if (committedLines[i] != servedLines[i])
            {
                return $"first difference at line {i + 1}: committed `{committedLines[i].Trim()}`, served `{servedLines[i].Trim()}`";
            }
        }

        return $"the committed file has {committedLines.Length} lines, the served document {servedLines.Length}";
    }

    private static string SnapshotPath()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        if (directory == null)
        {
            throw new InvalidOperationException("The repository root (Beacon.slnx) was not found above the test directory.");
        }

        return Path.Combine(directory.FullName, "src", "Beacon.UI", "web", "openapi.json");
    }
}
