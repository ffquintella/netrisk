using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using System.Windows.Input;
using API.Controllers;
using API.Security;
using ClientServices.Services;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Tools.Plugins;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using ReactiveUI.Builder;
using RestSharp;
using RestSharp.Authenticators;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.Secrets;
using ServerServices.Tests.SecurityKeys;
using ServerServices.Tests.ServiceTests;
using Xunit;
using IAuthenticationService = ClientServices.Interfaces.IAuthenticationService;
using IRestClient = RestSharp.IRestClient;
using IRestService = ClientServices.Interfaces.IRestService;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T621 (S79): the fixture extension plugin from its upload to the window a person sees, over HTTP. The API is composed by
/// its own <c>ServicesBootstrapper</c> and serves its own controllers and policies on a loopback port; the client is the
/// desktop's <see cref="PluginsRestService"/>; what it draws is the desktop's own catalogue, navigation items and window
/// state. Doubled: the database provider, the sign-in (the principal is resolved by the production
/// <see cref="IPrincipalResolver"/>, but no password or key is asked for), the administrator's security key (a
/// <see cref="SoftwareAuthenticator"/> that answers the API's own challenge, T620) and TLS. Not covered: the Avalonia window
/// itself.
/// </summary>
[Collection(PluginDirectoryCollection.Name)]
[TestSubject(typeof(PluginExtensionsController))]
public class PluginExtensionEndToEndTest : InMemoryServiceTestBase, IAsyncLifetime
{
    private const string PluginName = "FixtureExtensionPlugin";
    private const string PluginKey = "netrisk.fixture.extension";

    /// <summary>An administrator; a risk analyst assigned to entity 10; the same without the risk permission.</summary>
    private const string Admin = "admin", Analyst = "analyst", Outsider = "outsider";

    private const int AdminId = 1;

    private readonly string _pluginsRoot = Path.Combine(Path.GetTempPath(), "nr-e2e-" + Guid.NewGuid().ToString("N"));
    private readonly string _package = Path.Combine(Path.GetTempPath(), $"FixtureExtensionPlugin-{Guid.NewGuid():N}.zip");
    private WebApplication _api = null!;
    private string _address = null!;

    /// <summary>The administrator's registered key.</summary>
    private readonly SoftwareAuthenticator _key = new();

