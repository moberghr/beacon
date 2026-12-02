using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Beacon.Core.HostEndpoints;
using Beacon.MCP.HostEndpoints;

namespace Beacon.Tests.Unit.HostEndpoints;

/// <summary>
/// What a host says to an agent beyond the description: the tool's display title, the values an argument takes
/// (<c>[AllowedValues]</c> as a schema <c>enum</c>), what an argument means where only an attribute can say it, and,
/// when the host asks for it, the schema of what a call returns.
/// </summary>
[TestFixture]
public class HostEndpointAgentContractTests
{
    private static readonly Type[] Controllers = [typeof(ShelvesController)];

    [Test]
    public async Task Title_IsTheHosts_AndTheNameWhenItSetsNone()
    {
        await using var host = await HostEndpointTestHost.StartAsync(
            Controllers,
            mapDefaultMinimalApis: false,
            map: x => x.MapGet("/minimal/titled", () => Results.Ok())
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool(new BeaconToolMetadata("minimal_titled", "A titled read.", readOnly: true) { Title = "  Titled read " }));

        host.Tool("shelf_list").ToProtocolTool().Title.Should().Be("Shelves");
        host.Tool("shelf_one").ToProtocolTool().Title.Should().Be("shelf_one");
        host.Tool("minimal_titled").ToProtocolTool().Title.Should().Be("Titled read");
    }

    [Test]
    public async Task AllowedValues_BecomeTheSchemasEnum_ForAQueryValueAndABodyProperty()
    {
        await using var host = await HostEndpointTestHost.StartAsync(Controllers, mapDefaultMinimalApis: false);

        var query = host.Tool("shelf_list").InputSchema.GetProperty("properties");
        Strings(query.GetProperty("Scope").GetProperty("enum")).Should().Equal("Mine", "All");
        query.GetProperty("Scope").GetProperty("description").GetString().Should().Be("Which shelves: Mine or All.");
        query.GetProperty("Take").TryGetProperty("enum", out _).Should().BeFalse();
        // The attribute is about the whole value: a list is not described as one of the values.
        query.GetProperty("Tags").TryGetProperty("enum", out _).Should().BeFalse();

        var body = host.Tool("shelf_move").InputSchema.GetProperty("properties").GetProperty("move").GetProperty("properties");
        Strings(body.GetProperty("side").GetProperty("enum")).Should().Equal("Left", "Right");
        body.GetProperty("side").GetProperty("description").GetString().Should().Be("Where it goes.");
        body.GetProperty("level").GetProperty("enum").EnumerateArray().Select(x => x.GetInt32()).Should().Equal(1, 2, 3);
    }

    [Test]
    public async Task AllowedValues_AndDescription_AreReadFromAMinimalApisParametersAndItsAsParametersModel()
    {
        await using var host = await HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            services: x => x.AddEndpointsApiExplorer(),
            map: x =>
            {
                x.MapGet("/minimal/shelves", ([AsParameters] ShelfFilter query) => Results.Ok(query.Scope))
                    .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                    .WithBeaconTool("minimal_shelves", "Shelves by scope.", readOnly: true);
                x.MapGet("/minimal/side", ([System.ComponentModel.Description("Which side.")][AllowedValues("Left", "Right")] string side) => Results.Ok(side))
                    .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                    .WithBeaconTool("minimal_side", "One side.", readOnly: true);
            });

        // No XML documentation and no model metadata here: the attribute is the only description there is.
        var model = host.Tool("minimal_shelves").InputSchema.GetProperty("properties");
        model.GetProperty("Scope").GetProperty("description").GetString().Should().Be("Which shelves: Mine or All.");
        Strings(model.GetProperty("Scope").GetProperty("enum")).Should().Equal("Mine", "All");
        model.GetProperty("Take").GetProperty("description").GetString().Should().Be("How many to return.");

