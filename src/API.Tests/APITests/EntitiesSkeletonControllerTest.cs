using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Model.DecisionCycle;
using Model.Entities;
using Model.Findings;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;
using ILogger = Serilog.ILogger;

namespace API.Tests.APITests;

/// <summary>
/// T674 (S81 §5): <c>GET /Entities/Skeleton</c> as a request reaches it — routing, the authorization middleware with the
/// production policies, model binding, the action and its JSON — over the real <see cref="EntitiesService"/> and the
/// production <see cref="DalService"/> (only the provider is in-memory). What it answers is compared with what
/// <c>GET /Entities</c> and <c>GET /DataCatalogue/Records</c> answer to the same caller, through the same pipeline.
/// </summary>
[TestSubject(typeof(EntitiesController))]
public class EntitiesSkeletonControllerTest
{
    private const string Login = "someone";
    private const string Secret = "MARKER";
    private const int Org = 1, Sensitive = 2, Clinic = 10, Ward = 11, Portal = 12, Records = 30, Uncatalogued = 31;

    private readonly HttpContextAccessor _accessor = new();
    private readonly LogSink _log = new();
    private readonly RequestDelegate _pipeline;
    private readonly IServiceProvider _services;

    public EntitiesSkeletonControllerTest() => (_pipeline, _services) = Pipeline();

    // ---- the application under test ---------------------------------------------------------------------------------------

    private (RequestDelegate, IServiceProvider) Pipeline(Action<IServiceCollection>? configure = null)
    {
        var dal = new InMemoryPrincipalDal(Guid.NewGuid().ToString(), _accessor);
        Seed(dal);

        var users = Substitute.For<IUsersService>();
        users.GetUser(Login).Returns(new User { Value = 7, Name = Login, Login = Login, Lang = "en" });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new DiagnosticListener(nameof(EntitiesSkeletonControllerTest)));
        services.AddSingleton<DiagnosticSource>(sp => sp.GetRequiredService<DiagnosticListener>());
        services.AddRouting();
        services.AddControllers().AddApplicationPart(typeof(ApiBaseController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles);
        services.AddAuthentication("Bearer")
            .AddScheme<AuthenticationSchemeOptions, TestScheme>("headerSelector", _ => { })
            .AddScheme<AuthenticationSchemeOptions, TestScheme>("BasicAuthentication", _ => { })
            .AddScheme<AuthenticationSchemeOptions, TestScheme>("Bearer", _ => { });
        services.AddAuthorization();
        services.AddSingleton(PolicyProvider());
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        services.AddSingleton<ILogger>(new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(_log).CreateLogger());
        services.AddSingleton<IHttpContextAccessor>(_accessor);
        services.AddSingleton<IDalService>(dal);
        services.AddSingleton(users);
        services.AddTransient<IEntitiesService, EntitiesService>();
        services.AddTransient<IDataCatalogueService, DataCatalogueService>();
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider();
        var app = new ApplicationBuilder(provider);
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseEndpoints(endpoints => endpoints.MapControllers());
        return (app.Build(), provider);
    }

    /// <summary>The production policy provider: the policies evaluated here are the API's own.</summary>
    private static IAuthorizationPolicyProvider PolicyProvider() => (IAuthorizationPolicyProvider)Activator.CreateInstance(
        typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
        Substitute.For<IFaceIDService>(), Substitute.For<IPluginsService>())!;

    private void Seed(IDalService dal)
    {
        using var db = dal.GetContext(withIdentity: false, bypassEntityScope: true);
        db.Users.Add(new User
        {
            Value = 7, Enabled = true, Name = Login, Login = Login, Email = "s@example.test", Type = "local", Password = "secret"u8.ToArray()
        });
        var property = 0;
        void Add(int id, string type, int? parent, params (string Type, string Value)[] properties)
        {
            db.Entities.Add(new Entity
            {
                Id = id, DefinitionName = type, DefinitionVersion = "2.12", Status = "active", Parent = parent,
                Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1).AddDays(id), CreatedBy = 1, UpdatedBy = 1
            });
            foreach (var (name, value) in properties.Prepend(("name", $"{Secret} name {id}")))
                db.EntitiesProperties.Add(new EntitiesProperty { Id = ++property, Entity = id, Type = name, Name = name, Value = value, OldValue = "" });
        }

