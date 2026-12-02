using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Integrations;
using NSubstitute;
using ServerServices.Integrations.Connectors;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T11 (connector spec S4 §6): each /Connectors action's success shape — 201 with the location on create, 202 with the log
/// id on a queued sync, 204 on delete — every refusal as <c>{ error, message, field }</c> with its status, no view carrying a
/// secret, the probe taking no body, and the whole controller under <c>configuration</c>.
/// </summary>
[TestSubject(typeof(ConnectorsController))]
public class ConnectorsControllerTest : BaseControllerTest
{
    private readonly ConnectorsController _controller;

    public ConnectorsControllerTest()
    {
        _controller = _serviceProvider.GetRequiredService<ConnectorsController>();
        _controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    private static ConnectorConnectionUpsert Body(string name = "Tenable FGV") => new()
    {
        Kind = ConnectorIntegrationKinds.TenableVm, Name = name, EntityId = 8, SyncIntervalHours = 24,
        Settings = new Dictionary<string, string?> { ["min_severity"] = "1" },
        Secrets = new Dictionary<string, ConnectorSecretInput> { ["access_key"] = new() { Value = "AK-typed-secret" } }
    };

    private static (int? Status, string? Error, string? Field) Refusal(IActionResult? result)
    {
        var refused = Assert.IsType<ObjectResult>(result);
        var body = JsonDocument.Parse(JsonSerializer.Serialize(refused.Value)).RootElement;
        var field = body.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        return (refused.StatusCode, body.GetProperty("error").GetString(), field);
    }

    [Fact]
    public async Task TestTheReadsAnswer200AndNoViewCarriesASecret()
    {
        var kinds = Assert.IsType<List<ConnectorKindView>>(Assert.IsType<OkObjectResult>((await _controller.GetKinds()).Result).Value);
        var all = Assert.IsType<List<ConnectorConnectionView>>(
            Assert.IsType<OkObjectResult>((await _controller.GetAll()).Result).Value);
        var one = Assert.IsType<ConnectorConnectionView>(Assert.IsType<OkObjectResult>((await _controller.Get(1)).Result).Value);
        var log = Assert.IsType<List<IntegrationSyncLog>>(Assert.IsType<OkObjectResult>((await _controller.GetLog()).Result).Value);

        Assert.Equal(ConnectorIntegrationKinds.TenableVm, Assert.Single(kinds).Kind);
        Assert.Equal(1, Assert.Single(all).Id);
        Assert.Equal(IntegrationSyncStatus.Queued, Assert.Single(log).Status);
        var json = JsonSerializer.Serialize(one);
        Assert.DoesNotContain("\"Value\"", json);
        Assert.DoesNotContain("enc:v2", json);
        Assert.Equal([true, true], one.Secrets.Select(s => s.IsSet));
    }

    [Fact]
    public async Task TestCreateUpdateTestAndDeleteAnswerTheirSuccess()
    {
        var created = Assert.IsType<CreatedResult>((await _controller.Create(Body())).Result);
        Assert.Equal(("Connectors/5", 5), (created.Location, Assert.IsType<ConnectorConnectionView>(created.Value).Id));

        Assert.Equal(1, Assert.IsType<ConnectorConnectionView>(
            Assert.IsType<OkObjectResult>((await _controller.Update(1, Body())).Result).Value).Id);
        Assert.True(Assert.IsType<ConnectorTestResultView>(
            Assert.IsType<OkObjectResult>((await _controller.Test(1)).Result).Value).Success);
        Assert.IsType<NoContentResult>(await _controller.Delete(1));
    }

    [Fact]
    public async Task TestAManualSyncIsQueuedWith202AndNeverRunInTheApi()
    {
        var accepted = Assert.IsType<AcceptedResult>((await _controller.Sync(1)).Result);

        Assert.Equal(78, Assert.IsType<ConnectorSyncQueuedDto>(accepted.Value).LogId);
    }

    [Fact]
    public async Task TestEveryRefusalIsMappedWithItsStatusCodeAndField()
    {
        Assert.Equal((409, ConnectorErrors.SyncRunning, null), Refusal((await _controller.Sync(409)).Result));
        Assert.Equal((409, ConnectorErrors.ConnectionDisabled, null), Refusal((await _controller.Sync(410)).Result));
        Assert.Equal((404, ConnectorErrors.NotFound, null), Refusal((await _controller.Get(404)).Result));
        Assert.Equal((404, ConnectorErrors.NotFound, null), Refusal(await _controller.Delete(404)));
        Assert.Equal((404, ConnectorErrors.NotFound, null), Refusal((await _controller.Test(404)).Result));
        Assert.Equal((409, ConnectorErrors.AdoptionInProgress, null), Refusal((await _controller.Test(423)).Result));
        Assert.Equal((400, ConnectorErrors.FieldReadOnly, "base_url"), Refusal((await _controller.Create(Body("read-only"))).Result));
        Assert.Equal((409, ConnectorErrors.NotInstalled, null), Refusal((await _controller.Update(1, Body("no-plugin"))).Result));
        Assert.Equal((400, ConnectorErrors.InvalidParameter, null), Refusal((await _controller.Create(null)).Result));
    }

    [Fact]
    public async Task TestAnUnexpectedFailureIs500WithoutDetail()
    {
        var result = Assert.IsType<StatusCodeResult>((await _controller.Create(Body("boom"))).Result);

        Assert.Equal(StatusCodes.Status500InternalServerError, result.StatusCode);
    }

    /// <summary>S2 §2.4 rule 2: the probe takes the stored connection's id and nothing an editor could fill in.</summary>
    [Fact]
    public void TestTheProbeTakesNoBodySoUnsavedValuesAreNeverTested()
    {
        var parameters = typeof(ConnectorsController).GetMethod(nameof(ConnectorsController.Test))!.GetParameters();

        Assert.Equal([typeof(int), typeof(CancellationToken)], parameters.Select(p => p.ParameterType));
        Assert.DoesNotContain(parameters, p => p.GetCustomAttribute<FromBodyAttribute>() is not null);
    }

    /// <summary>The culture the probe's steps are resolved in, as the service sees it, for an Accept-Language header.</summary>
    private static async Task<string?> ProbeCulture(string? acceptLanguage)
    {
        string? seen = null;
        var service = Substitute.For<IConnectorConnectionService>();
        service.TestConnectionAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            seen = CultureInfo.CurrentUICulture.Name;
            return new ConnectorTestResultView(true, []);
        });
        var controller = ResolveController<ConnectorsController>(s => s.AddSingleton(service));
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        if (acceptLanguage is not null) controller.HttpContext.Request.Headers.AcceptLanguage = acceptLanguage;

