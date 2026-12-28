using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Http;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.Entities;
using Model.Exceptions;
using RestSharp;
using Tools.Helpers;
using Exception = System.Exception;

namespace ClientServices.Services;

public class EntitiesRestService(
    IRestService restService,
    IAuthenticationService authenticationService,
    IMemoryCacheService memoryCacheService)
    : RestServiceBase(restService), IEntitiesService
{
    private IMemoryCacheService _memoryCacheService = memoryCacheService;

    /// <summary>
    /// One list request per key at a time (T572): the whole entity map is hundreds of megabytes, and concurrent agent tool
    /// calls each downloading it took the desktop to 14 GB. The key carries the agent context, so the server's per-agent
    /// attribution of every request (T358) stays true: only callers of the same agent, or the screens, share a request.
    /// </summary>
    private readonly RequestCoalescer<ListKey, List<Entity>> _cacheFills = new(CoalescingMode.ShareInFlight);

    /// <summary><see cref="GetAllFromServerAsync"/> is promised fresh: a caller never takes a request sent before it.</summary>
    private readonly RequestCoalescer<ListKey, List<Entity>> _freshReads = new(CoalescingMode.ShareNext);

    private readonly record struct ListKey(string? DefinitionName, bool LoadProperties, string? AgentId, string? AgentName)
    {
        public static ListKey Of(string? definitionName, bool loadProperties) => new(definitionName, loadProperties,
            AgentCallContext.Current, AgentCallContext.CurrentDeclaredName);
    }

    private static List<Entity> ByName(IEnumerable<Entity> entities) =>
        entities.OrderBy(e => e.EntitiesProperties?.FirstOrDefault(p => p.Type == "name")?.Value).ToList();

    /*private List<Entity> _cachedEntities = new ();
    private bool _fullCache = false;*/

    public void ClearCache()
    {
        _memoryCacheService.Remove<List<Entity>>("*");
        /*
        _cachedEntities.Clear();
        _fullCache = false;
        */
    }
    
    private const string ConfigurationCacheKey = "EntitiesConfiguration";

    /// <summary>
    /// T569: a 409 to an entity write is the server's <c>entity_configuration_changed</c> — the body declared a configuration
    /// version that is no longer the server's (the only 409 <c>POST</c>/<c>PUT /Entities</c> answer). The cached
    /// configuration is that stale one, so it is dropped: the next <see cref="GetEntitiesConfigurationAsync"/> reads the
    /// server's. Nothing was written.
    /// </summary>
    private EntitiesConfigurationChangedException ConfigurationChanged(HttpRequestException ex, string operation)
    {
        _memoryCacheService.Remove<EntitiesConfiguration>(ConfigurationCacheKey);
        Logger.Warning("{Operation} was refused: the server's entity configuration changed; the cached one was dropped",
            operation);
        return new EntitiesConfigurationChangedException(
            "The server's entity configuration changed since this entity was loaded. Nothing was saved.", ex);
    }

    public EntitiesConfiguration GetEntitiesConfiguration()
    {
        return GetEntitiesConfigurationAsync().GetAwaiter().GetResult();
    }
    
    public async Task<EntitiesConfiguration> GetEntitiesConfigurationAsync()
    {
        var cached = _memoryCacheService.Get<EntitiesConfiguration>(ConfigurationCacheKey);
        
        if(cached != null) return cached;
        
        using var client = RestService.GetClient();
        
        var request = new RestRequest("/Entities/Configuration");
        
        try
        {
            var response = await client.GetAsync<EntitiesConfiguration>(request);

            if (response == null)
            {
                Logger.Error("Error getting entities configuration ");
                throw new RestComunicationException("Error getting entities configuration");
            }
            
            _memoryCacheService.Set(ConfigurationCacheKey, response);
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error getting entities configuration message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting my entities configuration", ex);
        }
    }

    public async Task<List<Entity>> GetAllAsync(string? definitionName = null, bool loadProperties = true)
    {

        if (definitionName != null)
        {
            if (_memoryCacheService.HasCache<List<Entity>>(definitionName))
            {
                return GetCachedEntities(definitionName);
            }
        }
        else
        {
            if (_memoryCacheService.HasCache<List<Entity>>("All"))
            {
                return GetCachedEntities(definitionName);
            }
        }

        // Else load the cache: concurrent misses share one request, which fills the cache once (T572).
        var loaded = await _cacheFills.RunAsync(ListKey.Of(definitionName, loadProperties),
            () => FillCacheAsync(definitionName, loadProperties));
        return ByName(loaded);
    }

    private async Task<List<Entity>> FillCacheAsync(string? definitionName, bool loadProperties)
    {
        using var client = RestService.GetClient();

        var request = new RestRequest("/Entities");

        if (definitionName != null)
        {
            request.AddParameter("entityDefinition", definitionName);
        }
        if (loadProperties == true)
        {
            request.AddParameter("propertyLoad", loadProperties);
        }

        try
        {
            var response = await client.GetAsync<List<Entity>>(request);

            if (response == null)
            {
                Logger.Error("Error getting entities ");
                throw new RestComunicationException("Error getting entities");
            }

            _memoryCacheService.Set<List<Entity>>(definitionName ?? "All", response);
            return response;
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error getting entities message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting entities", ex);
        }
    }

    public async Task<List<Entity>> GetAllFromServerAsync(bool loadProperties = true)
    {
        // A list of its own per caller; the entities in it may be shared with a concurrent caller (T572).
        var read = await _freshReads.RunAsync(ListKey.Of(null, loadProperties), () => ReadAllFromServerAsync(loadProperties));
        return ByName(read);
    }

    private async Task<List<Entity>> ReadAllFromServerAsync(bool loadProperties)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Entities");
        if (loadProperties) request.AddParameter("propertyLoad", loadProperties);

        try
        {
            var response = await client.GetAsync<List<Entity>>(request);
            if (response == null)
            {
                Logger.Error("Error getting entities from the server");
                throw new RestComunicationException("Error getting entities");
            }

            if (loadProperties) DropCachedListsContradictedBy(response);
            return response;
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error getting entities from the server message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting entities", ex);
        }
    }

    /// <summary>
    /// S55 as amended: agent reads answer from the cached "All" list, and an edit re-reads the server before it writes. If
    /// that fresh read finds the cache stale (another user, another process), every cached entity list is dropped, never
    /// overwritten: the next read fills from the server, so the agent told to read again does not get the stale copy back.
    /// </summary>
    private void DropCachedListsContradictedBy(IReadOnlyList<Entity> fresh)
    {
        var cached = _memoryCacheService.Get<List<Entity>>("All");
        if (cached is null || SameMap(cached, fresh)) return;
        Logger.Information("The cached entity list differs from the server's; the cached entity lists were dropped");
        ClearCache();
    }

    private static bool SameMap(IReadOnlyList<Entity> cached, IReadOnlyList<Entity> fresh)
    {
        if (cached.Count != fresh.Count) return false;
        var byId = new Dictionary<int, Entity>(cached.Count);
        foreach (var entity in cached)
            if (!byId.TryAdd(entity.Id, entity)) return false;
        return fresh.All(entity => byId.TryGetValue(entity.Id, out var copy) && SameEntity(copy, entity));
    }

    /// <summary>What any reader of an entity sees: its place, state and every property, in any order.</summary>
    private static bool SameEntity(Entity a, Entity b) =>
        a.Updated == b.Updated && a.Parent == b.Parent && a.Status == b.Status && a.DefinitionName == b.DefinitionName
        && Properties(a).SequenceEqual(Properties(b));

    private static IEnumerable<(int Id, string Type, string Value)> Properties(Entity e) =>
        (e.EntitiesProperties ?? []).Select(p => (p.Id, p.Type, p.Value)).Order();

    public Task<Entity?> GetByIdFromServerAsync(int entityId)
    {
        var id = entityId.ToString(CultureInfo.InvariantCulture);
        return ReadFromServerAsync<Entity>(new RestRequest($"/Entities/{id}"), $"entity {id}");
    }

    /// <summary>
    /// The versioned route of the entity skeleton, never <c>/Entities/Skeleton</c>: a server without the skeleton binds that
    /// one to <c>/Entities/{id}</c> and answers 400, the answer of a refused query, instead of the 404 that means "no such
    /// route" and is the only answer that lets the caller read the whole map (S81 D7).
    /// </summary>
    private const string SkeletonRoute = "/Entities/Skeleton/v1";

    /// <summary>T676: fresh like <see cref="_freshReads"/>, and kept apart per agent for the same reason.</summary>
    private readonly RequestCoalescer<SkeletonKey, EntitySkeletonDto?> _skeletonReads = new(CoalescingMode.ShareNext);

    private readonly record struct SkeletonKey(string Query, string? AgentId, string? AgentName);

    public Task<EntitySkeletonDto?> GetSkeletonFromServerAsync(EntitySkeletonQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var key = new SkeletonKey(query.ToString(), AgentCallContext.Current, AgentCallContext.CurrentDeclaredName);
        return _skeletonReads.RunAsync(key, () =>
        {
            var request = new RestRequest(SkeletonRoute);
            foreach (var (name, value) in query.Parameters()) request.AddQueryParameter(name, value);
            return ReadFromServerAsync<EntitySkeletonDto>(request, "the entity skeleton");
        });
    }

    /// <summary>
    /// One GET with the current session, past the cache: null on a 404, and every other failure — refused, unanswered or
    /// unreadable — thrown with the status it carried.
    /// </summary>
    private async Task<T?> ReadFromServerAsync<T>(RestRequest request, string what) where T : class
    {
        // Error-reporting client: a 404 comes back as a response to read, not as an exception without a body.
        using var client = RestService.GetClient(reportErrorResponses: true);

        RestResponse<T> response;
        try
        {
            response = await client.ExecuteGetAsync<T>(request);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting {What} from the server message: {Message}", what, ex.Message);
            throw new RestComunicationException($"Error getting {what}", ex);
        }

        if (response.StatusCode == HttpStatusCode.NotFound) return null;

        if (response.StatusCode == 0)
        {
            Logger.Error("Getting {What} did not reach the server: {Message}", what, response.ErrorMessage);
            throw new RestComunicationException($"Error getting {what}",
                response.ErrorException ?? new HttpRequestException(response.ErrorMessage));
        }

        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Getting {What} was refused with {Status}", what, (int)response.StatusCode);
            // The status travels as the production client's ThrowOnAnyError would carry it, so callers map it the same way.
            throw new RestComunicationException($"Error getting {what}",
                new HttpRequestException($"Request failed with status code {response.StatusCode}", null, response.StatusCode));
        }

        if (response.Data is null)
        {
            Logger.Error("Getting {What} answered an unreadable body", what);
            throw new RestComunicationException($"Error getting {what}",
                response.ErrorException ?? new InvalidOperationException("The server answered an empty or unreadable body."));
        }

        return response.Data;
    }

    private List<DAL.Entities.Entity> GetCachedEntities(string? definitionName = null)
    {
        List<DAL.Entities.Entity>? result;
        
        if (definitionName != null) result =  _memoryCacheService.Get<List<Entity>>(definitionName);
        else result = _memoryCacheService.Get<List<Entity>>("All");

        if (result == null) throw new NullObjectException($"entities cache {definitionName ?? "All"}");
        
        //result.Sort((e1, e2) => e1.EntitiesProperties.FirstOrDefault(p => p.Type == "name")?.Value.CompareTo(e2.EntitiesProperties.FirstOrDefault(p => p.Type == "name")?.Value) ?? 0);
        
        result = result.OrderBy(e =>  e.EntitiesProperties.FirstOrDefault(p => p.Type == "name")?.Value).ToList();
        
        return result;
    }

    public List<Entity> GetAll(string? definitionName = null, bool loadProperties = true)
    {
        //return GetAllAsync(definitionName).GetAwaiter().GetResult();
        
        return AsyncHelper.RunSync<List<Entity>>(()=> GetAllAsync(definitionName, loadProperties));
    }

    public Entity GetEntity(int entityId, bool loadProperties = true)
    {

        var entity = GetCachedEntities("All").FirstOrDefault(e => e.Id == entityId);
        if (entity != null) return entity;
        
        
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Entities/{entityId}");

        if (loadProperties == true)
        {
            request.AddParameter("propertyLoad", loadProperties);
        }
        
        try
        {
            var response = client.Get<Entity>(request);

            if (response == null)
            {
                Logger.Error("Error getting entity {Id}", entityId);
                throw new RestComunicationException($"Error getting entity {entityId}" );
            }

            var cached = GetCachedEntities("All");
            cached.Add(response);
            _memoryCacheService.Set<List<Entity>>("All", cached);
            
            return response;
            
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error getting entity message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting entity", ex);
        }
    }
    
    public async Task<List<EntitiesPropertyDto>> GetMandatoryPropertiesAsync(string definitionName)
    {
        var configuration = await GetEntitiesConfigurationAsync();
        
        var result = new List<EntitiesPropertyDto>();

        var properties = configuration.Definitions[definitionName].Properties.Where(p => p.Value.Nullable == false)
            .ToList();
        
        foreach (var propertyKV in properties)
        {
           
            var property = new EntitiesPropertyDto()
            {
                Type = propertyKV.Key,
                Value = propertyKV.Value.DefaultValue!,
                Name = propertyKV.Key + "-"
            };
            result.Add(property);
        }

        return result;
    }

    public Entity? CreateEntity(EntityDto entityDto)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest("/Entities");

        request.AddJsonBody(entityDto);

        try
        {
            var response = client.Post<Entity>(request);

            if (response == null)
            {
                Logger.Error("Error creating entity {Name}", entityDto.EntitiesProperties.FirstOrDefault(ep => ep.Type == "name")!.Value);
                throw new RestComunicationException("Error creating entities");
            }
            
            //_cachedEntities.Add(response);
            
            var cached = GetCachedEntities("All");
            cached.Add(response);
            _memoryCacheService.Set<List<Entity>>("All", cached);
            
            return response;
            
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            throw ConfigurationChanged(ex, "Creating an entity");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error creating entities message: {Message}", ex.Message);
            throw new RestComunicationException("Error creating entities", ex);
        }
    }

    /// <summary>
    /// Puts the server's copy of a saved entity in every list already cached for it ("All" and its definition's),
    /// in the place the old copy held, so no read serves an older copy and none answers without the entity.
    /// A list that was never loaded stays unloaded: the next read fetches it whole.
    /// </summary>
    private void ReplaceInCachedLists(Entity saved)
    {
        foreach (var key in new[] { "All", saved.DefinitionName }.Distinct())
        {
            if (!_memoryCacheService.HasCache<List<Entity>>(key)) continue;

            var cached = _memoryCacheService.Get<List<Entity>>(key);
            if (cached == null) continue;

            var index = cached.FindIndex(e => e.Id == saved.Id);
            if (index >= 0) cached[index] = saved;
            else cached.Add(saved);

            _memoryCacheService.Set<List<Entity>>(key, cached);
        }
    }

    public Entity? SaveEntity(EntityDto entityDto)
    {
        return SaveEntityAsync(entityDto).GetAwaiter().GetResult();
    }

    public async Task<Entity?> SaveEntityAsync(EntityDto entityDto)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Entities/{entityDto.Id}");

        request.AddJsonBody(entityDto);
        
        try
        {
            var response = await client.PutAsync<Entity>(request);

            if (response == null)
            {
                Logger.Error("Error updating entity {Name}", entityDto.EntitiesProperties.FirstOrDefault(ep => ep.Type == "name")!.Value);
                throw new RestComunicationException("Error updating entities");
            }
            
            /*
            _cachedEntities.RemoveAll(e => e.Id == entityDto.Id);
            _cachedEntities.Add(response);
            */
            
            ReplaceInCachedLists(response);

            return response;
            
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            throw ConfigurationChanged(ex, $"Saving entity {entityDto.Id}");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error creating updating message: {Message}", ex.Message);
            throw new RestComunicationException("Error updating entities", ex);
        }
    }

    public void Delete(int entityId)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Entities/{entityId}");

      
        try
        {
            var response = client.Delete(request);

            if (response == null)
            {
                Logger.Error("Error deleting entity {Id}", entityId);
                throw new RestComunicationException("Error deleting entities");
            }
            
            //_cachedEntities.RemoveAll(e => e.Id == entityId);
            
            var cached = GetCachedEntities("All");
            cached.RemoveAll( e => e.Id == entityId);
            _memoryCacheService.Set<List<Entity>>("All", cached);
            
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                authenticationService.DiscardAuthenticationToken();
            }
            Logger.Error("Error creating updating message: {Message}", ex.Message);
            throw new RestComunicationException("Error updating entities", ex);
        }
    }

    public async Task<Entity?> CreateEntityAsync(EntityDto entityDto)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest("/Entities").AddJsonBody(entityDto);

        try
        {
            var response = await client.PostAsync<Entity>(request);
            if (response == null)
            {
                Logger.Error("Error creating an entity of definition {Definition}", entityDto.DefinitionName);
                throw new RestComunicationException("Error creating entities");
            }

            // Only lists already loaded take it: a list that was never cached stays unloaded and is read whole next time.
            ReplaceInCachedLists(response);
            return response;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            throw ConfigurationChanged(ex, "Creating an entity");
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            Logger.Error("Error creating an entity: {Message}", ex.Message);
            throw new RestComunicationException("Error creating entities", ex);
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            // A time-out is not a refusal: the server may have created it. Callers get the same exception type either way.
            Logger.Error("Timed out creating an entity: {Message}", ex.Message);
            throw new RestComunicationException("Error creating entities", ex);
        }
    }

    public async Task DeleteAsync(int entityId)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Entities/{entityId}");

        try
        {
            await client.DeleteAsync(request);
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();
            // No HTTP status (a dropped connection, an aborted or timed-out request): the delete may have landed.
            if (ex.StatusCode is null) ClearCache();
            Logger.Error("Error deleting entity {Id}: {Message}", entityId, ex.Message);
            throw new RestComunicationException("Error deleting entities", ex);
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException)
        {
            // A time-out is not a refusal: the server may have deleted it, so the caches are dropped as after a success.
            ClearCache();
            Logger.Error("Timed out deleting entity {Id}: {Message}", entityId, ex.Message);
            throw new RestComunicationException("Error deleting entities", ex);
        }

        // The server's fk_parent cascade removed the descendants too: no cached list can be patched to match.
        ClearCache();
    }

    // --- risk context (S40 §6.7, §8.5; T264) ------------------------------------------------------------------------
    // Through the error-reporting client, never the reliable one: a refusal carries the stable code the screen translates,
    // and the batch is a write that must not be retried.

    /// <summary>The API's MVC defaults: camelCase names, case-insensitive reads.</summary>
    private static readonly JsonSerializerOptions RiskContextJson = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<EntityRiskContextRowDto>> GetRiskContextAsync(IEnumerable<string>? types = null,
        CancellationToken ct = default)
    {
        var request = new RestRequest("/Entities/RiskContext") { Method = Method.Get };
        var list = types?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
        if (list is { Count: > 0 }) request.AddQueryParameter("types", string.Join(",", list));

        return ReadRiskContext<List<EntityRiskContextRowDto>>(await ExecuteRiskContextAsync(request, ct));
    }

    public async Task<EntityRiskContextBatchResultDto> SaveRiskContextAsync(EntityRiskContextBatchRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var put = new RestRequest("/Entities/RiskContext") { Method = Method.Put };
        put.AddStringBody(JsonSerializer.Serialize(request, RiskContextJson), ContentType.Json);

        var result = ReadRiskContext<EntityRiskContextBatchResultDto>(await ExecuteRiskContextAsync(put, ct));

        // The cached entities still hold the values the batch just replaced.
        if (result.UpdatedEntities > 0) ClearCache();
        return result;
    }

    public async Task<IReadOnlyList<EntityHistoryEntryDto>> GetHistoryAsync(int entityId, int limit = 200,
        CancellationToken ct = default)
    {
        var request = new RestRequest($"/Entities/{entityId.ToString(CultureInfo.InvariantCulture)}/History")
            { Method = Method.Get };
        request.AddQueryParameter("limit", limit.ToString(CultureInfo.InvariantCulture));

        return ReadRiskContext<List<EntityHistoryEntryDto>>(await ExecuteRiskContextAsync(request, ct));
    }

    /// <summary>One exchange; a transport failure is a communication error, a non-2xx a <see cref="InvalidHttpRequestException"/>.</summary>
    private async Task<RestResponse> ExecuteRiskContextAsync(RestRequest request, CancellationToken ct)
    {
        var route = request.Resource;
        var method = request.Method.ToString().ToUpperInvariant();
        using var client = RestService.GetClient(reportErrorResponses: true);

        RestResponse response;
        try
        {
            response = await client.ExecuteAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error calling {Method} {Route}: {Message}", method, route, ex.Message);
            throw new RestComunicationException($"Error calling {route}", ex);
        }

        if (response.StatusCode == 0)
        {
            Logger.Error("{Method} {Route} did not reach the server: {Message}", method, route, response.ErrorMessage);
            throw new RestComunicationException($"Error calling {route}",
                response.ErrorException ?? new HttpRequestException(response.ErrorMessage));
        }

        if (response.IsSuccessStatusCode) return response;

        // 401: the session is gone; the next call must sign in again rather than resend a dead token.
        if (response.StatusCode == HttpStatusCode.Unauthorized) authenticationService.DiscardAuthenticationToken();

        var (code, message) = ReadRefusal(response.Content);
        Logger.Warning("{Method} {Route} refused with {Status} {Code}", method, route, (int)response.StatusCode, code ?? "-");
        throw new InvalidHttpRequestException(string.IsNullOrWhiteSpace(message) ? $"Error calling {route}" : message,
            route, method) { StatusCode = response.StatusCode, ErrorCode = code };
    }

    private static T ReadRiskContext<T>(RestResponse response) where T : class
    {
        var route = response.Request?.Resource ?? "";
        var method = response.Request?.Method.ToString().ToUpperInvariant() ?? "GET";
        if (string.IsNullOrWhiteSpace(response.Content))
            throw new InvalidHttpRequestException("The server answered with an empty body.", route, method)
                { StatusCode = response.StatusCode };

        try
        {
            return JsonSerializer.Deserialize<T>(response.Content, RiskContextJson)
                   ?? throw new InvalidHttpRequestException("The server answered with an unreadable body.", route, method)
                       { StatusCode = response.StatusCode };
        }
        catch (JsonException ex)
        {
            throw new InvalidHttpRequestException($"The server answered {route} with an unreadable body: {ex.Message}",
                route, method) { StatusCode = response.StatusCode };
        }
    }

    /// <summary>The <c>{ error, message }</c> of a refusal; both null when the body is empty or not that shape.</summary>
    private static (string? Code, string? Message) ReadRefusal(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return (null, null);
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
            return (Text(document.RootElement, "error"), Text(document.RootElement, "message"));
        }
        catch (JsonException)
        {
            return (null, null);
        }

        static string? Text(JsonElement root, string name)
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                return property.Value.ValueKind == JsonValueKind.String &&
                       !string.IsNullOrWhiteSpace(property.Value.GetString())
                    ? property.Value.GetString()
                    : null;
            }

            return null;
        }
    }
}