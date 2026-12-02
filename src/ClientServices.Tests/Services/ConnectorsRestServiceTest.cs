using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Exceptions;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Integrations;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// The desktop client of <c>/Connectors</c> (T30) over <see cref="StubRestBackend"/>: every route, the 202 of a queued
/// sync, the refusal body, and the write-only rule — no member reads a secret and no exception carries one.
/// </summary>
[TestSubject(typeof(ConnectorsRestService))]
public class ConnectorsRestServiceTest : BaseServiceTest
{
    private const string Typed = "sk-LIVE-9f8e7d6c5b4a";

    private readonly StubRestBackend _backend = new();
    private readonly IConnectorsService _service;

    public ConnectorsRestServiceTest()
    {
        _service = ResolveWith<IConnectorsService>(_backend);
    }

    private static ConnectorConnectionView View(int id = 7) =>
        new(id, "tenable-vm", "TenablePlugin", "Production", null, true, 12,
            new Dictionary<string, string> { ["min_severity"] = "2" }, true,
            [new ConnectorSecretState("access_key", true, null), new ConnectorSecretState("secret_key", true, "vault:v1:3:x")],
            4, null, null, null, null);

    private static ConnectorConnectionUpsert Upsert() => new()
    {
        Kind = "tenable-vm",
        Name = "Production",
        Settings = new Dictionary<string, string?> { ["min_severity"] = "2" },
        Secrets = new Dictionary<string, ConnectorSecretInput>
        {
            ["access_key"] = new() { Value = Typed },
            ["secret_key"] = new() { VaultReference = "vault:v1:3:tenable" }
        }
    };

    [Fact]
    public async Task ListsTheKindsWithTheirDeclaredFields()
    {
        _backend.OnGet("/Connectors/kinds", new List<ConnectorKindView>
        {
            new("TenablePlugin", "tenable-vm", "Tenable VM", true, null, null, "plugin", 6,
            [
                new ConnectorFieldView("min_severity", "Minimum severity", null,
                    new Dictionary<string, string> { ["pt-BR"] = "Severidade mínima" }, new Dictionary<string, string>(),
                    "number", false, "1", "Any", 2, 0, 4, false, false),
                new ConnectorFieldView("base_url", "Base URL", null, new Dictionary<string, string>(),
                    new Dictionary<string, string>(), "text", true, "https://cloud.tenable.com", "NoWhitespace", 200, null,
                    null, true, true)
            ])
        });

        var kind = Assert.Single(await _service.GetKindsAsync());

        Assert.Equal("tenable-vm", kind.Kind);
        Assert.Equal(6, kind.DefaultIntervalHours);
        Assert.Equal(0, kind.Fields[0].Minimum);
        Assert.Equal(4, kind.Fields[0].Maximum);
        Assert.Equal("Severidade mínima", kind.Fields[0].LabelTranslations["pt-BR"]);
        Assert.True(kind.Fields[1].ReadOnly);
        Assert.True(kind.Fields[1].BindsSecrets);
    }

    [Fact]
    public async Task ListsConnectionsFilteredByKind()
    {
        _backend.OnGet("/Connectors", new List<ConnectorConnectionView> { View() });

        var connection = Assert.Single(await _service.GetConnectionsAsync("tenable-vm"));

        Assert.Equal("Production", connection.Name);
        Assert.Contains("kind=tenable-vm", _backend.LastRequest.Query);
        Assert.True(connection.Secrets.All(s => s.IsSet));
    }

    [Fact]
    public async Task AnEmptyListAnswerIsAnEmptyList()
    {
        _backend.OnStatus(Method.Get, "/Connectors", HttpStatusCode.NoContent);

        Assert.Empty(await _service.GetConnectionsAsync());
        Assert.Empty(_backend.LastRequest.Query);
    }

