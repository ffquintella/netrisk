using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using API.Security;
using DAL.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Model.Integrations;
using ServerServices.Integrations.Connectors;
using ServerServices.Interfaces;
using ILogger = Serilog.ILogger;

namespace API.Controllers;

/// <summary>
/// Plugin-hosted integration connectors (connector spec S4 §6; T11), under <c>configuration</c> like every integration and
/// with the routes /Tenable has. A manual sync is only queued here (202) — the job host runs it under the global background
/// principal. The probe runs here, only against a stored connection. Refusals are <c>{ error, message, field }</c> with the
/// Tenable codes where they apply; no response ever carries a secret value.
/// </summary>
[ApiController]
[PermissionAuthorize("configuration")]
[Route("[controller]")]
public class ConnectorsController(
    ILogger logger,
    IHttpContextAccessor httpContextAccessor,
    IUsersService usersService,
    IConnectorConnectionService service)
    : ApiBaseController(logger, httpContextAccessor, usersService)
{
    /// <summary>The connector plugins installed on this host, with their editors.</summary>
    [HttpGet]
    [Route("kinds")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ConnectorKindView>))]
    public Task<ActionResult<List<ConnectorKindView>>> GetKinds(CancellationToken ct = default) =>
        Run("listing connector plugins", () => service.GetKindsAsync(ct));

    [HttpGet]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ConnectorConnectionView>))]
    public Task<ActionResult<List<ConnectorConnectionView>>> GetAll([FromQuery] string? kind = null,
        CancellationToken ct = default) =>
        Run("listing connector connections", () => service.GetConnectionsAsync(kind, ct));

    [HttpGet]
    [Route("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ConnectorConnectionView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<ConnectorConnectionView>> Get(int id, CancellationToken ct = default) =>
        Run($"reading connector connection {id}", () => service.GetConnectionAsync(id, ct));

    [HttpPost]
    [Route("")]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ConnectorConnectionView))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ConnectorConnectionView>> Create([FromBody] ConnectorConnectionUpsert? request,
        CancellationToken ct = default)
    {
        var result = await Run("creating a connector connection", () => service.CreateConnectionAsync(Required(request), ct));
        if (result.Result is not OkObjectResult { Value: ConnectorConnectionView created }) return result;

        Logger.Information("User:{User} created connector connection {Id} ({Kind})", GetUser().Value, created.Id, created.Kind);
        return Created($"Connectors/{created.Id}", created);
    }

    [HttpPut]
    [Route("{id:int}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ConnectorConnectionView))]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ConnectorConnectionView>> Update(int id, [FromBody] ConnectorConnectionUpsert? request,
        CancellationToken ct = default)
    {
        var result = await Run($"updating connector connection {id}",
            () => service.UpdateConnectionAsync(id, Required(request), ct));
        if (result.Result is OkObjectResult { Value: ConnectorConnectionView updated })
            Logger.Information("User:{User} updated connector connection {Id} (configuration version {Version})",
                GetUser().Value, id, updated.ConfigVersion);
        return result;
    }

    [HttpDelete]
    [Route("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct = default)
    {
        var result = await Run($"deleting connector connection {id}", async () =>
        {
            await service.DeleteConnectionAsync(id, ct);
            return true;
        });
        if (result.Result is not OkObjectResult) return result.Result!;

        Logger.Information("User:{User} deleted connector connection {Id}", GetUser().Value, id);
        return NoContent();
    }

    /// <summary>
    /// The probe of the stored connection. There is deliberately no body: unsaved values are never tested (S2 §2.4). Each
    /// step's text is in the request's Accept-Language when it names a culture the host knows, else the profile language.
    /// </summary>
    [HttpPost]
    [Route("{id:int}/test")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ConnectorTestResultView))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<ConnectorTestResultView>> Test(int id, CancellationToken ct = default) =>
        Run($"testing connector connection {id}", () =>
        {
            // Run's GetUser() has set the profile language; a valid request culture wins for this request only.
            if (ConnectorStrings.RequestCulture(Request.Headers.AcceptLanguage.ToString()) is { } culture)
                CultureInfo.CurrentUICulture = culture;
            return service.TestConnectionAsync(id, ct);
        });

    /// <summary>Queues a manual sync (202); nothing runs in the API (S4 §4).</summary>
    [HttpPost]
    [Route("{id:int}/sync")]
    [ProducesResponseType(StatusCodes.Status202Accepted, Type = typeof(ConnectorSyncQueuedDto))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ConnectorSyncQueuedDto>> Sync(int id, CancellationToken ct = default)
    {
        var result = await Run($"queuing a sync of connector connection {id}", () => service.QueueSyncAsync(id, ct));
        if (result.Result is not OkObjectResult { Value: ConnectorSyncQueuedDto queued }) return result;

        Logger.Information("User:{User} queued a connector sync of connection {Connection} (log {Log})", GetUser().Value, id,
            queued.LogId);
        return Accepted(queued);
    }

    [HttpGet]
    [Route("log")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<IntegrationSyncLog>))]
    public Task<ActionResult<List<IntegrationSyncLog>>> GetLog([FromQuery] string? kind = null, [FromQuery] int limit = 50,
        CancellationToken ct = default) =>
        Run("reading the connector sync log", () => service.GetSyncLogAsync(kind, limit, ct));

    private async Task<ActionResult<T>> Run<T>(string operation, Func<Task<T>> action)
    {
        GetUser();
        try
        {
            return Ok(await action());
        }
        catch (ConnectorConnectionException ex)
        {
            Logger.Warning("{Operation} was refused: {Code}", operation, ex.Code);
            return StatusCode(ex.Status, new { error = ex.Code, message = ex.Message, field = ex.Field });
        }
        catch (DAL.Exceptions.EntityScopeViolationException)
        {
            throw; // the middleware answers 403
        }
        catch (OperationCanceledException)
        {
            return StatusCode(499);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unknown error {Operation}", operation);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private static ConnectorConnectionUpsert Required(ConnectorConnectionUpsert? request) =>
        request ?? throw ConnectorConnectionException.BadRequest(ConnectorErrors.InvalidParameter, "A body is required.");
}
