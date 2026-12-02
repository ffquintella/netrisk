using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations.Connectors;
using ServerServices.Integrations.Tenable;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T11 (connector spec S4 §6, S6 §8, D4): /Tenable routes by the <c>tenable-vm</c> engine switch — <c>builtin</c> (the
/// default) is the built-in service and nothing else, <c>plugin</c> is the shim over the generic store with the same DTOs
/// and codes, <c>paused</c> is 409 <c>adoption_in_progress</c> and touches neither store.
/// </summary>
[TestSubject(typeof(TenableController))]
public class TenableControllerShimTest : BaseControllerTest
{
    private readonly ITenableService _builtin = MockedTenableService.Create();
    private readonly IConnectorConnectionService _generic = MockedConnectorConnectionService.Create();
    private readonly IConnectorEngineSwitch _switch = Substitute.For<IConnectorEngineSwitch>();

    private TenableController Controller(ConnectorEngine engine)
    {
        _switch.GetAsync(ConnectorIntegrationKinds.TenableVm, Arg.Any<CancellationToken>()).Returns(engine);
        var controller = ResolveController<TenableController>(services =>
        {
            services.AddSingleton(_builtin);
            services.AddSingleton(_generic);
            services.AddSingleton(_switch);
        });
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    private static TenableConnectionUpsert Body(string name = "Tenable FGV") =>
        new(name, TenableProduct.VulnerabilityManagement, null, 8, true, 24, true, true, true, true, 1, 90, false, false,
            "access", "secret", null, null, false, false);

    private static (int? Status, string? Error) Refusal(IActionResult? result)
    {
        var refused = Assert.IsType<ObjectResult>(result);
        var error = JsonDocument.Parse(JsonSerializer.Serialize(refused.Value)).RootElement.GetProperty("error").GetString();
        return (refused.StatusCode, error);
    }

    [Fact]
    public async Task TestBuiltinIsTheBuiltInServiceAndNeverTheGenericStore()
    {
        var controller = Controller(ConnectorEngine.Builtin);

        Assert.Equal(77, Assert.IsType<TenableSyncQueuedDto>(Assert.IsType<AcceptedResult>((await controller.Sync(1)).Result).Value).LogId);
        await controller.GetAll();

        await _builtin.Received(1).QueueSyncAsync(1, Arg.Any<CancellationToken>());
        Assert.Empty(_generic.ReceivedCalls());
    }

    [Fact]
    public async Task TestPluginIsTheShimOverTheGenericStoreWithTheSameShapes()
    {
        var controller = Controller(ConnectorEngine.Plugin);

        var queued = Assert.IsType<AcceptedResult>((await controller.Sync(1)).Result);
        var view = Assert.IsType<TenableConnectionView>(Assert.IsType<OkObjectResult>((await controller.Get(1)).Result).Value);
        var created = Assert.IsType<CreatedResult>((await controller.Create(Body())).Result);

        Assert.Equal(78, Assert.IsType<TenableSyncQueuedDto>(queued.Value).LogId);
        Assert.Equal((true, "vault:v1:3:sk"), (view.HasAccessKey, view.SecretKeyVaultReference));
        Assert.Equal("Tenable/5", created.Location);
        await _generic.Received(1).QueueSyncAsync(1, Arg.Any<CancellationToken>());
        Assert.Empty(_builtin.ReceivedCalls());
    }

    [Fact]
    public async Task TestPluginKeepsTheTenableCodes()
    {
        var controller = Controller(ConnectorEngine.Plugin);

        Assert.Equal((400, TenableErrors.BaseUrlInvalid), Refusal((await controller.Create(Body("read-only"))).Result));
        Assert.Equal((409, TenableErrors.SyncRunning), Refusal((await controller.Sync(409)).Result));
        Assert.Equal((404, TenableErrors.NotFound), Refusal((await controller.Delete(404))));
    }

    [Fact]
    public async Task TestPausedIs409AdoptionInProgressAndTouchesNeitherStore()
    {
        var controller = Controller(ConnectorEngine.Paused);

        Assert.Equal((409, ConnectorErrors.AdoptionInProgress), Refusal((await controller.GetAll()).Result));
        Assert.Equal((409, ConnectorErrors.AdoptionInProgress), Refusal((await controller.Sync(1)).Result));
        Assert.Equal((409, ConnectorErrors.AdoptionInProgress), Refusal((await controller.Create(Body())).Result));
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<TenableProductDto>>(
            Assert.IsType<OkObjectResult>(controller.GetProducts().Result).Value));

        Assert.Empty(_generic.ReceivedCalls());
        Assert.Single(_builtin.ReceivedCalls());
    }
}