        var side = host.Tool("minimal_side").InputSchema.GetProperty("properties").GetProperty("side");
        Strings(side.GetProperty("enum")).Should().Equal("Left", "Right");
    }

    [Test]
    public async Task ByDefault_NoToolHasAnOutputSchema()
    {
        await using var host = await HostEndpointTestHost.StartAsync(Controllers, mapDefaultMinimalApis: false);

        host.Registry.Tools.Should().OnlyContain(x => x.OutputSchema == null);
        host.Tool("shelf_one").ToProtocolTool().OutputSchema.Should().BeNull();
    }

    [Test]
    public async Task DescribeResults_GivesTheDeclaredResultsSchema_WrittenAsTheHostWritesIt()
    {
        await using var host = await HostEndpointTestHost.StartAsync(
            Controllers,
            mapDefaultMinimalApis: false,
            configure: x => x.DescribeResults = true,
            services: x =>
            {
                x.AddEndpointsApiExplorer();
                x.ConfigureHttpJsonOptions(y => y.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            },
            map: x => x.MapGet("/minimal/shelf", () => new ShelfDto(1, "Top", ShelfKind.Open, null))
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("minimal_shelf", "One shelf, typed.", readOnly: true));

        // An object is described as it is, with the host's property names.
        var one = host.Tool("shelf_one").ToProtocolTool().OutputSchema!.Value;
        one.GetProperty("type").GetString().Should().Be("object");
        one.GetProperty("properties").EnumerateObject().Select(x => x.Name).Should().Equal("id", "name", "kind", "note");
        one.GetProperty("properties").GetProperty("id").GetProperty("type").GetString().Should().Be("integer");

        // An array is described as { "items": [...] }, the shape its structured content has.
        var list = host.Tool("shelf_list").OutputSchema!.Value;
        list.GetProperty("type").GetString().Should().Be("object");
        list.GetProperty("required").EnumerateArray().Select(x => x.GetString()).Should().Equal("items");
        list.GetProperty("properties").GetProperty("items").GetProperty("type").GetString().Should().Be("array");

        // A minimal API's result is written with the minimal API JSON options: here, enums as their names.
        var minimal = host.Tool("minimal_shelf").OutputSchema!.Value;
        Strings(minimal.GetProperty("properties").GetProperty("kind").GetProperty("enum")).Should().Equal("Open", "Locked");

        // Nothing declared (IActionResult), and a scalar, which has no structured content: no schema.
        host.Tool("shelf_move").OutputSchema.Should().BeNull();
        host.Tool("shelf_count").OutputSchema.Should().BeNull();
    }

    [Test]
    public async Task ADescribedResult_MatchesWhatTheCallReturns()
    {
        await using var host = await HostEndpointTestHost.StartAsync(
            Controllers,
            mapDefaultMinimalApis: false,
            configure: x => x.DescribeResults = true);

        var schema = host.Tool("shelf_list").OutputSchema!.Value;
        var mapped = HostEndpointToolService.MapResult(
            host.Tool("shelf_list"),
            new HostEndpointDispatchResult(HostEndpointDispatchOutcome.Completed, 200, "application/json", "[{\"id\":1,\"name\":\"any\",\"kind\":0,\"note\":null}]"u8.ToArray()),
            1_048_576,
            TimeSpan.FromSeconds(30));

        var structured = JsonSerializer.SerializeToElement(mapped.Result.StructuredContent);
        structured.EnumerateObject().Select(x => x.Name).Should().Equal(schema.GetProperty("properties").EnumerateObject().Select(x => x.Name));
        structured.GetProperty("items")[0].EnumerateObject().Select(x => x.Name)
            .Should().Equal(schema.GetProperty("properties").GetProperty("items").GetProperty("items").GetProperty("properties").EnumerateObject().Select(x => x.Name));
    }

    private static IEnumerable<string?> Strings(JsonElement array) => array.EnumerateArray().Select(x => x.GetString());
}
