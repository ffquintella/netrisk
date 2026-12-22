using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Http;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.DI;
using ClientServices.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using Model.Exceptions;
using NSubstitute;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// Drives <see cref="EntitiesRestService"/> over a programmable HTTP backend plus a deterministic
/// in-memory cache.
///
/// The cache is a hand-written fake rather than the shipped <c>MemoryCacheService</c> so the tests
/// can assert which keys the service invalidated, which <see cref="IMemoryCacheService"/> itself
/// does not expose. It is not an NSubstitute double, because most of this service round-trips
/// through the cache after every call (it returns <c>GetCachedEntities(...)</c>, not the HTTP
/// payload) and a substitute answering null there makes the service throw before it can return.
///
/// The <see cref="IAuthenticationService"/> is a substitute so the <c>Unauthorized</c> branch cannot
/// reach <c>MutableConfigurationService</c>, which writes a LiteDB file on disk.
/// </summary>
[TestSubject(typeof(EntitiesRestService))]
public class EntitiesRestServiceTest : BaseServiceTest
{
    private sealed class FakeMemoryCache : IMemoryCacheService
    {
        private readonly Dictionary<(Type Type, string Key), object> _values = new();

        public List<string> Removals { get; } = new();

        public void Set<T>(string key, T value, TimeSpan? timeSpan = null)
        {
            if (value is null) return;
            _values[(typeof(T), key)] = value;
        }

        public T? Get<T>(string key)
            => _values.TryGetValue((typeof(T), key), out var value) ? (T)value : default;

        public void Remove<T>(string key)
        {
            Removals.Add($"{typeof(T).Name}:{key}");

            if (key == "*")
            {
                foreach (var stored in _values.Keys.Where(k => k.Type == typeof(T)).ToList())
                {
                    _values.Remove(stored);
                }
                return;
            }

            _values.Remove((typeof(T), key));
        }

        public bool HasCache<T>(string key)
            => key == "*"
                ? _values.Keys.Any(k => k.Type == typeof(T))
                : _values.ContainsKey((typeof(T), key));

        public void Clear() => _values.Clear();
    }

    private readonly StubRestBackend _backend = new();
    private readonly FakeMemoryCache _cache = new();
    private readonly IAuthenticationService _authentication = Substitute.For<IAuthenticationService>();
    private readonly IEntitiesService _service;

    public EntitiesRestServiceTest()
    {
        _service = ServiceRegistration
            .GetServiceProvider(s =>
            {
                s.AddSingleton<IRestService>(_backend);
                s.AddSingleton<IMemoryCacheService>(_cache);
                s.AddSingleton(_authentication);
            })
            .GetRequiredService<IEntitiesService>();
    }

    private static Entity NamedEntity(int id, string name, string definition = "Server") => new()
    {
        Id = id,
        DefinitionName = definition,
        DefinitionVersion = "1.0",
        Status = "active",
        CreatedBy = 1,
        UpdatedBy = 1,
        EntitiesProperties = new List<EntitiesProperty>
        {
            new() { Id = id * 10, Type = "name", Value = name, Name = "name-" + id, OldValue = "", Entity = id }
        }
    };

    private static EntityDto NamedDto(int id, string name) => new()
    {
        Id = id,
        DefinitionName = "Server",
        Status = "active",
        EntitiesProperties = [new EntitiesPropertyDto { Id = id * 10, Type = "name", Value = name, Name = "name-" + id }]
    };

    private static EntitiesConfiguration Configuration() => new()
    {
        Version = "1.2",
        Definitions = new Dictionary<string, EntityDefinition>
        {
            ["Server"] = new()
            {
                IsRoot = false,
                IconKind = "Server",
                AllowedChildren = ["Service"],
                Properties = new Dictionary<string, EntityType>
                {
                    ["name"] = new()
                    {
                        Type = "string", Label = "Name", Nullable = false, DefaultValue = "new-server",
                        MinSize = 1, MaxSize = 100
                    },
                    ["notes"] = new()
                    {
                        Type = "string", Label = "Notes", Nullable = true, DefaultValue = null
                    }
                }
            }
        }
    };

    // ---------------------------------------------------------------- ClearCache

