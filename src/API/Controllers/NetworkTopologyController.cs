using API.Security;
using Microsoft.AspNetCore.Mvc;
using Model.Exceptions;
using Model.Topology;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// The network topology map (S83, M112): the graph, and the locations and subnets a user declares to refine it. Thin: the
/// placement, the validation and the entity scope are <see cref="INetworkTopologyService"/>'s. Reading the map needs the
/// <c>hosts</c> permission, because it shows nothing a hosts reader cannot already see; declaring locations and subnets needs
/// <c>hosts_create</c>, the permission to add a host, because it decides where every host is drawn.
/// </summary>
[PermissionAuthorize("hosts")]
[ApiController]
[Route("NetworkTopology")]
public class NetworkTopologyController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    INetworkTopologyService topology)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    [PermissionAuthorize("hosts")]
    [HttpGet]
    [Route("Graph")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(TopologyGraph))]
    public Task<IActionResult> GetGraph(CancellationToken ct = default) =>
        RunAsync("built the topology graph", async () => Ok(await topology.GetGraphAsync(ct)));

    [PermissionAuthorize("hosts")]
    [HttpGet]
    [Route("Locations")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NetworkLocationDto>))]
    public Task<IActionResult> GetLocations(CancellationToken ct = default) =>
        RunAsync("listed network locations", async () => Ok(await topology.GetLocationsAsync(ct)));

    [PermissionAuthorize("hosts_create")]
    [HttpPost]
    [Route("Locations")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(NetworkLocationDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> CreateLocation([FromBody] NetworkLocationRequest request, CancellationToken ct = default) =>
        RunAsync("created a network location", async () =>
        {
            var created = await topology.CreateLocationAsync(request, ct);
            return Created($"NetworkTopology/Locations/{created.Id}", created);
        });

    [PermissionAuthorize("hosts_create")]
    [HttpPut]
    [Route("Locations/{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NetworkLocationDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> UpdateLocation(int id, [FromBody] NetworkLocationRequest request, CancellationToken ct = default) =>
        RunAsync("changed a network location", async () => Ok(await topology.UpdateLocationAsync(id, request, ct)));

    [PermissionAuthorize("hosts_delete")]
    [HttpDelete]
    [Route("Locations/{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> DeleteLocation(int id, CancellationToken ct = default) =>
        RunAsync("deleted a network location", async () =>
        {
            await topology.DeleteLocationAsync(id, ct);
            return NoContent();
        });

    [PermissionAuthorize("hosts")]
    [HttpGet]
    [Route("Links")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NetworkLinkDto>))]
    public Task<IActionResult> GetLinks(CancellationToken ct = default) =>
        RunAsync("listed network links", async () => Ok(await topology.GetLinksAsync(ct)));

    [PermissionAuthorize("hosts_create")]
    [HttpPost]
    [Route("Links")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(NetworkLinkDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> CreateLink([FromBody] NetworkLinkRequest request, CancellationToken ct = default) =>
        RunAsync("linked two network segments", async () =>
        {
            var created = await topology.CreateLinkAsync(request, ct);
            return Created($"NetworkTopology/Links/{created.Id}", created);
        });

    [PermissionAuthorize("hosts_delete")]
    [HttpDelete]
    [Route("Links/{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> DeleteLink(int id, CancellationToken ct = default) =>
        RunAsync("deleted a network link", async () =>
        {
            await topology.DeleteLinkAsync(id, ct);
            return NoContent();
        });

    [PermissionAuthorize("hosts")]
    [HttpGet]
    [Route("Segments")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NetworkSegmentDto>))]
    public Task<IActionResult> GetSegments(CancellationToken ct = default) =>
        RunAsync("listed network segments", async () => Ok(await topology.GetSegmentsAsync(ct)));

    [PermissionAuthorize("hosts_create")]
    [HttpPost]
    [Route("Segments")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(NetworkSegmentDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> CreateSegment([FromBody] NetworkSegmentRequest request, CancellationToken ct = default) =>
        RunAsync("created a network segment", async () =>
        {
            var created = await topology.CreateSegmentAsync(request, ct);
            return Created($"NetworkTopology/Segments/{created.Id}", created);
        });

    [PermissionAuthorize("hosts_create")]
    [HttpPut]
    [Route("Segments/{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NetworkSegmentDto))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> UpdateSegment(int id, [FromBody] NetworkSegmentRequest request, CancellationToken ct = default) =>
        RunAsync("changed a network segment", async () => Ok(await topology.UpdateSegmentAsync(id, request, ct)));

    [PermissionAuthorize("hosts_delete")]
    [HttpDelete]
    [Route("Segments/{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<IActionResult> DeleteSegment(int id, CancellationToken ct = default) =>
        RunAsync("deleted a network segment", async () =>
        {
            await topology.DeleteSegmentAsync(id, ct);
            return NoContent();
        });

    /// <summary>How many hosts in the caller's scope a CIDR would hold, for the editor's live "N hosts matched".</summary>
    [PermissionAuthorize("hosts")]
    [HttpGet]
    [Route("Segments/Match")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(int))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public Task<IActionResult> CountMatches([FromQuery] string? cidr, CancellationToken ct = default) =>
        RunAsync("counted hosts in a network", async () => Ok(await topology.CountHostsInAsync(cidr ?? string.Empty, ct)));

    private async Task<IActionResult> RunAsync(string what, Func<Task<IActionResult>> action)
    {
        var user = GetUser();
        try
        {
            var result = await action();
            Logger.Information("User:{User} {What}", user.Value, what);
            return result;
        }
        catch (InvalidParameterException ex)
        {
            // The parameter's name only: the value is the caller's text.
            Logger.Warning("User:{User} sent an invalid {Parameter} while trying to have {What}", user.Value, ex.ParameterName, what);
            return BadRequest(ex.Message);
        }
        catch (DataNotFoundException)
        {
            return NotFound();
        }
        catch (DataAlreadyExistsException ex)
        {
            return Conflict(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Error(ex, "Unknown error while the user {What}", what);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