        Add(Org, "organization", null, ("email", Secret));
        Add(Sensitive, "securityClassificationLevel", Org, ("sensitive", "True"));
        Add(Clinic, "application", Org, ("securityClassification", "2"), ("description", Secret));
        Add(Ward, "applicationModule", Clinic);
        Add(Portal, "application", Org);
        Add(Records, "organizationData", Org);
        Add(Uncatalogued, "organizationData", Org);
        db.DataCatalogueEntries.Add(new DataCatalogueEntry
        {
            EntityId = Records, PersonalData = PersonalDataCategory.SensitivePersonal, InvolvesMinors = true, LargeVolume = false,
            StrategicResearch = false, CreatedAt = new DateTime(2026, 1, 1)
        });
        db.SaveChanges();
    }

    // ---- one request ------------------------------------------------------------------------------------------------------

    private sealed record Answer(int Status, string Body, IHeaderDictionary Headers)
    {
        public EntitySkeletonDto Skeleton => JsonSerializer.Deserialize<EntitySkeletonDto>(Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        public string? Error
        {
            get
            {
                using var document = JsonDocument.Parse(Body);
                Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("message").GetString()));
                return document.RootElement.GetProperty("error").GetString();
            }
        }
    }

    private Task<Answer> Get(string pathAndQuery, ClaimsPrincipal? user) => Get(_pipeline, _services, pathAndQuery, user);

    private async Task<Answer> Get(RequestDelegate pipeline, IServiceProvider services, string pathAndQuery, ClaimsPrincipal? user)
    {
        using var scope = services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var parts = pathAndQuery.Split('?', 2);
        http.Request.Method = "GET";
        http.Request.Path = parts[0];
        if (parts.Length == 2) http.Request.QueryString = new QueryString("?" + parts[1]);
        http.Items[nameof(TestScheme)] = user;
        var body = new MemoryStream();
        http.Response.Body = body;
        _accessor.HttpContext = http;

        await pipeline(http);
        return new Answer(http.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()), http.Response.Headers);
    }

    private static ClaimsPrincipal Person(params Claim[] claims) => new(new ClaimsIdentity(
        claims.Prepend(new Claim(ClaimTypes.Sid, "7")).Prepend(new Claim(ClaimTypes.Name, Login)), "Bearer"));

    private static Claim Permission(string key) => new("Permission", key);
    private static readonly Claim Global = new("scope", "global");

    private static ClaimsPrincipal Token(string kind, string confinement, params string[] scopes) => new(new ClaimsIdentity(
        new Claim[]
        {
            new(ClaimTypes.Name, Login), new(ClaimTypes.Sid, "7"), new(ClaimTypes.Role, "Admin"), Global,
            new(ApiTokenAuthenticationHandler.TokenIdClaimType, "12"), new(ApiTokenAuthenticationHandler.KindClaimType, kind),
            new(ApiTokenAuthenticationHandler.ConfinementClaimType, confinement)
        }.Concat(scopes.Select(s => new Claim(ApiTokenAuthenticationHandler.ScopeClaimType, s))), ApiTokenAuthenticationHandler.SchemeName));

    // ---- who reads it (S81 I5, I6; D1–D4) -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("/Entities/Skeleton")]
    [InlineData("/Entities/Skeleton/v1")]
    public async Task TestNobodyReadsItWithoutASession(string route)
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Get(route, null)).Status);
        Assert.Equal(StatusCodes.Status200OK, (await Get(route, Person())).Status); // D1: any valid user, as GET /Entities
    }

    /// <summary>D2: closed to tokens — a delegated one, whatever scopes it holds, and a legacy one that is only observed.</summary>
    [Theory]
    [InlineData("/Entities/Skeleton", true)]
    [InlineData("/Entities/Skeleton", false)]
    [InlineData("/Entities/Skeleton/v1", true)]
    [InlineData("/Entities/Skeleton/v1", false)]
    public async Task TestNoApiTokenReadsIt(string route, bool delegated)
    {
        var token = delegated
            ? Token(ApiTokenAuthenticationHandler.DelegatedKind, ApiTokenAuthenticationHandler.ConfinementEnforced,
                ApiTokenScopes.EntitiesRead, ApiTokenScopes.EntitiesWrite, ApiTokenScopes.HostsRead)
            : Token(ApiTokenAuthenticationHandler.LegacyKind, ApiTokenAuthenticationHandler.ConfinementObserved, ApiTokenScopes.VulnerabilitiesRead);

        var answer = await Get(route, token);

        Assert.Equal(StatusCodes.Status403Forbidden, answer.Status);
        Assert.DoesNotContain(Secret, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("rows", answer.Body, StringComparison.Ordinal);
    }

    /// <summary>D3: the entity map is not scoped, so a caller of one unit gets the rows a global one gets — as from GET /Entities.</summary>
    [Fact]
    public async Task TestAScopedAndAGlobalCallerReadTheSameSkeletonAndNothingTheMapDoesNotHold()
    {
        foreach (var route in new[] { "/Entities/Skeleton?fields=summary", "/Entities/Skeleton?ids=11,30&children=true&fields=summary" })
        {
            var global = await Get(route, Person(Global));
            var scoped = await Get(route, Person(new Claim("entity_id", Portal.ToString())));

            Assert.Equal(StatusCodes.Status200OK, global.Status);
            Assert.Equal(global.Body, scoped.Body);
        }

        var skeleton = (await Get("/Entities/Skeleton?fields=summary", Person(new Claim("entity_id", Portal.ToString())))).Skeleton;
        var map = JsonSerializer.Deserialize<List<Entity>>(
            (await Get("/Entities?propertyLoad=true", Person(new Claim("entity_id", Portal.ToString())))).Body,
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!.ToDictionary(e => e.Id);
        Assert.Equal(map.Keys.Order(), skeleton.Rows.Select(r => r.Id));
        Assert.All(skeleton.Rows, row =>
        {
            var entity = map[row.Id];
            string?[] Values(string type) => entity.EntitiesProperties.Where(p => p.Type == type).Select(p => (string?)p.Value).ToArray();
            Assert.Equal((entity.Parent, entity.DefinitionName, entity.Status, (DateTime?)entity.Updated), (row.ParentId, row.Type, row.Status, row.UpdatedAt));
            Assert.Equal(Values("name").Single(), row.Name);
            Assert.Equal(Values("securityClassification"), row.Classification?.ToArray() ?? []);
            Assert.All(row.Sensitive ?? [], v => Assert.Contains(v, Values("sensitive")));
        });
    }

    public static TheoryData<string, bool> CatalogueReaders() => new()
    {
        { "", false }, { "Permission:reports", false }, { "Permission:governance", false },
        { "Permission:third_party_manage", false }, { $"{ClaimTypes.Role}:ThirdLineAuditor", false },
        { $"{ClaimTypes.Role}:Admin", true }, { $"{ClaimTypes.Role}:Administrator", true },
        { "Permission:riskmanagement", true }, { "Permission:data_catalogue_manage", true },
        // The third line as it is seeded: it reads the catalogue, so its read-only rule must not refuse it here either.
        { string.Join('|', ThirdLineAssurance.ReadPermissions.Append(ThirdLineAssurance.PermissionKey).Select(p => "Permission:" + p)), true }
    };

    /// <summary>D4: the marks go exactly to whoever GET /DataCatalogue/Records admits, evaluated through the same pipeline.</summary>
    [Theory]
    [MemberData(nameof(CatalogueReaders))]
    public async Task TestTheCatalogueMarksGoExactlyToWhoeverReadsTheCatalogue(string claims, bool reads)
    {
        var person = Person(claims.Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Select(c => new Claim(c[..c.LastIndexOf(':')], c[(c.LastIndexOf(':') + 1)..])).ToArray());

        Assert.Equal(reads ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden, (await Get("/DataCatalogue/Records", person)).Status);
        foreach (var route in new[] { "/Entities/Skeleton/v1", "/Entities/Skeleton/v1?ids=30,31" })
        {
            var skeleton = (await Get(route, person)).Skeleton;

            Assert.Equal(reads, skeleton.CatalogueIncluded);
            var marks = skeleton.Rows.Where(r => r.Catalogue is not null).ToDictionary(r => r.Id, r => r.Catalogue!);
            Assert.Equal(reads ? new[] { Records, Uncatalogued } : [], marks.Keys.Order());
            if (!reads) continue;
            Assert.Equal((true, PersonalDataCategory.SensitivePersonal, true),
                (marks[Records].Catalogued, marks[Records].PersonalData, marks[Records].InvolvesMinors));
            Assert.Equal((false, null), (marks[Uncatalogued].Catalogued, marks[Uncatalogued].PersonalData));
        }
    }

    // ---- what it answers --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheClosureOfAnEntityBringsItsAncestorsAndTheirLevels()
    {
        var skeleton = (await Get("/Entities/Skeleton/v1?ids=11", Person())).Skeleton;

        Assert.Equal([Org, Clinic, Ward], skeleton.Answerable);
        Assert.Equal([Org, Sensitive, Clinic, Ward], skeleton.Rows.Select(r => r.Id));
        Assert.Equal(["True"], skeleton.Rows.Single(r => r.Id == Sensitive).Sensitive);
        Assert.All(skeleton.Rows, r => Assert.Null(r.Name)); // not without fields=summary
    }

    [Fact]
    public async Task TestChildrenAreAnsweredOnRequest()
    {
        Assert.Equal([Org, Clinic], (await Get("/Entities/Skeleton?ids=10&children=false", Person())).Skeleton.Answerable);
        Assert.Equal([Org, Clinic, Ward], (await Get("/Entities/Skeleton?ids=10&children=true", Person())).Skeleton.Answerable);
    }

    /// <summary>An id that does not exist is not among the rows; the answer is never a 404, which means "no such route".</summary>
    [Fact]
    public async Task TestAnUnknownIdIsA200WithoutTheRow()
    {
        var answer = await Get("/Entities/Skeleton/v1?ids=999,12", Person());

        Assert.Equal(StatusCodes.Status200OK, answer.Status);
        Assert.Equal([Org, Portal], answer.Skeleton.Rows.Select(r => r.Id));
        answer = await Get("/Entities/Skeleton/v1?ids=999", Person());
        Assert.Equal(StatusCodes.Status200OK, answer.Status);
        Assert.Empty(answer.Skeleton.Rows);
    }

    /// <summary>S81 I3: no intermediary keeps an answer the classification is decided on, a refusal included.</summary>
    [Theory]
    [InlineData("/Entities/Skeleton/v1", StatusCodes.Status200OK)]
    [InlineData("/Entities/Skeleton/v1?ids=x", StatusCodes.Status400BadRequest)]
    public async Task TestTheAnswerIsNeverStored(string route, int status)
    {
        var answer = await Get(route, Person());

        Assert.Equal(status, answer.Status);
        Assert.Equal("no-store", answer.Headers.CacheControl.ToString());
    }

    // ---- bounded input (S81 I8) -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("ids=", "invalid_ids")] // read as "not sent", it would answer every entity
    [InlineData("ids=%20", "invalid_ids")]
    [InlineData("ids", "invalid_ids")]
    [InlineData("ids=1,", "invalid_ids")]
    [InlineData("ids=1,abc", "invalid_ids")]
    [InlineData("ids=0", "invalid_ids")]
    [InlineData("ids=-1", "invalid_ids")]
    [InlineData("ids=99999999999", "invalid_ids")]
    [InlineData("children=true", "children_requires_ids")]
    [InlineData("children=false", "children_requires_ids")]
    [InlineData("ids=1&children=yes", "invalid_children")]
    [InlineData("ids=1&children=", "invalid_children")]
    [InlineData("fields=all", "invalid_fields")]
    [InlineData("fields=", "invalid_fields")]
    [InlineData("fields=Summary,name", "invalid_fields")]
    public async Task TestAnythingTheContractDoesNotNameIsRefused(string query, string error)
    {
        foreach (var route in new[] { "/Entities/Skeleton", "/Entities/Skeleton/v1" })
        {
            var answer = await Get($"{route}?{query}", Person());

            Assert.Equal(StatusCodes.Status400BadRequest, answer.Status);
            Assert.Equal(error, answer.Error);
        }
    }

    [Fact]
    public async Task TestAHundredIdsAreAnsweredAndOneMoreIsRefused()
    {
        string Ids(int count) => string.Join(",", Enumerable.Range(1, count));

        Assert.Equal(StatusCodes.Status200OK, (await Get("/Entities/Skeleton/v1?ids=" + Ids(100), Person())).Status);
        var refused = await Get("/Entities/Skeleton/v1?ids=" + Ids(101), Person());
        Assert.Equal((StatusCodes.Status400BadRequest, "too_many_ids"), (refused.Status, refused.Error));
    }

    /// <summary>Repeated, every id is taken: model binding alone would keep the first and drop the rest without a word.</summary>
    [Fact]
    public async Task TestIdsSentTwiceAreAllAnswered()
    {
        var skeleton = (await Get("/Entities/Skeleton/v1?ids=12&ids=30", Person())).Skeleton;

        Assert.Equal([Org, Portal, Records], skeleton.Answerable);
    }

    // ---- an older server (S81 D7) -------------------------------------------------------------------------------------------

    /// <summary>
    /// Why the desktop calls <c>/Entities/Skeleton/v1</c>: where there is no such action, one segment under <c>/Entities</c>
    /// is taken as an id and refused with 400, and two segments are the 404 the client falls back on.
    /// </summary>
    [Fact]
    public async Task TestARouteThatDoesNotExistIs404OnlyWithTwoSegments()
    {
        Assert.Equal(StatusCodes.Status400BadRequest, (await Get("/Entities/NoSuchAction", Person())).Status);
        Assert.Equal(StatusCodes.Status404NotFound, (await Get("/Entities/NoSuchAction/v1", Person())).Status);
        Assert.Equal(StatusCodes.Status404NotFound, (await Get("/Entities/Skeleton/v2", Person())).Status);
    }

    // ---- failures and the log -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAFailureIsA500ThatSaysNothing()
    {
        var failing = Substitute.For<IEntitiesService>();
        failing.GetSkeletonAsync(Arg.Any<EntitySkeletonQuery>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns<EntitySkeletonDto>(_ => throw new InvalidOperationException(Secret));
        var (pipeline, services) = Pipeline(s => s.AddSingleton(failing));

        var answer = await Get(pipeline, services, "/Entities/Skeleton/v1", Person());

        Assert.Equal(StatusCodes.Status500InternalServerError, answer.Status);
        Assert.DoesNotContain(Secret, answer.Body, StringComparison.Ordinal);
    }

    /// <summary>S81 I7: the log says who read it, how and how much — no id asked for, no name, no value.</summary>
    [Fact]
    public async Task TestTheLogHasCountsAndNeitherNamesNorValues()
    {
        await Get("/Entities/Skeleton/v1?ids=12,30&fields=summary", Person(Permission("riskmanagement")));

        var line = Assert.Single(_log.Lines, l => l.Contains("entity skeleton", StringComparison.Ordinal));
        Assert.Equal("User:7 read the entity skeleton: \"closure\", 2 id(s) asked for, fields Summary, catalogue True, 3 row(s)", line);

        await Get("/Entities/Skeleton/v1?ids=" + Secret, Person());
        await Get("/Entities/Skeleton/v1?fields=" + Secret, Person());
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }

    // ---- doubles ----------------------------------------------------------------------------------------------------------

    private sealed class LogSink : ILogEventSink
    {
        public List<string> Lines { get; } = [];
        public void Emit(LogEvent logEvent) => Lines.Add(logEvent.RenderMessage());
    }

    /// <summary>The production DAL service with the provider swapped: scope and identity come from the request.</summary>
    private sealed class InMemoryPrincipalDal(string name, IHttpContextAccessor accessor)
        : DalService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = "server=localhost;database=netrisk_tests"
        }).Build(), accessor)
    {
        protected override DbContextOptionsBuilder<NRDbContext> GetDbContextOptionsBuilder() =>
            new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(name);
    }

    /// <summary>Authenticates each request as the principal the test put beside it, or as nobody.</summary>
    private sealed class TestScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            Context.Items[nameof(TestScheme)] is ClaimsPrincipal user
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name))
                : AuthenticateResult.NoResult());
    }
}