    [Fact]
    public async Task ReadsOneConnectionAndReportsAMissingOneAsNotFound()
    {
        _backend.OnGet("/Connectors/7", View());
        _backend.OnStatus(Method.Get, "/Connectors/8", HttpStatusCode.NotFound);

        Assert.Equal(7, (await _service.GetConnectionAsync(7)).Id);
        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.GetConnectionAsync(8));
    }

    [Fact]
    public async Task CreatesAConnectionWithSecretsInTheirOwnMap()
    {
        _backend.OnPost("/Connectors", View(9), HttpStatusCode.Created);

        var created = await _service.CreateConnectionAsync(Upsert());

        Assert.Equal(9, created.Id);
        var body = _backend.LastRequest.Body;
        Assert.Contains("\"secrets\"", body);
        Assert.Contains("\"vaultReference\":\"vault:v1:3:tenable\"", body);
        Assert.Contains("\"min_severity\":\"2\"", body);
    }

    [Fact]
    public async Task UpdatesAConnectionByItsId()
    {
        _backend.OnPut("/Connectors/7", View());

        Assert.Equal(4, (await _service.UpdateConnectionAsync(7, Upsert())).ConfigVersion);
        Assert.True(_backend.Sent(Method.Put, "/Connectors/7"));
    }

    [Fact]
    public async Task ARefusalCarriesItsCodeFieldStatusAndMessage()
    {
        _backend.OnPut("/Connectors/7", new
        {
            error = "secrets_reentry_required",
            message = "'base_url' decides where the credentials are sent, so every secret must be entered again.",
            field = "secret_key"
        }, HttpStatusCode.BadRequest);

        var refusal = await Assert.ThrowsAsync<ConnectorRefusedException>(() => _service.UpdateConnectionAsync(7, Upsert()));

        Assert.Equal("secrets_reentry_required", refusal.ErrorCode);
        Assert.Equal("secret_key", refusal.Field);
        Assert.Equal(HttpStatusCode.BadRequest, refusal.StatusCode);
        Assert.StartsWith("'base_url' decides", refusal.Message);
    }

    [Fact]
    public async Task AConflictWhileAnAdoptionRunsIsARefusal()
    {
        _backend.OnPost("/Connectors/7/sync", new { error = "adoption_in_progress", message = "Adoption in progress." },
            HttpStatusCode.Conflict);

        var refusal = await Assert.ThrowsAsync<ConnectorRefusedException>(() => _service.QueueSyncAsync(7));

        Assert.Equal("adoption_in_progress", refusal.ErrorCode);
        Assert.Equal(HttpStatusCode.Conflict, refusal.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ATypedSecretNeverReachesAnExceptionMessage(HttpStatusCode status)
    {
        _backend.OnStatus(Method.Post, "/Connectors", status);

        var ex = await Assert.ThrowsAnyAsync<System.Exception>(() => _service.CreateConnectionAsync(Upsert()));

        Assert.Contains(Typed, _backend.LastRequest.Body);
        Assert.DoesNotContain(Typed, ex.Message);
        Assert.DoesNotContain(Typed, ex.ToString());
    }

    [Fact]
    public async Task DeletesAConnection()
    {
        _backend.OnStatus(Method.Delete, "/Connectors/7", HttpStatusCode.NoContent);

        await _service.DeleteConnectionAsync(7);

        Assert.True(_backend.Sent(Method.Delete, "/Connectors/7"));
    }

    [Fact]
    public async Task TestsTheStoredConnectionWithNoBodyAndReturnsTheSteps()
    {
        _backend.OnPost("/Connectors/7/test", new ConnectorTestResultView(false,
        [
            new ConnectorTestStepView("reach", true, "TenableTest_Reached", [], null, "Reached the API."),
            new ConnectorTestStepView("auth", false, "TenableTest_AuthenticationFailed", ["401"], "HTTP 401", "Refused.")
        ]));

        var result = await _service.TestConnectionAsync(7);

        Assert.False(result.Success);
        Assert.Equal(["reach", "auth"], result.Steps.Select(s => s.StepKey));
        Assert.Equal("401", Assert.Single(result.Steps[1].Values));
        Assert.Equal("", _backend.LastRequest.Body);
    }

    /// <summary>The API resolves each probe step's text by Accept-Language (ConnectorsController.Test): the app's UI culture.</summary>
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en-US")]
    public async Task TheProbeAsksForItsTextInTheAppsUiCulture(string culture)
    {
        _backend.OnPost("/Connectors/7/test", new ConnectorTestResultView(true, []));
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            await _service.TestConnectionAsync(7);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.True(_backend.LastRequest.Headers.TryGetValue("Accept-Language", out var sent), "No Accept-Language was sent.");
        Assert.Equal(culture, sent);
    }

    [Fact]
    public async Task TheProbeSendsNoAcceptLanguageForTheInvariantCulture()
    {
        _backend.OnPost("/Connectors/7/test", new ConnectorTestResultView(true, []));
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            await _service.TestConnectionAsync(7);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }

        Assert.False(_backend.LastRequest.Headers.ContainsKey("Accept-Language"));
    }

    [Fact]
    public async Task QueuingASyncAcceptsThe202AndReturnsTheLogRow()
    {
        _backend.OnPost("/Connectors/7/sync", new ConnectorSyncQueuedDto(41), HttpStatusCode.Accepted);

        Assert.Equal(41, (await _service.QueueSyncAsync(7)).LogId);
    }

    [Fact]
    public async Task ReadsTheSyncLogWithItsLimitAndKind()
    {
        _backend.OnGet("/Connectors/log", new List<IntegrationSyncLog>
        {
            new() { Id = 41, Integration = IntegrationKind.Tenable, ConnectionName = "Production", Status = IntegrationSyncStatus.Queued }
        });

        var row = Assert.Single(await _service.GetSyncLogAsync("tenable-vm", 20));

        Assert.Equal(IntegrationSyncStatus.Queued, row.Status);
        Assert.Contains("limit=20", _backend.LastRequest.Query);
        Assert.Contains("kind=tenable-vm", _backend.LastRequest.Query);
    }

    [Fact]
    public async Task AnUnreachableServerIsACommunicationFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Connectors/kinds");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetKindsAsync());
    }

    [Fact]
    public async Task ASyncAnswering5xxIsSentOnceNotRetried()
    {
        var backend = new StubRestBackend { RetriesLikeProduction = true };
        backend.OnStatus(Method.Post, "/Connectors/7/sync", HttpStatusCode.ServiceUnavailable);
        var service = ResolveWith<IConnectorsService>(backend);

        await Assert.ThrowsAnyAsync<System.Exception>(() => service.QueueSyncAsync(7));

        Assert.Equal(1, backend.Requests.Count(r => r.Path == "/Connectors/7/sync"));
    }

    [Fact]
    public void HasNoWayToReadASecretValue()
    {
        foreach (var method in typeof(IConnectorsService).GetMethods())
            Assert.DoesNotContain("Secret", method.Name);

        Assert.Null(typeof(ConnectorSecretState).GetProperty("Value"));
        Assert.DoesNotContain(typeof(ConnectorConnectionView).GetProperties(),
            p => p.Name.Contains("Encrypted") || p.Name.Contains("Value"));
    }
}
