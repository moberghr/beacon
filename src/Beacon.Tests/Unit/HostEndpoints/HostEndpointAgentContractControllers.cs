using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Beacon.Core.HostEndpoints;

namespace Beacon.Tests.Unit.HostEndpoints;

public enum ShelfKind
{
    Open,
    Locked
}

public sealed record ShelfDto(int Id, string Name, ShelfKind Kind, string? Note);

public sealed class ShelfQuery
{
    [Description("Which shelves: Mine or All.")]
    [AllowedValues("Mine", "All")]
    public string? Scope { get; set; }

    [Description("How many to return.")]
    public int? Take { get; set; }

    [AllowedValues("a", "b")]
    public List<string> Tags { get; set; } = [];
}

/// <summary>The shape a minimal API (or a Moberg Warp handler) takes with <c>[AsParameters]</c>: query values only.</summary>
public sealed class ShelfFilter
{
    [Description("Which shelves: Mine or All.")]
    [AllowedValues("Mine", "All")]
    [FromQuery]
    public string? Scope { get; set; }

    [Description("How many to return.")]
    [FromQuery]
    public int? Take { get; set; }
}

public sealed record ShelfMove(
    [property: Description("Where it goes.")]
    [property: AllowedValues("Left", "Right")] string Side,
    [property: AllowedValues(1, 2, 3)] int Level);

[ApiController]
[Route("shelves")]
public sealed class ShelvesController : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = HostEndpointTestHost.ViewThingPolicy)]
    [BeaconTool("shelf_list", Title = "Shelves", Description = "The shelves.", ReadOnly = true)]
    public ActionResult<List<ShelfDto>> List([FromQuery] ShelfQuery query) => new List<ShelfDto> { new(1, query.Scope ?? "any", ShelfKind.Open, null) };

    [HttpGet("{id:int}")]
    [Authorize(Policy = HostEndpointTestHost.ViewThingPolicy)]
    [BeaconTool("shelf_one", Description = "One shelf.", ReadOnly = true)]
    public ActionResult<ShelfDto> One(int id) => new ShelfDto(id, "Top", ShelfKind.Locked, "dusty");

    [HttpPost("move")]
    [Authorize(Policy = HostEndpointTestHost.ViewThingPolicy)]
    [BeaconTool("shelf_move", Description = "Where a shelf would go.", ReadOnly = true)]
    public IActionResult Move([FromBody] ShelfMove move) => Ok(move);

    [HttpGet("count")]
    [Authorize(Policy = HostEndpointTestHost.ViewThingPolicy)]
    [BeaconTool("shelf_count", Description = "How many shelves.", ReadOnly = true)]
    public ActionResult<int> Count() => 3;
}