    [Fact]
    public async Task TestGetAllFromServerAsksTheServerEvenWithAWarmCacheAndLeavesTheCacheAlone()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(1, "Cached from an earlier session")]);
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(2, "Beta"), NamedEntity(1, "Alpha") });

        var entities = await _service.GetAllFromServerAsync();

        Assert.Equal(new[] { "Alpha", "Beta" },
            entities.Select(e => e.EntitiesProperties.First(p => p.Type == "name").Value));
        Assert.Equal("GET", _backend.LastRequest.Method);
        Assert.Equal("/Entities", _backend.LastRequest.Path);
        Assert.Contains("propertyLoad", _backend.LastRequest.Query);
        Assert.Equal("Cached from an earlier session",
            _cache.Get<List<Entity>>("All")!.Single().EntitiesProperties.Single().Value);
    }

    [Fact]
    public async Task TestGetAllFromServerThrowsWhenTheServerRefuses()
    {
        var refusing = new StubRestBackend { ThrowsOnErrorResponses = true };
        refusing.OnStatus(Method.Get, "/Entities", HttpStatusCode.Forbidden);
        var service = ServiceRegistration.GetServiceProvider(s =>
            {
                s.AddSingleton<IRestService>(refusing);
                s.AddSingleton<IMemoryCacheService>(new FakeMemoryCache());
                s.AddSingleton(_authentication);
            })
            .GetRequiredService<IEntitiesService>();

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(() => service.GetAllFromServerAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
    }

    [Fact]
    public void TestClearCacheDropsEveryCachedEntityList()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(1, "Alpha")]);
        _cache.Set<List<Entity>>("Server", [NamedEntity(1, "Alpha")]);
        _cache.Set("EntitiesConfiguration", Configuration());

        _service.ClearCache();

        Assert.Null(_cache.Get<List<Entity>>("All"));
        Assert.Null(_cache.Get<List<Entity>>("Server"));
        Assert.Contains("List`1:*", _cache.Removals);
        // Known limitation: only the entity lists are dropped — a stale configuration survives.
        Assert.NotNull(_cache.Get<EntitiesConfiguration>("EntitiesConfiguration"));
    }

    // ---------------------------------------------------------------- GetEntitiesConfigurationAsync

    [Fact]
    public async Task TestGetEntitiesConfigurationAsyncFetchesAndCachesTheConfiguration()
    {
        _backend.OnGet("/Entities/Configuration", Configuration());

        var configuration = await _service.GetEntitiesConfigurationAsync();

        Assert.Equal("1.2", configuration.Version);
        Assert.True(configuration.Definitions.ContainsKey("Server"));
        Assert.Equal("new-server", configuration.Definitions["Server"].Properties["name"].DefaultValue);
        Assert.Equal("GET /Entities/Configuration", _backend.LastRequest.ToString());
        Assert.NotNull(_cache.Get<EntitiesConfiguration>("EntitiesConfiguration"));
    }

    [Fact]
    public async Task TestGetEntitiesConfigurationAsyncServesTheCacheWithoutCallingTheServer()
    {
        _cache.Set("EntitiesConfiguration", Configuration());

        var configuration = await _service.GetEntitiesConfigurationAsync();

        Assert.Equal("1.2", configuration.Version);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestGetEntitiesConfigurationAsyncThrowsWhenTheServerHasNothing()
    {
        _backend.OnStatus(Method.Get, "/Entities/Configuration", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetEntitiesConfigurationAsync());
    }

    [Fact]
    public async Task TestGetEntitiesConfigurationAsyncWrapsAServerError()
    {
        _backend.OnStatus(Method.Get, "/Entities/Configuration", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetEntitiesConfigurationAsync());
    }

    [Fact]
    public async Task TestGetEntitiesConfigurationAsyncWrapsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Entities/Configuration");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetEntitiesConfigurationAsync());
    }

    [Fact]
    public void TestGetEntitiesConfigurationRunsTheAsyncCallSynchronously()
    {
        _backend.OnGet("/Entities/Configuration", Configuration());

        var configuration = _service.GetEntitiesConfiguration();

        Assert.Equal("1.2", configuration.Version);
        Assert.True(_backend.Sent(Method.Get, "/Entities/Configuration"));
    }

    // ---------------------------------------------------------------- GetAllAsync

    [Fact]
    public async Task TestGetAllAsyncFetchesCachesAndSortsByName()
    {
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Beta"), NamedEntity(2, "Alpha") });

        var entities = await _service.GetAllAsync();

        Assert.Equal(2, entities.Count);
        Assert.Equal(2, entities[0].Id);
        Assert.Equal("Alpha", entities[0].EntitiesProperties.First().Value);
        Assert.Equal("Beta", entities[1].EntitiesProperties.First().Value);
        Assert.Equal("/Entities", _backend.LastRequest.Path);
        Assert.Contains("propertyLoad", _backend.LastRequest.Query);
        Assert.NotNull(_cache.Get<List<Entity>>("All"));
    }

    [Fact]
    public async Task TestGetAllAsyncFiltersByDefinitionAndOmitsThePropertyLoadFlag()
    {
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(3, "Gamma") });

        var entities = await _service.GetAllAsync("Server", false);

        Assert.Single(entities);
        Assert.Equal("?entityDefinition=Server", _backend.LastRequest.Query);
        // The definition-scoped answer is cached under the definition name, not under "All".
        Assert.NotNull(_cache.Get<List<Entity>>("Server"));
        Assert.Null(_cache.Get<List<Entity>>("All"));
    }

    [Fact]
    public async Task TestGetAllAsyncServesTheFullCacheWithoutCallingTheServer()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(1, "Beta"), NamedEntity(2, "Alpha")]);

        var entities = await _service.GetAllAsync();

        Assert.Equal(2, entities.Count);
        Assert.Equal(2, entities[0].Id);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestGetAllAsyncServesTheDefinitionCacheWithoutCallingTheServer()
    {
        _cache.Set<List<Entity>>("Server", [NamedEntity(4, "Delta")]);

        var entities = await _service.GetAllAsync("Server");

        Assert.Equal(4, Assert.Single(entities).Id);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestGetAllAsyncThrowsWhenTheServerHasNothing()
    {
        _backend.OnStatus(Method.Get, "/Entities", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetAllAsync());
    }

    [Fact]
    public async Task TestGetAllAsyncWrapsAServerError()
    {
        _backend.OnStatus(Method.Get, "/Entities", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetAllAsync("Server"));
    }

    [Fact]
    public void TestGetAllRunsTheAsyncCallSynchronously()
    {
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Beta"), NamedEntity(2, "Alpha") });

        var entities = _service.GetAll();

        Assert.Equal(2, entities.Count);
        Assert.Equal(2, entities[0].Id);
        Assert.True(_backend.Sent(Method.Get, "/Entities"));
    }

    // ---------------------------------------------------------------- GetEntity

    [Fact]
    public void TestGetEntityThrowsWhenTheFullListWasNeverLoaded()
    {
        // Known limitation, still open: GetEntity consults GetCachedEntities("All") before anything
        // else, and that helper throws when the "All" key is absent. So a caller that has not called
        // GetAll first can never reach the HTTP request at all. What the fix changed is the type —
        // a typed NullObjectException naming the missing cache instead of a bare Exception.
        _backend.OnGet("/Entities/5", NamedEntity(5, "Epsilon"));

        var exception = Assert.Throws<NullObjectException>(() => _service.GetEntity(5));

        Assert.Equal("entities cache All", exception.ObjectName);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public void TestGetEntityServesTheCachedEntityWithoutCallingTheServer()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);

        var entity = _service.GetEntity(5);

        Assert.Equal(5, entity.Id);
        Assert.Equal("Epsilon", entity.EntitiesProperties.First().Value);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public void TestGetEntityFetchesAndAddsItToTheCache()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnGet("/Entities/5", NamedEntity(5, "Epsilon"));

        var entity = _service.GetEntity(5);

        Assert.Equal(5, entity.Id);
        Assert.Equal("Server", entity.DefinitionName);
        Assert.Equal("/Entities/5", _backend.LastRequest.Path);
        Assert.Contains("propertyLoad", _backend.LastRequest.Query);
        Assert.Equal(5, Assert.Single(_cache.Get<List<Entity>>("All")!).Id);
    }

    [Fact]
    public void TestGetEntityOmitsThePropertyLoadFlagWhenPropertiesAreNotWanted()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnGet("/Entities/6", NamedEntity(6, "Zeta"));

        _service.GetEntity(6, false);

        Assert.Equal("", _backend.LastRequest.Query);
    }

    [Fact]
    public void TestGetEntityThrowsWhenTheServerHasNothing()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnStatus(Method.Get, "/Entities/7", HttpStatusCode.NotFound);

        Assert.Throws<RestComunicationException>(() => _service.GetEntity(7));
    }

    [Fact]
    public void TestGetEntityWrapsAServerError()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnStatus(Method.Get, "/Entities/7", HttpStatusCode.InternalServerError);

        Assert.Throws<RestComunicationException>(() => _service.GetEntity(7));
    }

    // ---------------------------------------------------------------- GetByIdFromServerAsync (T572)

    private IEntitiesService ProductionLikeService(StubRestBackend backend, FakeMemoryCache cache) =>
        ServiceRegistration.GetServiceProvider(s =>
            {
                s.AddSingleton<IRestService>(backend);
                s.AddSingleton<IMemoryCacheService>(cache);
                s.AddSingleton(_authentication);
            })
            .GetRequiredService<IEntitiesService>();

    [Fact]
    public async Task TestGetByIdFromServerReadsOneEntityAndLeavesTheCacheAlone()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Cached from an earlier session")]);
        _backend.OnGet("/Entities/5", NamedEntity(5, "Epsilon"));

        var entity = await _service.GetByIdFromServerAsync(5);

        Assert.Equal("Epsilon", entity!.EntitiesProperties.Single(p => p.Type == "name").Value);
        Assert.Equal("GET /Entities/5", Assert.Single(_backend.Requests).ToString()); // never the whole map
        Assert.Equal("Cached from an earlier session",
            Assert.Single(_cache.Get<List<Entity>>("All")!).EntitiesProperties.Single().Value);
        Assert.Empty(_cache.Removals);
    }

    [Fact]
    public async Task TestGetByIdFromServerCreatesNoListCache()
    {
        _backend.OnGet("/Entities/5", NamedEntity(5, "Epsilon"));

        await _service.GetByIdFromServerAsync(5);

        Assert.False(_cache.HasCache<List<Entity>>("All"));
        Assert.False(_cache.HasCache<List<Entity>>("Server"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the production client raises every non-2xx; the 404 must still read as "no such entity"
    public async Task TestGetByIdFromServerAnswersNullForAMissingEntity(bool throwsOnErrorResponses)
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, "/Entities/7", HttpStatusCode.NotFound);

        Assert.Null(await ProductionLikeService(backend, new FakeMemoryCache()).GetByIdFromServerAsync(7));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TestGetByIdFromServerThrowsWithTheStatusWhenRefused(HttpStatusCode status)
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        backend.OnStatus(Method.Get, "/Entities/7", status);

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(
            () => ProductionLikeService(backend, new FakeMemoryCache()).GetByIdFromServerAsync(7));

        Assert.Equal(status, (thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestGetByIdFromServerDiscardsTheTokenOn401()
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        backend.OnStatus(Method.Get, "/Entities/7", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(
            () => ProductionLikeService(backend, new FakeMemoryCache()).GetByIdFromServerAsync(7));

        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestGetByIdFromServerWrapsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Entities/7");

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetByIdFromServerAsync(7));

        Assert.Null((thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
    }

    // ---------------------------------------------------------------- GetByDefinitionFromServerAsync (T572)

    [Fact]
    public async Task TestGetByDefinitionFromServerAsksForThatDefinitionAndLeavesTheCacheAlone()
    {
        _cache.Set<List<Entity>>("Server", [NamedEntity(5, "Cached from an earlier session")]);
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(5, "Epsilon") });

        var entities = await _service.GetByDefinitionFromServerAsync("Server");

        Assert.Equal("Epsilon", Assert.Single(entities!).EntitiesProperties.Single(p => p.Type == "name").Value);
        var sent = Assert.Single(_backend.Requests); // one request, never the whole map
        Assert.Equal("/Entities", sent.Path);
        Assert.Contains("entityDefinition=Server", sent.Query);
        Assert.Contains("propertyLoad", sent.Query);
        Assert.Equal("Cached from an earlier session",
            Assert.Single(_cache.Get<List<Entity>>("Server")!).EntitiesProperties.Single().Value);
        Assert.False(_cache.HasCache<List<Entity>>("All"));
        Assert.Empty(_cache.Removals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the production client raises every non-2xx; the 404 must still read as "no such definition"
    public async Task TestGetByDefinitionFromServerAnswersNullForAnUnknownDefinition(bool throwsOnErrorResponses)
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, "/Entities", HttpStatusCode.NotFound);

        Assert.Null(await ProductionLikeService(backend, new FakeMemoryCache()).GetByDefinitionFromServerAsync("server"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TestGetByDefinitionFromServerThrowsWithTheStatusWhenRefused(HttpStatusCode status)
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        backend.OnStatus(Method.Get, "/Entities", status);

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(
            () => ProductionLikeService(backend, new FakeMemoryCache()).GetByDefinitionFromServerAsync("Server"));

        Assert.Equal(status, (thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestGetByDefinitionFromServerDiscardsTheTokenOn401()
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        backend.OnStatus(Method.Get, "/Entities", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(
            () => ProductionLikeService(backend, new FakeMemoryCache()).GetByDefinitionFromServerAsync("Server"));

        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Fact]
    public async Task TestGetByDefinitionFromServerWrapsATransportFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Entities");

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetByDefinitionFromServerAsync("Server"));

        Assert.Null((thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
    }

    [Fact]
    public async Task TestGetByDefinitionFromServerThrowsOnAnUnreadableBody()
    {
        _backend.OnContent(Method.Get, "/Entities", "<html>sign in</html>", "text/html");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetByDefinitionFromServerAsync("Server"));
    }

    // ---------------------------------------------------------------- shared list requests (T572)

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static string NameOf(Entity e) => e.EntitiesProperties.First(p => p.Type == "name").Value;

    [Fact]
    public async Task TestConcurrentCacheMissesShareOneRequest()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(2, "Beta"), NamedEntity(1, "Alpha") })
            .HoldUntil(Method.Get, "/Entities", release.Task);

        var callers = Enumerable.Range(0, 6).Select(_ => _service.GetAllAsync()).ToList();
        Assert.True(await _backend.RequestsArrivedAsync(1, Patience));
        release.SetResult();
        var answers = await Task.WhenAll(callers);

        Assert.Single(_backend.Requests); // six screens opening at once: one download, not six
        Assert.All(answers, a => Assert.Equal(new[] { "Alpha", "Beta" }, a.Select(NameOf)));
        Assert.Equal(6, answers.Distinct().Count()); // each caller its own list
        Assert.Equal(2, _cache.Get<List<Entity>>("All")!.Count);
    }

    [Fact]
    public async Task TestAFailedCacheFillIsNotServedToTheNextCaller()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnStatus(Method.Get, "/Entities", HttpStatusCode.InternalServerError)
            .HoldUntil(Method.Get, "/Entities", release.Task);

        var callers = Enumerable.Range(0, 3).Select(_ => _service.GetAllAsync()).ToList();
        Assert.True(await _backend.RequestsArrivedAsync(1, Patience));
        release.SetResult();
        foreach (var caller in callers) await Assert.ThrowsAsync<RestComunicationException>(() => caller);
        Assert.Single(_backend.Requests);

        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Alpha") });
        var later = await _service.GetAllAsync();

        Assert.Equal(1, Assert.Single(later).Id);
        Assert.Equal(2, _backend.Requests.Count);
    }

    [Fact]
    public async Task TestConcurrentFreshReadsShareOneRequestSentAfterTheirCalls()
    {
        // One read in flight (the map before a change); every caller arriving meanwhile shares one request sent after it,
        // so none is answered with the map as it was before its call, and only one download runs at a time.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Before") })
            .HoldUntil(Method.Get, "/Entities", release.Task);
        var first = _service.GetAllFromServerAsync();
        Assert.True(await _backend.RequestsArrivedAsync(1, Patience));

        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "After") });
        var later = Enumerable.Range(0, 6).Select(_ => _service.GetAllFromServerAsync()).ToList();
        await Task.Delay(50);
        Assert.Single(_backend.Requests); // nothing more goes out while the first is in flight
        release.SetResult();

        Assert.Equal("Before", NameOf(Assert.Single(await first)));
        Assert.All(await Task.WhenAll(later), a => Assert.Equal("After", NameOf(Assert.Single(a))));
        Assert.Equal(2, _backend.Requests.Count); // seven callers, two downloads, never at once
        Assert.Equal(1, _backend.MaxInFlight);
        Assert.False(_cache.HasCache<List<Entity>>("All"));
    }

    [Fact]
    public async Task TestAFreshReadAfterTheAnswerAsksTheServerAgain()
    {
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Alpha") });

        await _service.GetAllFromServerAsync();
        await _service.GetAllFromServerAsync();

        Assert.Equal(2, _backend.Requests.Count);
    }

    [Fact]
    public async Task TestAFailedFreshReadIsNotServedToTheNextCaller()
    {
        var refusing = new StubRestBackend { ThrowsOnErrorResponses = true };
        refusing.OnStatus(Method.Get, "/Entities", HttpStatusCode.ServiceUnavailable);
        var service = ProductionLikeService(refusing, new FakeMemoryCache());

        await Assert.ThrowsAsync<RestComunicationException>(() => service.GetAllFromServerAsync());
        refusing.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Alpha") });

        Assert.Equal(1, Assert.Single(await service.GetAllFromServerAsync()).Id);
        Assert.Equal(2, refusing.Requests.Count);
    }

    [Fact]
    public async Task TestFreshReadsOfDifferentAgentsAreNeverShared()
    {
        // The server logs every request with the agent it was made for (T358): one agent never reads through another's.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnGet("/Entities", new List<Entity> { NamedEntity(1, "Alpha") })
            .HoldUntil(Method.Get, "/Entities", release.Task);

        Task<List<Entity>> forA, forB;
        using (AgentCallContext.Begin(new string('a', 22))) forA = _service.GetAllFromServerAsync();
        using (AgentCallContext.Begin(new string('b', 22))) forB = _service.GetAllFromServerAsync();
        Assert.True(await _backend.RequestsArrivedAsync(2, Patience)); // B's request went out while A's was held
        release.SetResult();
        await Task.WhenAll(forA, forB);

        Assert.Equal(2, _backend.Requests.Count);
    }

    // ---------------------------------------------------------------- GetMandatoryPropertiesAsync

    [Fact]
    public async Task TestGetMandatoryPropertiesAsyncKeepsOnlyTheNonNullableProperties()
    {
        _cache.Set("EntitiesConfiguration", Configuration());

        var properties = await _service.GetMandatoryPropertiesAsync("Server");

        var property = Assert.Single(properties);
        Assert.Equal("name", property.Type);
        Assert.Equal("new-server", property.Value);
        Assert.Equal("name-", property.Name);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestGetMandatoryPropertiesAsyncLoadsTheConfigurationWhenItIsNotCached()
    {
        _backend.OnGet("/Entities/Configuration", Configuration());

        var properties = await _service.GetMandatoryPropertiesAsync("Server");

        Assert.Single(properties);
        Assert.True(_backend.Sent(Method.Get, "/Entities/Configuration"));
    }

    [Fact]
    public async Task TestGetMandatoryPropertiesAsyncThrowsForAnUnknownDefinition()
    {
        _cache.Set("EntitiesConfiguration", Configuration());

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _service.GetMandatoryPropertiesAsync("Router"));
    }

    // ---------------------------------------------------------------- CreateEntity

    [Fact]
    public void TestCreateEntityPostsTheDtoAndCachesTheAnswer()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnPost("/Entities", NamedEntity(9, "Theta"));

        var created = _service.CreateEntity(NamedDto(0, "Theta"));

        Assert.NotNull(created);
        Assert.Equal(9, created.Id);
        Assert.Equal("/Entities", _backend.LastRequest.Path);
        Assert.Equal("POST", _backend.LastRequest.Method);
        Assert.Contains("Theta", _backend.LastRequest.Body);
        Assert.Equal(9, Assert.Single(_cache.Get<List<Entity>>("All")!).Id);
    }

    [Fact]
    public void TestCreateEntityThrowsWhenTheServerHasNothing()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnStatus(Method.Post, "/Entities", HttpStatusCode.NotFound);

        Assert.Throws<RestComunicationException>(() => _service.CreateEntity(NamedDto(0, "Theta")));
    }

    [Fact]
    public void TestCreateEntityWrapsAServerError()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnStatus(Method.Post, "/Entities", HttpStatusCode.InternalServerError);

        Assert.Throws<RestComunicationException>(() => _service.CreateEntity(NamedDto(0, "Theta")));
    }

    // ---------------------------------------------------------------- SaveEntityAsync

    [Fact]
    public async Task TestSaveEntityAsyncPutsToTheEntityUrlAndReturnsTheSavedEntity()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon renamed"));

        var saved = await _service.SaveEntityAsync(NamedDto(5, "Epsilon renamed"));

        Assert.NotNull(saved);
        Assert.Equal("Epsilon renamed", saved.EntitiesProperties.First().Value);
        Assert.Equal("PUT", _backend.LastRequest.Method);
        Assert.Equal("/Entities/5", _backend.LastRequest.Path);
        Assert.Contains("Epsilon renamed", _backend.LastRequest.Body);
    }

    [Fact]
    public async Task TestSaveEntityAsyncReplacesTheCachedEntityWithTheSavedOneInPlace()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(4, "Delta"), NamedEntity(5, "Epsilon"), NamedEntity(6, "Zeta")]);
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon renamed"));

        await _service.SaveEntityAsync(NamedDto(5, "Epsilon renamed"));

        var cached = _cache.Get<List<Entity>>("All")!;
        Assert.Equal([4, 5, 6], cached.Select(e => e.Id));
        Assert.Equal("Epsilon renamed", cached.Single(e => e.Id == 5).EntitiesProperties.First().Value);
    }

    [Fact]
    public async Task TestSaveEntityAsyncKeepsTheSavedEntityInTheListsAGetAllReads()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon renamed"));

        await _service.SaveEntityAsync(NamedDto(5, "Epsilon renamed"));
        var all = await _service.GetAllAsync();

        Assert.Equal("Epsilon renamed", Assert.Single(all).EntitiesProperties.First().Value);
    }

    [Fact]
    public async Task TestSaveEntityAsyncAddsTheSavedEntityWhenTheCachedListDoesNotHoldIt()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(4, "Delta")]);
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon"));

        await _service.SaveEntityAsync(NamedDto(5, "Epsilon"));

        Assert.Equal([4, 5], _cache.Get<List<Entity>>("All")!.Select(e => e.Id));
    }

    [Fact]
    public async Task TestSaveEntityAsyncAlsoUpdatesTheListCachedForItsDefinition()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _cache.Set<List<Entity>>("Server", [NamedEntity(5, "Epsilon")]);
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon renamed"));

        await _service.SaveEntityAsync(NamedDto(5, "Epsilon renamed"));

        var byDefinition = _cache.Get<List<Entity>>("Server")!;
        Assert.Equal("Epsilon renamed", Assert.Single(byDefinition).EntitiesProperties.First().Value);
    }

    [Fact]
    public async Task TestSaveEntityAsyncSucceedsWhenNoListHasBeenCachedYet()
    {
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon"));

        var saved = await _service.SaveEntityAsync(NamedDto(5, "Epsilon"));

        Assert.Equal(5, saved!.Id);
        Assert.False(_cache.HasCache<List<Entity>>("All"));
    }

    [Fact]
    public async Task TestSaveEntityAsyncThrowsWhenTheServerHasNothing()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnStatus(Method.Put, "/Entities/5", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.SaveEntityAsync(NamedDto(5, "Epsilon")));
    }

    [Fact]
    public async Task TestSaveEntityAsyncWrapsAServerError()
    {
        _cache.Set<List<Entity>>("All", []);
        _backend.OnStatus(Method.Put, "/Entities/5", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(
            () => _service.SaveEntityAsync(NamedDto(5, "Epsilon")));
    }

    [Fact]
    public void TestSaveEntityRunsTheAsyncCallSynchronously()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon renamed"));

#pragma warning disable CS0618 // the synchronous overload is obsolete but still shipped
        var saved = _service.SaveEntity(NamedDto(5, "Epsilon renamed"));
#pragma warning restore CS0618

        Assert.NotNull(saved);
        Assert.Equal(5, saved.Id);
        Assert.True(_backend.Sent(Method.Put, "/Entities/5"));
    }

    // ---------------------------------------------------------------- T569: the server's configuration changed

    [Fact]
    public async Task TestSaveEntityAsyncSendsTheDeclaredConfigurationVersion()
    {
        _backend.OnPut("/Entities/5", NamedEntity(5, "Epsilon"));
        var dto = NamedDto(5, "Epsilon");
        dto.ConfigurationVersion = "1.2";

        await _service.SaveEntityAsync(dto);

        Assert.Contains("\"configurationVersion\":\"1.2\"", _backend.LastRequest.Body.Replace(" ", ""),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The production client throws on a non-2xx: the 409 the server answers a body built from another configuration is
    /// told apart from any other failure, the cached (stale) configuration is dropped, and the next read fetches the
    /// server's. The cached entity lists are left alone: nothing was written.
    /// </summary>
    [Fact]
    public async Task TestASaveRefusedForAnotherConfigurationDropsTheCachedConfigurationAndSaysSo()
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        var cache = new FakeMemoryCache();
        var service = ProductionLikeService(backend, cache);
        cache.Set("EntitiesConfiguration", Configuration());
        cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        backend.OnStatus(Method.Put, "/Entities/5", HttpStatusCode.Conflict);

        await Assert.ThrowsAsync<EntitiesConfigurationChangedException>(() => service.SaveEntityAsync(NamedDto(5, "Renamed")));

        Assert.Null(cache.Get<EntitiesConfiguration>("EntitiesConfiguration"));
        Assert.Equal("Epsilon", Assert.Single(cache.Get<List<Entity>>("All")!).EntitiesProperties.First().Value);

        var newer = Configuration();
        newer.Version = "1.3";
        backend.OnGet("/Entities/Configuration", newer);
        Assert.Equal("1.3", (await service.GetEntitiesConfigurationAsync()).Version);
    }

    [Fact]
    public async Task TestACreateRefusedForAnotherConfigurationDropsTheCachedConfigurationToo()
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        var cache = new FakeMemoryCache();
        var service = ProductionLikeService(backend, cache);
        cache.Set("EntitiesConfiguration", Configuration());
        cache.Set<List<Entity>>("All", []);
        backend.OnStatus(Method.Post, "/Entities", HttpStatusCode.Conflict);

        await Assert.ThrowsAsync<EntitiesConfigurationChangedException>(() => service.CreateEntityAsync(NamedDto(0, "Theta")));
        Assert.Null(cache.Get<EntitiesConfiguration>("EntitiesConfiguration"));

        cache.Set("EntitiesConfiguration", Configuration());
        Assert.Throws<EntitiesConfigurationChangedException>(() => service.CreateEntity(NamedDto(0, "Theta")));
        Assert.Null(cache.Get<EntitiesConfiguration>("EntitiesConfiguration"));
    }

    /// <summary>Any other refusal keeps the configuration and is the communication error it always was.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TestAnotherRefusedSaveKeepsTheCachedConfiguration(HttpStatusCode status)
    {
        var backend = new StubRestBackend { ThrowsOnErrorResponses = true };
        var cache = new FakeMemoryCache();
        var service = ProductionLikeService(backend, cache);
        cache.Set("EntitiesConfiguration", Configuration());
        backend.OnStatus(Method.Put, "/Entities/5", status);

        await Assert.ThrowsAsync<RestComunicationException>(() => service.SaveEntityAsync(NamedDto(5, "Renamed")));

        Assert.NotNull(cache.Get<EntitiesConfiguration>("EntitiesConfiguration"));
    }

    // ---------------------------------------------------------------- Delete

    [Fact]
    public void TestDeleteRemovesTheEntityFromTheServerAndTheCache()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon"), NamedEntity(6, "Zeta")]);
        _backend.OnDelete("/Entities/5", "");

        _service.Delete(5);

        Assert.True(_backend.Sent(Method.Delete, "/Entities/5"));
        Assert.Equal(6, Assert.Single(_cache.Get<List<Entity>>("All")!).Id);
    }

    [Fact]
    public void TestDeleteWrapsAServerError()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _backend.OnStatus(Method.Delete, "/Entities/5", HttpStatusCode.InternalServerError);

        Assert.Throws<RestComunicationException>(() => _service.Delete(5));
    }

    [Fact]
    public void TestDeleteWrapsATransportFailure()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _backend.OnTransportFailure(Method.Delete, "/Entities/5");

        Assert.Throws<RestComunicationException>(() => _service.Delete(5));
    }

    // ---------------------------------------------------------------- CreateEntityAsync / DeleteAsync (T506, T508)

    private IEntitiesService RefusingService(Method method, string path, HttpStatusCode status, FakeMemoryCache cache)
    {
        var refusing = new StubRestBackend { ThrowsOnErrorResponses = true };
        refusing.OnStatus(method, path, status);
        return ServiceRegistration.GetServiceProvider(s =>
            {
                s.AddSingleton<IRestService>(refusing);
                s.AddSingleton<IMemoryCacheService>(cache);
                s.AddSingleton(_authentication);
            })
            .GetRequiredService<IEntitiesService>();
    }

    [Fact]
    public async Task TestCreateEntityAsyncReturnsTheServersEntityWithNoListCached()
    {
        // The synchronous CreateEntity throws here after the POST landed, because "All" was never loaded.
        _backend.OnPost("/Entities", NamedEntity(9, "Theta"));

        var created = await _service.CreateEntityAsync(NamedDto(0, "Theta"));

        Assert.Equal(9, created!.Id);
        Assert.Equal(("POST", "/Entities"), (_backend.LastRequest.Method, _backend.LastRequest.Path));
        Assert.Contains("Theta", _backend.LastRequest.Body);
        Assert.Null(_cache.Get<List<Entity>>("All"));      // a list never loaded stays unloaded
        Assert.Null(_cache.Get<List<Entity>>("Server"));
    }

    [Fact]
    public async Task TestCreateEntityAsyncAddsTheEntityToEveryListAlreadyCached()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(1, "Alpha")]);
        _cache.Set<List<Entity>>("Server", [NamedEntity(1, "Alpha")]);
        _backend.OnPost("/Entities", NamedEntity(9, "Theta"));

        await _service.CreateEntityAsync(NamedDto(0, "Theta"));

        Assert.Equal(new[] { 1, 9 }, _cache.Get<List<Entity>>("All")!.Select(e => e.Id));
        Assert.Equal(new[] { 1, 9 }, _cache.Get<List<Entity>>("Server")!.Select(e => e.Id));
    }

    [Fact]
    public async Task TestCreateEntityAsyncRefusedThrowsWithTheStatusAndCachesNothing()
    {
        var cache = new FakeMemoryCache();
        cache.Set<List<Entity>>("All", [NamedEntity(1, "Alpha")]);
        var service = RefusingService(Method.Post, "/Entities", HttpStatusCode.Forbidden, cache);

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(() => service.CreateEntityAsync(NamedDto(0, "Theta")));

        Assert.Equal(HttpStatusCode.Forbidden, (thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
        Assert.Equal(1, Assert.Single(cache.Get<List<Entity>>("All")!).Id);
    }

    [Fact]
    public async Task TestDeleteAsyncSendsTheDeleteAndDropsEveryCachedList()
    {
        // The server's fk_parent cascade deletes the descendants too, so no cached list can be patched to match.
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon"), NamedEntity(6, "Zeta")]);
        _cache.Set<List<Entity>>("Server", [NamedEntity(5, "Epsilon")]);
        _backend.OnDelete("/Entities/5", "");

        await _service.DeleteAsync(5);

        Assert.True(_backend.Sent(Method.Delete, "/Entities/5"));
        Assert.Null(_cache.Get<List<Entity>>("All"));
        Assert.Null(_cache.Get<List<Entity>>("Server"));
    }

    [Fact]
    public async Task TestDeleteAsyncRefusedThrowsWithTheStatusAndKeepsTheCache()
    {
        var cache = new FakeMemoryCache();
        cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        var service = RefusingService(Method.Delete, "/Entities/5", HttpStatusCode.Forbidden, cache);

        var thrown = await Assert.ThrowsAsync<RestComunicationException>(() => service.DeleteAsync(5));

        Assert.Equal(HttpStatusCode.Forbidden, (thrown.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
        Assert.Equal(5, Assert.Single(cache.Get<List<Entity>>("All")!).Id);
    }

    [Fact]
    public async Task TestCreateEntityAsyncWrapsATimeOut()
    {
        _backend.OnTransportFailure(Method.Post, "/Entities", new TaskCanceledException("The request timed out."));

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.CreateEntityAsync(NamedDto(0, "Theta")));
    }

    [Fact]
    public async Task TestDeleteAsyncWrapsATimeOutAndDropsTheCachedListsAsTheDeleteMayHaveLanded()
    {
        _cache.Set<List<Entity>>("All", [NamedEntity(5, "Epsilon")]);
        _backend.OnTransportFailure(Method.Delete, "/Entities/5", new TaskCanceledException("The request timed out."));

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.DeleteAsync(5));

        Assert.Null(_cache.Get<List<Entity>>("All"));
    }
}