        Assert.IsType<OkObjectResult>((await controller.Test(1)).Result);
        return seen;
    }

    /// <summary>
    /// T28 gap: the probe's steps follow the request's Accept-Language; absent or malformed, the header is ignored — never
    /// a 400 — and the profile language (en-US for the mocked user) stands.
    /// </summary>
    [Theory]
    [InlineData(null, "en-US")]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData("de-AT,de;q=0.9,en;q=0.8", "de-AT")]
    [InlineData("en;q=0.2, pt-br;q=0.9", "pt-BR")]
    [InlineData("pt-XX", "pt")]
    [InlineData("*", "en-US")]
    [InlineData("pt_BR", "en-US")]
    [InlineData("zh-Hant-TW", "en-US")]
    [InlineData("zz-ZZ", "en-US")]
    [InlineData("pt-BR;q=abc", "en-US")]
    [InlineData("pt-BR\r\nX-Injected: 1", "en-US")]
    [InlineData("<script>alert(1)</script>", "en-US")]
    public async Task TestTheProbeResolvesItsStepsInTheRequestsAcceptLanguage(string? acceptLanguage, string expected) =>
        Assert.Equal(expected, await ProbeCulture(acceptLanguage));

    [Fact]
    public async Task TestAnOversizedAcceptLanguageIsIgnored() =>
        Assert.Equal("en-US", await ProbeCulture("pt-BR".PadRight(ConnectorStrings.MaxAcceptLanguageLength + 1)));

    [Fact]
    public void TestTheControllerRequiresTheConfigurationPermission()
    {
        var attribute = typeof(ConnectorsController).GetCustomAttribute<PermissionAuthorizeAttribute>();

        Assert.Equal("configuration", attribute?.Permission);
    }
}
