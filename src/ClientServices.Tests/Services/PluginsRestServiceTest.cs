using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.DI;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using ReliableRestClient.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

[TestSubject(typeof(PluginsRestService))]
public class PluginsRestServiceTest : BaseServiceTest, IDisposable
{
    private readonly StubRestBackend _backend = new();
    private readonly IAuthenticationService _authentication = Substitute.For<IAuthenticationService>();
    private readonly IPluginsService _service;

    public PluginsRestServiceTest()
    {
        // The service reaches for IAuthenticationService on a 401, so it gets a double the test
        // can assert against rather than the real REST implementation.
        _service = ServiceRegistration
            .GetServiceProvider(s =>
            {
                s.AddSingleton<IRestService>(_backend);
                s.AddSingleton(_authentication);
            })
            .GetRequiredService<IPluginsService>();
    }

    private static List<PluginInfo> TwoPlugins() =>
    [
        new() { Name = "Nessus", Description = "Nessus importer", Version = "1.0.0", IsEnabled = true },
        new() { Name = "Jira", Description = "Jira sync", Version = "2.1.0", IsEnabled = false }
    ];

    // ---------------- GetPluginsAsync ----------------

    [Fact]
    public async Task TestGetPluginsAsync()
    {
        _backend.OnGet("/Plugins", TwoPlugins());

        var plugins = await _service.GetPluginsAsync();

        Assert.Equal(2, plugins.Count);
        Assert.Equal("Nessus", plugins[0].Name);
        Assert.True(plugins[0].IsEnabled);
        Assert.Equal("2.1.0", plugins[1].Version);
        Assert.False(plugins[1].IsEnabled);
        Assert.Equal("GET /Plugins", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestGetPluginsAsyncThrowsWhenTheServerReturnsNothing()
    {
        _backend.OnStatus(Method.Get, "/Plugins", HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<RestException>(() => _service.GetPluginsAsync());
        Assert.Equal(500, ex.HttpCode);
    }

    [Fact]
    public async Task TestGetPluginsAsyncWrapsAServerError()
    {
        _backend.OnStatus(Method.Get, "/Plugins", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetPluginsAsync());
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestGetPluginsAsyncDiscardsTheTokenOnUnauthorized()
    {
        _backend.OnStatus(Method.Get, "/Plugins", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetPluginsAsync());
        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestGetPluginsAsyncWrapsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Plugins");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetPluginsAsync());
    }

    // ---------------- SetPluginEnabledAsync ----------------

    [Theory]
    [InlineData(true, "/Plugins/enable/Nessus")]
    [InlineData(false, "/Plugins/disable/Nessus")]
    public async Task TestSetPluginEnabledAsyncCallsTheMatchingRoute(bool enabled, string expectedPath)
    {
        _backend.On(Method.Get, expectedPath, "true");

        await _service.SetPluginEnabledAsync("Nessus", enabled);

        Assert.Equal("GET " + expectedPath, _backend.LastRequest.ToString());
        Assert.Single(_backend.Requests);
    }

    [Fact]
    public async Task TestSetPluginEnabledAsyncWrapsAServerError()
    {
        _backend.OnStatus(Method.Get, "/Plugins/enable/Nessus", HttpStatusCode.InternalServerError);

        var ex = await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.SetPluginEnabledAsync("Nessus", true));
        Assert.Equal("Error setting plugin status", ex.RestExceptionMessage);
    }

    [Fact]
    public async Task TestSetPluginEnabledAsyncDiscardsTheTokenOnUnauthorized()
    {
        _backend.OnStatus(Method.Get, "/Plugins/disable/Nessus", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.SetPluginEnabledAsync("Nessus", false));
        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestSetPluginEnabledAsyncWrapsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Plugins/enable/Nessus");

        await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.SetPluginEnabledAsync("Nessus", true));
    }

    // ---------------- RequestPluginsReloadAsync ----------------

    [Fact]
    public async Task TestRequestPluginsReloadAsync()
    {
        _backend.On(Method.Get, "/Plugins/reload", "true");

        await _service.RequestPluginsReloadAsync();

        Assert.Equal("GET /Plugins/reload", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestRequestPluginsReloadAsyncThrowsWhenTheCallIsNotSuccessful()
    {
        // NotFound does not raise inside RestSharp, so the service's own IsSuccessful check runs.
        _backend.OnStatus(Method.Get, "/Plugins/reload", HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<RestException>(() => _service.RequestPluginsReloadAsync());
        Assert.Equal(500, ex.HttpCode);
    }

    [Fact]
    public async Task TestRequestPluginsReloadAsyncWrapsAServerError()
    {
        _backend.OnStatus(Method.Get, "/Plugins/reload", HttpStatusCode.InternalServerError);

        var ex = await Assert.ThrowsAsync<RestComunicationException>(() => _service.RequestPluginsReloadAsync());
        Assert.Equal("Error reloading all plugins", ex.RestExceptionMessage);
    }

    [Fact]
    public async Task TestRequestPluginsReloadAsyncDiscardsTheTokenOnUnauthorized()
    {
        _backend.OnStatus(Method.Get, "/Plugins/reload", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.RequestPluginsReloadAsync());
        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestRequestPluginsReloadAsyncWrapsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Plugins/reload");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.RequestPluginsReloadAsync());
    }

    // ---------------- UploadPluginAsync ----------------

    private readonly List<string> _tempFiles = [];

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (IOException)
            {
                // A leaked temp file is not a test failure.
            }
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>A real file on disk, because RestSharp's AddFile takes a path and reads it.</summary>
    private string TempPackage(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"nr-pkg-{Guid.NewGuid():N}-{name}");
        _tempFiles.Add(path);

        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        archive.CreateEntry("MyVault.Plugin.dll");

        return path;
    }

    [Fact]
    public async Task TestUploadPluginAsync()
    {
        _backend.OnPost("/Plugins/upload", new PluginInstallResult
        {
            Success = true,
            PackageName = "MyVault.Plugin",
            Message = "Installed MyVault.Plugin.",
            LoadedPlugins = ["MyVault"]
        });

        var result = await _service.UploadPluginAsync(TempPackage("MyVault.Plugin.zip"));

        Assert.True(result.Success);
        Assert.Equal("MyVault.Plugin", result.PackageName);
        Assert.Equal("POST /Plugins/upload", _backend.LastRequest.ToString());
    }

    /// <summary>
    /// The server refuses a package with a 400 whose body says why. That message is the whole value
    /// of the response — it names what the operator has to change — so the service must read the
    /// body rather than turning the status code into a generic failure.
    /// </summary>
    [Fact]
    public async Task TestUploadPluginAsyncReturnsTheServersRefusalReason()
    {
        _backend.OnPost("/Plugins/upload", new PluginInstallResult
        {
            Success = false,
            PackageName = "notaplugin",
            Message = "The package has no *Plugin.dll at its top level."
        }, HttpStatusCode.BadRequest);

        var result = await _service.UploadPluginAsync(TempPackage("notaplugin.zip"));

        Assert.False(result.Success);
        Assert.Contains("Plugin.dll", result.Message);
    }

    [Fact]
    public async Task TestUploadPluginAsyncReportsAFailureWithNoBody()
    {
        _backend.OnStatus(Method.Post, "/Plugins/upload", HttpStatusCode.InternalServerError);

        var result = await _service.UploadPluginAsync(TempPackage("MyVault.Plugin.zip"));

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    /// <summary>
    /// The realistic expired-session case: a plain 401 response. It matters separately from the
    /// transport-failure one below because this client does not throw on a non-2xx — the token
    /// discard has to happen on the response path or it does not happen at all.
    /// </summary>
    [Fact]
    public async Task TestUploadPluginAsyncDiscardsTheTokenOnAnUnauthorizedResponse()
    {
        _backend.OnStatus(Method.Post, "/Plugins/upload", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() =>
            _service.UploadPluginAsync(TempPackage("MyVault.Plugin.zip")));

        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestUploadPluginAsyncDiscardsTheTokenOnUnauthorized()
    {
        _backend.OnTransportFailure(Method.Post, "/Plugins/upload",
            new HttpRequestException("unauthorized", null, HttpStatusCode.Unauthorized));

        await Assert.ThrowsAsync<RestComunicationException>(() =>
            _service.UploadPluginAsync(TempPackage("MyVault.Plugin.zip")));

        _authentication.Received(1).DiscardAuthenticationToken();
    }

    // ---------------- UninstallPluginAsync ----------------

    [Fact]
    public async Task TestUninstallPluginAsync()
    {
        _backend.OnDelete("/Plugins/Nessus", new PluginUninstallResult
        {
            Success = true,
            PluginName = "Nessus",
            PackageName = "NessusPlugin",
            Message = "Plugin Nessus was removed."
        });

        var result = await _service.UninstallPluginAsync("Nessus");

        Assert.True(result.Success);
        Assert.False(result.RemovalPending);
        Assert.Equal("NessusPlugin", result.PackageName);
        Assert.Equal("DELETE /Plugins/Nessus", _backend.LastRequest.ToString());
    }

    /// <summary>
    /// The pending-removal flag has to survive the round trip: it is the difference between "the
    /// plugin is gone" and "the plugin is gone and the server needs a restart to drop its files",
    /// and the desktop client says which of the two happened.
    /// </summary>
    [Fact]
    public async Task TestUninstallPluginAsyncCarriesThePendingRemovalFlag()
    {
        _backend.OnDelete("/Plugins/Nessus", new PluginUninstallResult
        {
            Success = true,
            PluginName = "Nessus",
            RemovalPending = true,
            Message = "Its files are still in use by the server."
        });

        var result = await _service.UninstallPluginAsync("Nessus");

        Assert.True(result.Success);
        Assert.True(result.RemovalPending);
        Assert.Contains("still in use", result.Message);
    }

    [Fact]
    public async Task TestUninstallPluginAsyncReturnsTheServersRefusalReason()
    {
        _backend.OnDelete("/Plugins/Nessus", new PluginUninstallResult
        {
            Success = false,
            PluginName = "Nessus",
            Message = "The directory could neither be deleted nor marked for removal."
        }, HttpStatusCode.BadRequest);

        var result = await _service.UninstallPluginAsync("Nessus");

        Assert.False(result.Success);
        Assert.Contains("could neither be deleted", result.Message);
    }

    /// <summary>
    /// A 404 has no body to read, so the service has to produce the sentence itself rather than
    /// handing the caller a success-shaped default.
    /// </summary>
    [Fact]
    public async Task TestUninstallPluginAsyncReportsAPluginTheServerDoesNotHave()
    {
        _backend.OnStatus(Method.Delete, "/Plugins/Ghost", HttpStatusCode.NotFound);

        var result = await _service.UninstallPluginAsync("Ghost");

        Assert.False(result.Success);
        Assert.Equal("Ghost", result.PluginName);
        Assert.Contains("Ghost", result.Message);
    }

    [Fact]
    public async Task TestUninstallPluginAsyncDiscardsTheTokenOnAnExpiredSession()
    {
        _backend.OnStatus(Method.Delete, "/Plugins/Nessus", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.UninstallPluginAsync("Nessus"));

        _authentication.Received().DiscardAuthenticationToken();
    }

    /// <summary>A plugin name with a space in it must not break the route.</summary>
    [Fact]
    public async Task TestUninstallPluginAsyncEscapesThePluginName()
    {
        _backend.OnDelete("/Plugins/My%20Plugin", new PluginUninstallResult
        {
            Success = true,
            PluginName = "My Plugin"
        });

        var result = await _service.UninstallPluginAsync("My Plugin");

        Assert.True(result.Success);
    }

    // ---------------- S79 D2 (T608): approvals ----------------

    private static PluginApprovalDecision ApproveAll() => new()
    {
        ManifestSha256 = "ABCDEF0123", AcknowledgeUnsigned = true, EnableNow = true,
        Decisions =
        [
            new PluginCapabilityDecisionInput { Capability = PluginCapabilityIds.UiNavigation, Grant = true },
            new PluginCapabilityDecisionInput
            {
                Capability = PluginCapabilityIds.RisksRead, Grant = true,
                Parameters = new PluginCapabilityParameters { FieldSet = "summary", MaxRows = 20 }
            }
        ]
    };

    /// <summary>T619: the plugins <c>plugins_require_manifest</c> refuses, or would.</summary>
    [Fact]
    public async Task ThePluginsWithoutAManifestAreListed()
    {
        _backend.OnGet("/Plugins/without-manifest", new PluginsWithoutManifestView
        {
            RequireManifest = true,
            Plugins = [new PluginWithoutManifestView { Name = "ExampleVaultPlugin", PackageName = "Vault", IsLoaded = true }]
        });

        var view = await _service.GetPluginsWithoutManifestAsync();

        Assert.True(view.RequireManifest);
        Assert.True(Assert.Single(view.Plugins).IsLoaded);
        Assert.Equal("GET /Plugins/without-manifest", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task AnOlderServerWithoutTheListIsAnError()
    {
        _backend.OnStatus(Method.Get, "/Plugins/without-manifest", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<RestException>(() => _service.GetPluginsWithoutManifestAsync());
    }

    [Fact]
    public async Task AnExpiredSessionOnThePluginsWithoutAManifestDiscardsTheToken()
    {
        _backend.OnStatus(Method.Get, "/Plugins/without-manifest", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetPluginsWithoutManifestAsync());
        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task PendingApprovalsAreListed()
    {
        _backend.OnGet("/PluginApprovals/pending", new List<PluginApprovalRequestView>
        {
            new() { InstallationId = 7, PluginName = "ExampleBoardPlugin", ManifestSha256 = "ABCDEF0123" }
        });

        var pending = await _service.GetPendingApprovalsAsync();

        Assert.Equal(7, Assert.Single(pending).InstallationId);
        Assert.Equal("GET /PluginApprovals/pending", _backend.LastRequest.ToString());
    }

    /// <summary>The decision travels whole: the manifest digest the dialog showed, each decision, the acknowledgements.</summary>
    [Fact]
    public async Task ADecisionRoundTripsAndReturnsTheResult()
    {
        _backend.OnPost("/PluginApprovals/7/decision", new PluginApprovalResult
        {
            InstallationId = 7, PluginKey = "example.board", State = DAL.Enums.PluginInstallationState.PartiallyApproved,
            Message = "Approved."
        });

        var response = await _service.DecideApprovalAsync(7, ApproveAll());

        Assert.True(response.Success);
        Assert.Equal(DAL.Enums.PluginInstallationState.PartiallyApproved, response.Result!.State);
        Assert.Equal("POST /PluginApprovals/7/decision", _backend.LastRequest.ToString());
        var sent = System.Text.Json.JsonSerializer.Deserialize<PluginApprovalDecision>(_backend.LastRequest.Body,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal("ABCDEF0123", sent.ManifestSha256);
        Assert.True(sent.AcknowledgeUnsigned);
        Assert.True(sent.EnableNow);
        Assert.Equal(20, sent.Decisions[1].Parameters!.MaxRows);
    }

    /// <summary>T620: the challenge is asked for with the decision itself, and the answer travels with the decision.</summary>
    [Fact]
    public async Task ADecisionsChallengeIsAskedForAndItsAnswerIsSentWithIt()
    {
        _backend.OnPost("/PluginApprovals/7/decision/proof", new PluginApprovalProofChallenge
        {
            Required = true, ProofId = "proof-1", OptionsJson = "{\"challenge\":\"AAAA\"}", ExpiresInSeconds = 300
        });
        _backend.OnPost("/PluginApprovals/7/decision", new PluginApprovalResult { InstallationId = 7, Message = "Approved." });
        var decision = ApproveAll();

        var asked = await _service.BeginApprovalProofAsync(7, decision);

        Assert.Null(asked.Error);
        Assert.Equal((true, "proof-1", "{\"challenge\":\"AAAA\"}", 300), (asked.Challenge!.Required, asked.Challenge.ProofId,
            asked.Challenge.OptionsJson, asked.Challenge.ExpiresInSeconds));
        Assert.Equal("POST /PluginApprovals/7/decision/proof", _backend.LastRequest.ToString());
        Assert.Contains("ABCDEF0123", _backend.LastRequest.Body);

        decision.Proof = new PluginApprovalProof { Id = "proof-1", Assertion = "{\"id\":\"AQ\"}" };
        await _service.DecideApprovalAsync(7, decision);
        var sent = System.Text.Json.JsonSerializer.Deserialize<PluginApprovalDecision>(_backend.LastRequest.Body,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(("proof-1", "{\"id\":\"AQ\"}"), (sent.Proof!.Id, sent.Proof.Assertion));
    }

    /// <summary>T620: an administrator with no key learns it from the challenge, before any key is asked for.</summary>
    [Fact]
    public async Task ARefusedChallengeCarriesTheServersReason()
    {
        _backend.OnPost("/PluginApprovals/7/decision/proof",
            new PluginApprovalError { Code = "security_key_required", Message = "Register a security key first." },
            HttpStatusCode.Forbidden);

        var asked = await _service.BeginApprovalProofAsync(7, ApproveAll());

        Assert.Null(asked.Challenge);
        Assert.Equal(("security_key_required", "Register a security key first."), (asked.Error!.Code, asked.Error.Message));
    }

    /// <summary>A refusal comes back with the server's code and sentence, not "Request failed with status code 409".</summary>
    [Theory]
    [InlineData(HttpStatusCode.Conflict, "manifest_digest_mismatch")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "widens")]
    [InlineData(HttpStatusCode.NotFound, "not_found")]
    [InlineData(HttpStatusCode.Forbidden, "security_key_proof_refused")]
    public async Task ARefusedDecisionCarriesTheServersReason(HttpStatusCode status, string code)
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        var service = ServiceRegistration.GetServiceProvider(s =>
        {
            s.AddSingleton<IRestService>(backend);
            s.AddSingleton(_authentication);
        }).GetRequiredService<IPluginsService>();
        backend.OnPost("/PluginApprovals/7/decision",
            new PluginApprovalError { Code = code, Message = "The package changed after the dialog opened." }, status);

        var response = await service.DecideApprovalAsync(7, ApproveAll());

        Assert.False(response.Success);
        Assert.Equal(code, response.Error!.Code);
        Assert.Equal("The package changed after the dialog opened.", response.Error.Message);
    }

    [Fact]
    public async Task ARefusalWithNoBodyStillSaysSomething()
    {
        _backend.OnStatus(Method.Post, "/PluginApprovals/7/reject", HttpStatusCode.InternalServerError);

        var response = await _service.RejectApprovalAsync(7);

        Assert.False(response.Success);
        Assert.False(string.IsNullOrWhiteSpace(response.Error!.Message));
    }

    [Fact]
    public async Task RejectRevokeAndVerifyUseTheirRoutes()
    {
        var result = new PluginApprovalResult { InstallationId = 7, Message = "done" };
        _backend.OnPost("/PluginApprovals/7/reject", result);
        _backend.OnPost("/PluginApprovals/7/revoke", result);
        _backend.OnPost("/PluginApprovals/7/verify", result);

        Assert.True((await _service.RejectApprovalAsync(7)).Success);
        Assert.Equal("POST /PluginApprovals/7/reject", _backend.LastRequest.ToString());

        Assert.True((await _service.RevokeApprovalAsync(7, PluginRevokeRequest.All)).Success);
        Assert.Equal("POST /PluginApprovals/7/revoke", _backend.LastRequest.ToString());
        Assert.Contains("\"all\"", _backend.LastRequest.Body);

        Assert.True((await _service.VerifyApprovalAsync(7)).Success);
        Assert.Equal("POST /PluginApprovals/7/verify", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task HistoryIsRequestedByPluginKeyAndPage()
    {
        _backend.OnGet("/PluginApprovals/example.board/history", new PluginGrantEventPage
        {
            Page = 2, PageSize = 25, Total = 30,
            Items = [new PluginGrantEventView { Id = 3, PluginKey = "example.board", Actor = "admin" }]
        });

        var page = await _service.GetApprovalHistoryAsync("example.board", 2, 25);

        Assert.Equal(30, page.Total);
        Assert.Equal("admin", Assert.Single(page.Items).Actor);
        Assert.Equal("GET /PluginApprovals/example.board/history?page=2&pageSize=25", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TheAccessLogIsRequestedByPluginKeyAndPage()
    {
        _backend.OnGet("/PluginApprovals/example.board/access-log", new PluginDataAccessPage
        {
            Page = 2, PageSize = 25, Total = 30,
            Items = [new PluginDataAccessEventView { Id = 3, UserName = "analyst", Capability = "data.risks.read", RowCount = 12 }]
        });

        var page = await _service.GetAccessLogAsync("example.board", 2, 25);

        Assert.Equal(30, page.Total);
        Assert.Equal(12, Assert.Single(page.Items).RowCount);
        Assert.Equal("GET /PluginApprovals/example.board/access-log?page=2&pageSize=25", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task AnExpiredSessionOnTheAccessLogDiscardsTheToken()
    {
        _backend.OnStatus(Method.Get, "/PluginApprovals/example.board/access-log", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetAccessLogAsync("example.board"));

        _authentication.Received().DiscardAuthenticationToken();
    }

    [Fact]
    public async Task AnExpiredSessionOnADecisionDiscardsTheToken()
    {
        _backend.OnStatus(Method.Post, "/PluginApprovals/7/decision", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.DecideApprovalAsync(7, ApproveAll()));

        _authentication.Received().DiscardAuthenticationToken();
    }

    // ---------------- S79 D4 (T617, T618): plugin windows ----------------

    [Fact]
    public async Task TheUiCatalogueIsAskedForInTheAppsLanguage()
    {
        _backend.OnGet("/PluginExtensions/ui", new PluginUiCatalogView
        {
            Items = [new PluginUiNavItemView { PluginKey = "example.board", ItemId = "board", WindowId = "board", Label = "Painel" }],
            Windows = [new PluginUiWindowView { PluginKey = "example.board", WindowId = "board", ReadsIncidents = true }]
        });

        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        PluginUiCatalogView catalog;
        try
        {
            catalog = await _service.GetUiCatalogAsync();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }

        Assert.Equal("Painel", Assert.Single(catalog.Items).Label);
        Assert.True(Assert.Single(catalog.Windows).ReadsIncidents);
        Assert.Equal("GET /PluginExtensions/ui", _backend.LastRequest.ToString());
        Assert.Equal("pt-BR", _backend.LastRequest.Headers["Accept-Language"]);
    }

    [Fact]
    public async Task AnExpiredSessionOnTheUiCatalogueDiscardsTheToken()
    {
        _backend.OnStatus(Method.Get, "/PluginExtensions/ui", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetUiCatalogAsync());
        _authentication.Received(1).DiscardAuthenticationToken();
    }

    private const string QueryPath = "/PluginExtensions/example.board/windows/board/sources/top/query";

    [Fact]
    public async Task APluginQuerySendsItsValuesInTheBodyAndNotInTheAddress()
    {
        _backend.OnPost(QueryPath, new PluginQueryResultView
        {
            Rows = [new PluginRowView { Values = { ["host"] = new PluginValueView { Text = "app.example.com" } }, ActionValue = "7" }]
        });

        var response = await _service.QueryPluginAsync("example.board", "board", "top", new PluginQueryInput
        {
            Parameters = { ["hostId"] = "7" }, Filters = { ["min_severity"] = "high" }
        });

        var row = Assert.Single(response.Result!.Rows!);
        Assert.Equal("app.example.com", row.Values["host"].Text);
        Assert.Equal("7", row.ActionValue);
        Assert.Null(response.Error);
        Assert.Equal("POST " + QueryPath, _backend.LastRequest.ToString());
        var sent = System.Text.Json.JsonSerializer.Deserialize<PluginQueryInput>(_backend.LastRequest.Body,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal("7", sent.Parameters["hostId"]);
        Assert.Equal("high", sent.Filters["min_severity"]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, PluginQueryError.NotOffered)]
    [InlineData(HttpStatusCode.NotFound, PluginQueryError.UnknownSource)]
    [InlineData(HttpStatusCode.UnprocessableEntity, PluginQueryError.InvalidInput)]
    [InlineData(HttpStatusCode.TooManyRequests, PluginQueryError.RateLimited)]
    public async Task ARefusedPluginQueryCarriesTheServersCode(HttpStatusCode status, string code)
    {
        _backend.OnPost(QueryPath, new PluginQueryError { Code = code, Message = "No." }, status);

        var response = await _service.QueryPluginAsync("example.board", "board", "top", new PluginQueryInput());

        Assert.Null(response.Result);
        Assert.Equal(code, response.Error!.Code);
        Assert.Single(_backend.Requests); // a refused query is not retried: each try is counted and audited
    }

    [Fact]
    public async Task AnExpiredSessionOnAPluginQueryDiscardsTheToken()
    {
        _backend.OnStatus(Method.Post, QueryPath, HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() =>
            _service.QueryPluginAsync("example.board", "board", "top", new PluginQueryInput()));
        _authentication.Received().DiscardAuthenticationToken();
    }

    [Fact]
    public async Task APluginQueryOfAClosedWindowIsCancelled()
    {
        _backend.OnPost(QueryPath, new PluginQueryResultView());
        using var closed = new System.Threading.CancellationTokenSource();
        await closed.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _service.QueryPluginAsync("example.board", "board", "top", new PluginQueryInput(), closed.Token));
    }
}
