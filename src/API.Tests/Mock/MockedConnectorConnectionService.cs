using System;
using System.Collections.Generic;
using System.Threading;
using DAL.Entities;
using DAL.Enums;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations.Connectors;

namespace API.Tests.Mock;

/// <summary>
/// The generic connection store's double (T11): connection 1 exists, id 404 is missing, id 409 is already queued, id 410 is
/// disabled, id 423 belongs to a kind whose adoption is in progress; the upsert name chooses the refusal — <c>read-only</c>
/// /400, <c>no-plugin</c>/409, <c>boom</c>/500.
/// </summary>
public static class MockedConnectorConnectionService
{
    public static ConnectorConnectionView View(int id = 1, string name = "Tenable FGV") =>
        new(id, ConnectorIntegrationKinds.TenableVm, "TenablePlugin", name, 8, true, 24,
            new Dictionary<string, string> { ["min_severity"] = "1" }, true,
            [new ConnectorSecretState("access_key", true, null), new ConnectorSecretState("secret_key", true, "vault:v1:3:sk")],
            1, null, null, null, null);

    private static void Gate(ConnectorConnectionUpsert request)
    {
        switch (request.Name)
        {
            case "read-only":
                throw ConnectorConnectionException.BadRequest(ConnectorErrors.FieldReadOnly, "read-only", "base_url");
            case "no-plugin": throw ConnectorConnectionException.Conflict(ConnectorErrors.NotInstalled, "not installed");
            case "boom": throw new InvalidOperationException("boom");
        }
    }

    private static void Known(int id)
    {
        if (id == 404) throw ConnectorConnectionException.NotFound("gone");
        if (id == 423) throw ConnectorConnectionException.Conflict(ConnectorErrors.AdoptionInProgress, "paused");
    }

    public static IConnectorConnectionService Create()
    {
        var service = Substitute.For<IConnectorConnectionService>();
        service.GetKindsAsync(Arg.Any<CancellationToken>()).Returns(new List<ConnectorKindView>
        {
            new("TenablePlugin", ConnectorIntegrationKinds.TenableVm, "Tenable VM", true, null, null, "plugin", 24, [])
        });
        service.GetConnectionsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<ConnectorConnectionView> { View() });
        service.GetConnectionAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => { Known(call.ArgAt<int>(0)); return View(call.ArgAt<int>(0)); });
        service.CreateConnectionAsync(Arg.Any<ConnectorConnectionUpsert>(), Arg.Any<CancellationToken>())
            .Returns(call => { Gate(call.ArgAt<ConnectorConnectionUpsert>(0)); return View(5, call.ArgAt<ConnectorConnectionUpsert>(0).Name!); });
        service.UpdateConnectionAsync(Arg.Any<int>(), Arg.Any<ConnectorConnectionUpsert>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Known(call.ArgAt<int>(0));
                Gate(call.ArgAt<ConnectorConnectionUpsert>(1));
                return View(call.ArgAt<int>(0), call.ArgAt<ConnectorConnectionUpsert>(1).Name!);
            });
        service.DeleteConnectionAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => { Known(call.ArgAt<int>(0)); return System.Threading.Tasks.Task.CompletedTask; });
        service.TestConnectionAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                Known(call.ArgAt<int>(0));
                return new ConnectorTestResultView(true, [new ConnectorTestStepView("authentication", true, null, [], null)]);
            });
        service.QueueSyncAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(0) switch
            {
                404 => throw ConnectorConnectionException.NotFound("gone"),
                409 => throw ConnectorConnectionException.Conflict(ConnectorErrors.SyncRunning, "running"),
                410 => throw ConnectorConnectionException.Conflict(ConnectorErrors.ConnectionDisabled, "disabled"),
                _ => new ConnectorSyncQueuedDto(78)
            });
        service.GetSyncLogAsync(Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new List<IntegrationSyncLog>
            {
                new() { Id = 78, Integration = IntegrationKind.Tenable, ConnectionId = 1, Status = IntegrationSyncStatus.Queued }
            });
        return service;
    }
}