    /// <summary>What the desktop sets up once at start: ReactiveUI, and the logger its REST services take from a static accessor.</summary>
    static PluginExtensionEndToEndTest()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithCoreServices().BuildApp();
        ClientServices.ServiceProviderAccessor.Provider = new ServiceCollection()
            .AddSingleton<Serilog.ILogger>(new Serilog.LoggerConfiguration().CreateLogger()).BuildServiceProvider();
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_pluginsRoot);
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, _pluginsRoot);
        PackFixture();

        _api = BuildApi();
        Seed(_api.Services.GetRequiredService<IDalService>());
        await EnrolAdministratorsKeyAsync();
        await _api.StartAsync();
        _address = _api.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    public async ValueTask DisposeAsync()
    {
        await _api.DisposeAsync();
        Environment.SetEnvironmentVariable(PluginsService.PluginsPathEnvironmentVariable, null);
        File.Delete(_package);
        try
        {
            Directory.Delete(_pluginsRoot, recursive: true);
        }
        catch (Exception)
        {
            // A loaded plugin keeps its file open until the process ends; a leaked temp root is not a failure.
        }

        GC.SuppressFinalize(this);
    }

    // --- the journey -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheFixtureExtensionGoesFromItsUploadToTheWindowAPersonSees()
    {
        var admin = Client(Admin);
        var analyst = new PluginUiCatalog(Client(Analyst));

        // Uploaded: waiting, not loaded, offered to nobody.
        var uploaded = await admin.UploadPluginAsync(_package);
        Assert.True(uploaded.Success, uploaded.Message);
        Assert.Equal(PluginInstallationState.PendingApproval, uploaded.ApprovalRequest!.State);
        Assert.Empty(await admin.GetPluginsAsync());
        await analyst.StartSessionAsync();
        Assert.Empty(analyst.Current.Items);

        // Approved, less the network it asked for: loaded, and still off.
        var request = Assert.Single(await admin.GetPendingApprovalsAsync());
        var decided = await DecideWithKeyAsync(admin, request.InstallationId, new PluginApprovalDecision
        {
            ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
            Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput
            {
                Capability = c.Capability, Grant = c.Capability != PluginCapabilityIds.NetOutbound
            }).ToList()
        });
        Assert.True(decided.Saved, decided.ServerMessage ?? decided.MessageKey);
        Assert.Equal(PluginInstallationState.PartiallyApproved, StoredState(request.InstallationId));
        Assert.Empty(await admin.GetPendingApprovalsAsync());
        Assert.False(Assert.Single(await admin.GetPluginsAsync()).IsEnabled);
        await analyst.RefreshAsync();
        Assert.Empty(analyst.Current.Items);

        // Switched on: the analyst's navigation bar has the item, and it opens the window.
        await admin.SetPluginEnabledAsync(PluginName, true);
        await analyst.RefreshAsync();
        var item = Assert.Single(PluginNavItemsBuilder.Build(analyst.Current, "{0} ({1})", _ => Substitute.For<ICommand>()));
        Assert.Equal("Fixture board", item.Label);
        Assert.Equal("Fixture board (FixtureExtensionPlugin)", item.Tooltip);
        Assert.Equal(new PluginWindowKey(PluginKey, "board"), item.Window);

        // The window: the manifest's text, and the plugin's number over the two risks this person can see, of three.
        using var window = Open(analyst.Find(item.Window)!, Analyst);
        await window.OpenAsync();
        Assert.Empty(window.Notices);
        Assert.Equal("A fixture window.", Assert.IsType<PluginTextState>(window.Head[0]).Text);
        var tiles = Assert.IsType<PluginMetricsState>(window.Head[1]);
        Assert.Equal(("Risks", "2"), (Assert.Single(tiles.Tiles).Label, tiles.Tiles[0].Value));

        // The read is on record, in the analyst's name.
        var access = Assert.Single((await admin.GetAccessLogAsync(PluginKey)).Items);
        Assert.Equal((PluginCapabilityIds.RisksRead, PluginDataAccessOutcome.Allowed, 2, "Example Analyst"),
            (access.Capability, access.Outcome, access.RowCount, access.UserName));

        // Revoked while the window is open: the item goes, and the window clears what it had drawn.
        var revoked = await admin.RevokeApprovalAsync(request.InstallationId, PluginRevokeRequest.All);
        Assert.True(revoked.Success, revoked.Error?.Message);
        await window.LoadAsync();
        Assert.Empty(tiles.Tiles);
        Assert.True(Assert.Single(window.Notices).IsProblem);
        await analyst.RefreshAsync();
        Assert.Empty(analyst.Current.Items);
        Assert.Empty(analyst.Current.Windows);
    }

    /// <summary>
    /// [R] T620 (NR-2026-047) over the wire: the administrator's session alone, which used to approve the plugin and load
    /// its code, is answered 403 and changes nothing. The same request with their key's answer is accepted once.
    /// </summary>
    [Fact]
    public async Task AnAdministratorsSessionAloneApprovesNothing()
    {
        var admin = Client(Admin);
        var request = (await admin.UploadPluginAsync(_package)).ApprovalRequest!;
        var decision = Everything(request);

        var refused = await admin.DecideApprovalAsync(request.InstallationId, decision);

        Assert.Equal(PluginApprovalRefusedException.SecurityKeyProofRequired, refused.Error?.Code);
        Assert.Empty(await admin.GetPluginsAsync());
        Assert.Equal(PluginInstallationState.PendingApproval, Assert.Single(await admin.GetPendingApprovalsAsync()).State);

        Assert.True((await DecideWithKeyAsync(admin, request.InstallationId, decision)).Saved);
        Assert.True((await admin.RevokeApprovalAsync(request.InstallationId, PluginRevokeRequest.All)).Success);
        Assert.Equal(PluginInstallationState.PendingApproval, (await admin.UploadPluginAsync(_package)).ApprovalRequest!.State);
        var replayed = await admin.DecideApprovalAsync(request.InstallationId, decision);
        Assert.Equal(PluginApprovalRefusedException.SecurityKeyProofRefused, replayed.Error?.Code);
        Assert.Single(await admin.GetPendingApprovalsAsync());
    }

    /// <summary>The same installation, for a person who may not read risks: no item, no window, and a query is refused.</summary>
    [Fact]
    public async Task APersonWithoutTheRiskPermissionGetsNoRiskNumberThroughThePlugin()
    {
        await ApprovedAndOnAsync();
        var catalog = new PluginUiCatalog(Client(Outsider));
        await catalog.StartSessionAsync();

        var answer = await Client(Outsider).QueryPluginAsync(PluginKey, "board", "totals", new PluginQueryInput());

        Assert.Empty(catalog.Current.Items);
        Assert.Empty(catalog.Current.Windows);
        Assert.Null(answer.Result);
        Assert.Equal(PluginQueryError.NotOffered, answer.Error?.Code);
    }

    /// <summary>T619 over the same wire: the list and the setting an administrator sees; nobody else reads it.</summary>
    [Fact]
    public async Task AnAdministratorSeesWhatRequireManifestWouldRefuseAndNobodyElseDoes()
    {
        var vault = Path.Combine(_pluginsRoot, "Vault");
        Directory.CreateDirectory(vault);
        foreach (var file in Directory.GetFiles(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures")))
            File.Copy(file, Path.Combine(vault, Path.GetFileName(file)));

        var view = await Client(Admin).GetPluginsWithoutManifestAsync();

        Assert.False(view.RequireManifest);
        Assert.Equal(("FixtureVaultPlugin", true), (Assert.Single(view.Plugins).Name, view.Plugins[0].IsLoaded));
        var refused = await Assert.ThrowsAsync<RestComunicationException>(() => Client(Analyst).GetPluginsWithoutManifestAsync());
        Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<HttpRequestException>(refused.InnerException).StatusCode);
    }

    private async Task ApprovedAndOnAsync()
    {
        var admin = Client(Admin);
        var request = (await admin.UploadPluginAsync(_package)).ApprovalRequest!;
        Assert.True((await DecideWithKeyAsync(admin, request.InstallationId, Everything(request))).Saved);
        await admin.SetPluginEnabledAsync(PluginName, true);
    }

    private static PluginApprovalDecision Everything(PluginApprovalRequestView request) => new()
    {
        ManifestSha256 = request.ManifestSha256, AcknowledgeUnsigned = true, AcknowledgeHighRisk = true,
        Decisions = request.Capabilities.Select(c => new PluginCapabilityDecisionInput { Capability = c.Capability, Grant = true }).ToList()
    };

    /// <summary>The desktop's own Approve: the decision's challenge, the key's answer, and both sent together.</summary>
    private Task<PluginApprovalSubmissionResult> DecideWithKeyAsync(PluginsRestService admin, int installationId,
        PluginApprovalDecision decision) =>
        new PluginApprovalSubmission(admin, options =>
            Task.FromResult(new PluginApprovalKeyAnswer(_key.Assert(options, AdminId), null))).SendAsync(installationId, decision);

    /// <summary>Registers <see cref="_key"/> through the API's own ceremony; confirming it is S60's subject, not this one's.</summary>
    private async Task EnrolAdministratorsKeyAsync()
    {
        var webAuthn = _api.Services.GetRequiredService<IWebAuthnService>();
        var options = await webAuthn.BeginRegistrationAsync(AdminId, new SecurityKeyActor(AdminId, Admin), "example key");
        var registered = await webAuthn.CompleteRegistrationAsync(options.CeremonyId, _key.Register(options.OptionsJson));
        Assert.True(registered.Success, registered.Error);

        await using var db = _api.Services.GetRequiredService<IDalService>().GetContext(withIdentity: false, bypassEntityScope: true);
        (await db.WebAuthnCredentials.SingleAsync(c => c.UserId == AdminId)).ConfirmedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private PluginInstallationState StoredState(int installationId)
    {
        using var db = _api.Services.GetRequiredService<IDalService>().GetContext(withIdentity: false, bypassEntityScope: true);
        return db.PluginInstallations.Single(i => i.Id == installationId).State;
    }

    // --- the desktop's side ------------------------------------------------------------------------------------------

    private PluginsRestService Client(string login) =>
        new(new LoopbackRestService(_address, login), Substitute.For<IAuthenticationService>());

    private PluginWindowState Open(PluginUiWindowView window, string login) => new(window, null, Client(login),
        new PluginTextContext(key => key, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));

    /// <summary>The desktop's REST client options, over plain HTTP and with a person's name where the session token goes.</summary>
    private sealed class LoopbackRestService(string address, string login) : IRestService
    {
        public RestClient GetClient(IAuthenticator? autenticator = null, bool ignoreTimeVerification = false,
            bool reportErrorResponses = false)
        {
            var client = new RestClient(new RestClientOptions(address)
            {
                ThrowOnAnyError = !reportErrorResponses, FollowRedirects = false, Timeout = TimeSpan.FromSeconds(30)
            });
            client.AddDefaultHeader(SignedInAs.Header, login);
            return client;
        }

        public IRestClient GetReliableClient(IAuthenticator? autenticator = null, bool ignoreTimeVerification = false,
            bool reportErrorResponses = false) => GetClient(autenticator, ignoreTimeVerification, reportErrorResponses);
    }

    // --- the API's side ----------------------------------------------------------------------------------------------

    private static WebApplication BuildApi()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["email:from"] = "no-reply@netrisk.test", ["email:smtp:server"] = "localhost", ["email:smtp:port"] = "25",
            ["languages:availableLocales:0"] = "en-US", ["languages:defaultLocale"] = "en-US",
            ["Database:ConnectionString"] = "server=localhost;database=netrisk_tests"
        }).Build();

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        builder.Services.AddLogging();
        builder.Services.AddSingleton(Serilog.Log.Logger);
        builder.Services.AddSingleton<ILocalizationService>(sp =>
            new ServerServices.Services.LocalizationService(sp.GetRequiredService<ILoggerFactory>(), typeof(PluginsController).Assembly));
        API.ServicesBootstrapper.RegisterServices(builder.Services, config);
        builder.Services.AddControllers().AddApplicationPart(typeof(PluginsController).Assembly);

        // The start-up checks and janitors touch the host's key store and a real database; no request needs them.
        foreach (var hosted in builder.Services.Where(d => d.ServiceType == typeof(IHostedService) &&
                     d.ImplementationType?.Assembly == typeof(PluginsController).Assembly).ToList())
            builder.Services.Remove(hosted);

        var database = Guid.NewGuid().ToString();
        builder.Services.Replace(ServiceDescriptor.Singleton<IDalService>(sp =>
            new RequestDalService(database, config, sp.GetRequiredService<IHttpContextAccessor>())));

        // The scheme names every policy of the API asks for; one of them answers, as headerSelector forwards to one.
        builder.Services.AddAuthentication("headerSelector")
            .AddScheme<AuthenticationSchemeOptions, SignedInAs>("headerSelector", null)
            .AddScheme<AuthenticationSchemeOptions, SignedInAs>("BasicAuthentication", null)
            .AddScheme<AuthenticationSchemeOptions, SignedInAs>("Bearer", null);

        // The order of API/Program.cs, without HTTPS redirection.
        var app = builder.Build();
        app.UseMiddleware<API.Middleware.SecurityHeadersMiddleware>(API.Middleware.SecurityHeadersMiddleware.PolicyFrom(config));
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseMiddleware<ApiTokenRateLimitMiddleware>();
        app.UseAuthorization();
        app.UseMiddleware<API.Middleware.AgentAttributionMiddleware>();
        app.UseMiddleware<API.Middleware.EntityScopeViolationMiddleware>();
        app.MapControllers();
        return app;
    }

    /// <summary>The production DAL — identity, entity scope and audit from the request — over the in-memory provider.</summary>
    private sealed class RequestDalService(string database, IConfiguration config, IHttpContextAccessor accessor)
        : DalService(config, accessor)
    {
        protected override DbContextOptionsBuilder<NRDbContext> GetDbContextOptionsBuilder() =>
            new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(database);
    }

    /// <summary>
    /// Signs in whoever the header names, with the claims <c>JwtAuthenticationHandler</c> issues for that user's row. It
    /// proves nothing about signing in; it is here so the policies and the entity scope run on a real principal.
    /// </summary>
    private sealed class SignedInAs(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
        IDalService dal, IPrincipalResolver principals) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Header = "X-Test-Signed-In-As";

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Scheme.Name != "headerSelector" || !Request.Headers.TryGetValue(Header, out var login))
                return AuthenticateResult.NoResult();

            await using var db = dal.GetContext(withIdentity: false);
            var user = await db.Users.SingleAsync(u => u.Login == login.ToString());
            var principal = await principals.ResolveAsync(user);

            var claims = new List<Claim> { new(ClaimTypes.Name, user.Login), new(ClaimTypes.Sid, user.Value.ToString()) };
            if (user.Admin) claims.Add(new Claim(ClaimTypes.Role, "Admin"));
            claims.AddRange(principal.PermissionKeys.Select(p => new Claim("Permission", p)));
            claims.AddRange(EntityScopeClaims.ForUser(user.Admin, principal.PermissionKeys, principal.EntityIds));
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")), Scheme.Name));
        }
    }

    // --- the data ----------------------------------------------------------------------------------------------------

    private static void Seed(IDalService dal)
    {
        using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        var risks = new Permission { Id = 1, Key = "riskmanagement", Name = "riskmanagement", Description = "" };
        db.Permissions.Add(risks);
        db.Users.AddRange(Person(AdminId, Admin, "Example Administrator", admin: true), Person(2, Analyst, "Example Analyst", false, risks),
            Person(3, Outsider, "Example Outsider"));
        db.Entities.AddRange(Entity(10, null), Entity(11, 10), Entity(20, null));
        db.UserEntityRoles.AddRange(new[] { 2, 3 }.Select(user => new UserEntityRole
        {
            UserId = user, EntityId = 10, RoleId = 1, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc)
        }));
        db.Risks.AddRange(Risk(1, 10), Risk(2, 11), Risk(3, 20));
        db.SaveChanges();
    }

    private static User Person(int id, string login, string name, bool admin = false, params Permission[] permissions) => new()
    {
        Value = id, Enabled = true, Name = name, Login = login, Email = $"{login}@example.com", Type = "local", Admin = admin,
        Password = "x"u8.ToArray(), Lang = "en", Permissions = permissions.ToList()
    };

    private static Entity Entity(int id, int? parent) =>
        new() { Id = id, Parent = parent, DefinitionName = "organization", DefinitionVersion = "1", Status = "active" };

    private static Risk Risk(int id, int entityId) => new()
    {
        Id = id, Subject = $"Risk {id}", Status = "New", ReferenceId = "", ControlNumber = "", Assessment = "", Notes = "",
        RiskCatalogMapping = "", ThreatCatalogMapping = "", EntityId = entityId, Owner = 1, Manager = 1, SubmittedBy = 1,
        SubmissionDate = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), LastUpdate = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc)
    };

    private void PackFixture()
    {
        var staged = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginFixtures.Extension");
        Assert.True(Directory.Exists(staged), "The extension plugin fixture was not staged.");
        using var archive = ZipFile.Open(_package, ZipArchiveMode.Create);
        foreach (var file in Directory.GetFiles(staged)) archive.CreateEntryFromFile(file, Path.GetFileName(file));
    }
}
