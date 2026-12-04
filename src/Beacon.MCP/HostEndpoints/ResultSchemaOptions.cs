using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Beacon.MCP.HostEndpoints;

/// <summary>
/// The JSON options a tool's result schema is exported with (<see cref="HostEndpointToolOptions.DescribeResults"/>): the
/// host's own, so the schema names properties and writes enums the way the endpoint's response does. A controller
/// action is written with MVC's options, any other endpoint with the minimal API ones.
/// </summary>
internal sealed record ResultSchemaOptions(JsonSerializerOptions Controllers, JsonSerializerOptions Endpoints)
{
    public static ResultSchemaOptions From(IServiceProvider services)
    {
        var endpoints = services.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions;
        var controllers = services.GetService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>()?.Value.JsonSerializerOptions;

        return new ResultSchemaOptions(ForSchema(controllers), ForSchema(endpoints));
    }

    // A copy, never the host's instance: strict numbers, because the lenient read-from-string handling would describe
    // every number as "string or integer", and a resolver, which the exporter needs and a bare options object lacks.
    internal static JsonSerializerOptions ForSchema(JsonSerializerOptions? host)
    {
        var options = host == null ? new JsonSerializerOptions(JsonSerializerDefaults.Web) : new JsonSerializerOptions(host);
        options.NumberHandling = JsonNumberHandling.Strict;
        options.TypeInfoResolver ??= new DefaultJsonTypeInfoResolver();
        options.MakeReadOnly();

        return options;
    }
}
