using System;
using System.Text.Json;
using System.Threading.Tasks;
using Model.Systemic;

namespace ServerServices.Systemic;

/// <summary>
/// The filters of <c>GET /Systemic/v1/Hosts</c> (S77 D6 row 7), named parameters only. <see cref="ExternalProvider"/>
/// and <see cref="ExternalId"/> (S82 D1.4) are given together, match exactly, and find a host by the identity on its own
/// record or in <c>host_external_ids</c>.
/// </summary>
public sealed record SystemicHostQuery(
    string? Q = null, string? Ip = null, string? Fqdn = null, int? EntityId = null, bool IncludeDescendants = false,
    short? Status = null, string? Source = null, DateTime? VerifiedSince = null, string? Sort = null, int? Page = null,
    int? PageSize = null, string? ExternalProvider = null, string? ExternalId = null);

/// <summary>What a host upsert by external identity did: the host as stored, and whether it was created (201) or not (200).</summary>
public sealed record SystemicHostUpsertResult(SystemicHostDetail Detail, bool Created);

/// <summary>
/// T589 (S77 D6 rows 7-11): hosts for other systems, read through the DAL's host scope filter and projected without the
/// host's free-form <c>properties</c>. <paramref name="includeFindings"/> says whether the caller may read finding counts
/// (the controller decides: a token needs <c>vulnerabilities:read</c> as well). Refusals are <see cref="SystemicRequestException"/>.
/// </summary>
public interface ISystemicHostsService
{
    /// <summary>The <c>source</c> every host created through the systemic API carries.</summary>
    public const string Source = "systemic-api";

    Task<SystemicPage<SystemicHostSummary>> ListAsync(SystemicHostQuery query);

    Task<SystemicHostDetail> GetAsync(int id, bool includeFindings);

    Task<SystemicHostDetail> CreateAsync(JsonElement body, bool includeFindings);

    Task<SystemicHostDetail> UpdateAsync(int id, string? ifMatch, JsonElement body, bool includeFindings);

    /// <summary>
    /// S82 D1.5: creates the host <paramref name="provider"/>/<paramref name="externalId"/> names with the <c>POST</c> body
    /// when no host has that identity (on its own record or in <c>host_external_ids</c>), or updates it with the
    /// <c>PATCH</c> rules (<paramref name="ifMatch"/> required) when one in the caller's scope has it. One outside the scope
    /// is 404; <paramref name="ifNoneMatch"/> <c>*</c> makes it create-only. Serialised per identity by a named lock.
    /// </summary>
    Task<SystemicHostUpsertResult> UpsertByExternalAsync(string? provider, string? externalId, string? ifMatch,
        string? ifNoneMatch, JsonElement body, bool includeFindings);

    /// <summary>Adds a service; answers it with the host's new tag, since the services are part of what the tag covers.</summary>
    Task<(SystemicHostService Service, string HostEtag)> AddServiceAsync(int id, string? ifMatch, JsonElement body);
}
