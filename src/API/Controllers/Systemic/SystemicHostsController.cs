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
    private const string HostsCreate = "hosts_create";
    private const string VulnerabilitiesPermission = "vulnerabilities";

    [HttpGet]
    [RequireApiScope(ApiTokenScopes.HostsRead)]
    public Task<IActionResult> List([FromQuery] string? q = null, [FromQuery] string? ip = null,
        [FromQuery] string? fqdn = null, [FromQuery] int? entityId = null, [FromQuery] bool includeDescendants = false,
        [FromQuery] short? status = null, [FromQuery] string? source = null, [FromQuery] DateTime? verifiedSince = null,
        [FromQuery] string? sort = null, [FromQuery] int? page = null, [FromQuery] int? pageSize = null) =>
        Answer(async () => Paged(await hosts.ListAsync(new SystemicHostQuery(q, ip, fqdn, entityId, includeDescendants,
            status, source, verifiedSince, sort, page, pageSize))));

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

    /// <summary>
    /// Finding counts are vulnerability data (S77 D6 row 8): a person needs the <c>vulnerabilities</c> permission, and a
    /// token needs <c>vulnerabilities:read</c> as well, since <c>hosts:read</c> alone was not granted to read findings.
    /// </summary>
    private bool MayReadFindings()
    {
        var token = User.Identity?.AuthenticationType == ApiTokenAuthenticationHandler.SchemeName;
        var scoped = !token || User.Claims.Any(c => c.Type == ApiTokenAuthenticationHandler.ScopeClaimType &&
                                                   string.Equals(c.Value, ApiTokenScopes.VulnerabilitiesRead,
                                                       StringComparison.OrdinalIgnoreCase));
        return scoped && (User.HasClaim(ClaimTypes.Role, "Admin") || User.HasClaim("Permission", VulnerabilitiesPermission));
    }
}
