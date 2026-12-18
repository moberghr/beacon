using System.Text.Json;
using Beacon.Core.HostEndpoints;

namespace Beacon.MCP.HostEndpoints;

/// <summary>The registry as the administration page reads it: every tool, not filtered by a caller, names and shapes only.</summary>
internal sealed class HostEndpointToolInventoryReader(HostEndpointToolRegistry registry, HostEndpointToolOptions options)
    : IHostEndpointToolInventory
{
    public HostEndpointToolInventory Get()
    {
        var tools = registry.Tools
            .Select(x =>
                new HostEndpointToolDetail(
                    x.Name,
                    x.ToolName,
                    x.Description,
                    x.HttpMethod,
                    x.RouteTemplate,
                    x.ReadOnly,
                    x.Destructive,
                    x.Idempotent,
                    x.Parameters
                        .Select(y =>
                            new HostEndpointToolArgument(
                                y.ArgumentName,
                                y.Source.ToString(),
                                y.Required,
                                y.Description,
                                TypeOf(y.Schema),
                                PropertiesOf(y.Schema)))
                        .ToList(),
                    x.CallerBindings
                        .Select(y => y.Name)
                        .ToList()))
            .ToList();

        return new HostEndpointToolInventory(
            options.ProjectName,
            registry.IsCatalogMode,
            options.NamedToolLimit,
            options.AllowWriteTools,
            tools,
            registry.NotExposed);
    }

    private static string? TypeOf(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object
        && schema.TryGetProperty("type", out var type)
        && type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;

    private static IReadOnlyList<string> PropertiesOf(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("properties", out var properties)
            || properties.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return properties
            .EnumerateObject()
            .Select(x => x.Name)
            .ToList();
    }
}
