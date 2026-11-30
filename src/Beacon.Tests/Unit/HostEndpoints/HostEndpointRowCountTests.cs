using System.Text.Json.Nodes;
using FluentAssertions;
using NUnit.Framework;
using Beacon.MCP.HostEndpoints;
using Beacon.MCP.Tools;

namespace Beacon.Tests.Unit.HostEndpoints;

/// <summary>The row count a host endpoint tool call leaves in the MCP audit.</summary>
[TestFixture]
public class HostEndpointRowCountTests
{
    // A top-level array reaches the result wrapped as { "items": [...] }.
    [TestCase("""{"items":[{"id":1},{"id":2},{"id":3}]}""", 3)]
    [TestCase("""{"items":[]}""", 0)]
    [TestCase("""{"data":[{"id":1}],"totalCount":40,"page":1,"hasMore":true,"next":null}""", 1)]
    public void AList_IsCounted(string json, int expected)
    {
        HostEndpointToolService.RowCountOf(ToolHelper.Success(json, JsonNode.Parse(json))).Should().Be(expected);
    }

    [TestCase("""{"id":1,"name":"Loan","tags":["a","b"]}""", TestName = "one record holding a list")]
    [TestCase("""{"loans":[{"id":1}],"customers":[{"id":2}]}""", TestName = "two lists")]
    [TestCase("""{"items":[{"id":1}],"paging":{"page":1}}""", TestName = "a list beside an object")]
    [TestCase("""{"id":1}""", TestName = "no list")]
    public void AnythingElse_IsNotCounted(string json)
    {
        HostEndpointToolService.RowCountOf(ToolHelper.Success(json, JsonNode.Parse(json))).Should().BeNull();
    }

    [Test]
    public void TextAndErrors_AreNotCounted()
    {
        HostEndpointToolService.RowCountOf(ToolHelper.Success("plain text")).Should().BeNull();
        HostEndpointToolService.RowCountOf(ToolHelper.Error("HTTP 500")).Should().BeNull();
    }
}
