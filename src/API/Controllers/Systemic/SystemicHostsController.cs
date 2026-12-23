using System.Security.Claims;
using System.Text.Json;
using API.Security;
using Microsoft.AspNetCore.Mvc;
using Model.Findings;
using ServerServices.Systemic;

namespace API.Controllers.Systemic;

/// <summary>
/// T589 (S77 D6 rows 7-11): hosts for other systems. Reads need <c>hosts</c> and <c>hosts:read</c>; writes also
/// <c>hosts_create</c> and <c>hosts:write</c>. The DAL's host filter scopes every query; a host's free-form
/// <c>properties</c> are never projected.
/// </summary>
[Route("Systemic/v1/Hosts")]
[PermissionAuthorize("hosts")]
public sealed class SystemicHostsController(ISystemicHostsService hosts) : SystemicControllerBase
{
    internal const string HostsCreate = "hosts_create";
    private const string VulnerabilitiesPermission = "vulnerabilities";

    [HttpGet]
    [RequireApiScope(ApiTokenScopes.HostsRead)]
    public Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] string? ip = null,
        [FromQuery] string? fqdn = null, [FromQuery] int? entityId = null, [FromQuery] bool includeDescendants = false,
        [FromQuery] short? status = null, [FromQuery] string? source = null, [FromQuery] DateTime? verifiedSince = null,
        [FromQuery] string? sort = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null,
        [FromQuery] string? externalProvider = null, [FromQuery] string? externalId = null) =>
        Answer(async () => Paged(await hosts.ListAsync(new SystemicHostQuery(q, ip, fqdn, entityId, includeDescendants,
            status, source, verifiedSince, sort, page, pageSize, externalProvider, externalId))));

    [HttpGet("{id:int}")]
    [RequireApiScope(ApiTokenScopes.HostsRead)]
    public Task<IActionResult> Get(int id) =>
        Answer(async () =>
        {
            var detail = await hosts.GetAsync(id, MayReadFindings());
            return WithEtag(detail, detail.Etag);
        });

    [HttpPost]
    [PermissionAuthorize(HostsCreate)]
    [RequireApiScope(ApiTokenScopes.HostsWrite)]
    public Task<IActionResult> Create([FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var detail = await hosts.CreateAsync(body, MayReadFindings());
            Response.Headers.Location = $"/Systemic/v1/Hosts/{detail.Summary.Id}";
            return WithEtag(detail, detail.Etag, StatusCodes.Status201Created);
        });

    [HttpPatch("{id:int}")]
    [PermissionAuthorize(HostsCreate)]
    [RequireApiScope(ApiTokenScopes.HostsWrite)]
    public Task<IActionResult> Update(int id, [FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var detail = await hosts.UpdateAsync(id, IfMatch(), body, MayReadFindings());
            return WithEtag(detail, detail.Etag);
        });

    /// <summary>
    /// T682 (S82 D1.5, D1.6): the idempotent upsert of an external register. Creates (201) the host no one has this
    /// identity for — unless an in-scope host already matches it by MAC, FQDN, unique host name or IP (409
    /// <c>host_exists</c>) — or updates (200, <c>If-Match</c> required) the one in scope that has it; one outside the scope
    /// is 404. The id is a catch-all, so an id holding <c>/</c> is sent as is; the service validates both segments first.
    /// </summary>
    [HttpPut("by-external/{provider}/{**externalId}")]
    [PermissionAuthorize(HostsCreate)]
    [RequireApiScope(ApiTokenScopes.HostsWrite)]
    public Task<IActionResult> UpsertByExternal(string provider, string externalId, [FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var (detail, created) = await hosts.UpsertByExternalAsync(provider, externalId, IfMatch(), IfNoneMatch(), body,
                MayReadFindings());
            if (!created) return WithEtag(detail, detail.Etag);
            Response.Headers.Location = $"/Systemic/v1/Hosts/{detail.Summary.Id}";
            return WithEtag(detail, detail.Etag, StatusCodes.Status201Created);
        });

    [HttpPost("{id:int}/Services")]
    [PermissionAuthorize(HostsCreate)]
    [RequireApiScope(ApiTokenScopes.HostsWrite)]
    public Task<IActionResult> AddService(int id, [FromBody] JsonElement body) =>
        Answer(async () =>
        {
            var (service, hostEtag) = await hosts.AddServiceAsync(id, IfMatch(), body);
            Response.Headers.Location = $"/Systemic/v1/Hosts/{id}";
            return WithEtag(service, hostEtag, StatusCodes.Status201Created);
        });

    private bool MayReadFindings() => MayReadFindings(User);

    /// <summary>
    /// Finding counts are vulnerability data (S77 D6 row 8): a person needs the <c>vulnerabilities</c> permission, and a
    /// token needs <c>vulnerabilities:read</c> as well, since <c>hosts:read</c> alone was not granted to read findings.
    /// The batch's host items (T691) answer by the same rule.
    /// </summary>
    internal static bool MayReadFindings(ClaimsPrincipal user)
    {
        var token = user.Identity?.AuthenticationType == ApiTokenAuthenticationHandler.SchemeName;
        var scoped = !token || user.Claims.Any(c => c.Type == ApiTokenAuthenticationHandler.ScopeClaimType &&
                                                   string.Equals(c.Value, ApiTokenScopes.VulnerabilitiesRead,
                                                       StringComparison.OrdinalIgnoreCase));
        return scoped && (user.HasClaim(ClaimTypes.Role, "Admin") || user.HasClaim("Permission", VulnerabilitiesPermission));
    }
}
