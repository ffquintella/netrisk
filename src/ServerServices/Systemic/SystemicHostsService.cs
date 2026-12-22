using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Systemic;
using ServerServices.Interfaces;
using ServerServices.Services;
using SharedServices.DataPolicy;
using Host = DAL.Entities.Host;
using HostRules = ServerServices.Services.HostsService;

namespace ServerServices.Systemic;

/// <summary>
/// T589 (S77 D6 rows 7-11). Every query runs on a scoped context, so the DAL's host filter decides visibility; a host
/// outside it answers exactly as a missing one. Writes apply the hosts service's own rules — the sole-claim filing and
/// the server-owned stamps (T282) — and check a named entity's scope before its existence. <c>properties</c> is never
/// read into a DTO.
/// </summary>
public sealed class SystemicHostsService(IDalService dal, IHostsService hosts, IExternalIdentityLock? identityLock = null)
    : ISystemicHostsService
{
    public Task<SystemicHostUpsertResult> UpsertByExternalAsync(string? provider, string? externalId, string? ifMatch,
        string? ifNoneMatch, JsonElement body, bool includeFindings) => throw new NotImplementedException();

    private const int NameLength = 255, ProtocolLength = 32;

    private static readonly string[] HostFields = ["hostName", "ip", "fqdn", "os", "macAddress", "comment", "status", "entityId"];
    private static readonly string[] ServiceFields = ["name", "protocol", "port"];

    private static readonly IReadOnlyDictionary<string, Func<IQueryable<Host>, IOrderedQueryable<Host>>> Sorts =
        new Dictionary<string, Func<IQueryable<Host>, IOrderedQueryable<Host>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = q => q.OrderBy(h => h.Id),
            ["hostName"] = q => q.OrderBy(h => h.HostName).ThenBy(h => h.Id),
            ["lastVerificationDate"] = q => q.OrderByDescending(h => h.LastVerificationDate).ThenBy(h => h.Id)
        };

    public async Task<SystemicPage<SystemicHostSummary>> ListAsync(SystemicHostQuery query)
    {
        var text = SystemicPaging.Text("q", query.Q)?.ToLowerInvariant();
        var ip = SystemicPaging.Text("ip", query.Ip);
        var fqdn = SystemicPaging.Text("fqdn", query.Fqdn)?.ToLowerInvariant();
        var source = SystemicPaging.Text("source", query.Source);
        var sort = SystemicPaging.Text("sort", query.Sort) ?? "id";
        if (!Sorts.TryGetValue(sort, out var order))
            throw SystemicRequestException.InvalidParameter("sort", "must be one of hostName, id, lastVerificationDate");

        await using var db = dal.GetContext();
        IQueryable<Host> visible = db.Hosts.AsNoTracking();
        if (text is not null)
            visible = visible.Where(h => (h.HostName != null && h.HostName.ToLower().Contains(text)) ||
                                         (h.Fqdn != null && h.Fqdn.ToLower().Contains(text)));
        if (ip is not null) visible = visible.Where(h => h.Ip == ip);
        if (fqdn is not null) visible = visible.Where(h => h.Fqdn != null && h.Fqdn.ToLower() == fqdn);
        if (source is not null) visible = visible.Where(h => h.Source == source);
        if (query.Status is { } status) visible = visible.Where(h => h.Status == status);
        if (query.VerifiedSince is { } since) visible = visible.Where(h => h.LastVerificationDate >= since);
        if (query.EntityId is { } entityId)
        {
            // The subtree is the tree's, intersected with what the context's filter already lets through.
            int[] ids = query.IncludeDescendants ? dal.GetEntityTree().ScopeFor([entityId]).EntityIds.ToArray() : [entityId];
            visible = visible.Where(h => h.EntityId != null && ids.Contains(h.EntityId.Value));
        }

        var (page, size) = SystemicPaging.Clamp(query.Page, query.PageSize);
        var ordered = order(visible);
        var total = await ordered.CountAsync();
        var rows = await ordered.Skip((page - 1) * size).Take(size).Include(h => h.HostsServices).ToListAsync();
        return new SystemicPage<SystemicHostSummary>(rows.Select(h => Project(h, null, false).Summary).ToList(), total, page,
            size, (long)page * size < total);
    }

    public async Task<SystemicHostDetail> GetAsync(int id, bool includeFindings)
    {
        await using var db = dal.GetContext();
        return await DetailAsync(await LoadVisibleAsync(db, id, tracked: false), includeFindings);
    }

    public async Task<SystemicHostDetail> CreateAsync(JsonElement body, bool includeFindings)
    {
        var fields = SystemicBody.Parse(body, HostFields);
        var host = new Host { Source = ISystemicHostsService.Source, Status = 1, RegistrationDate = DateTime.UtcNow };
        Apply(fields, host, creating: true);

        await using var db = dal.GetContext();
        HostRules.FileUnderSoleClaim(db, host);
        EnsureEntityAssignable(db, null, host);

        // An in-scope host with the same address is the caller's own duplicate; one outside the scope is invisible here
        // and is not reported, so the answer reveals nothing beyond the scope.
        var ip = host.Ip;
        var fqdn = host.Fqdn?.ToLowerInvariant();
        var existing = await db.Hosts.AsNoTracking()
            .Where(h => (ip != null && h.Ip == ip) || (fqdn != null && h.Fqdn != null && h.Fqdn.ToLower() == fqdn))
            .OrderBy(h => h.Id).Select(h => (int?)h.Id).FirstOrDefaultAsync();
        if (existing is { } duplicate)
            throw new SystemicRequestException(409, "host_exists",
                $"A host with this IP address or FQDN already exists: host {duplicate}. Nothing was written.");

        HostRules.StampServerOwnedFields(null, host);
        db.Hosts.Add(host);
        await db.SaveChangesAsync();
        // Answer what is stored, not what was sent: the store keeps whole seconds and no UTC kind, so a tag over the
        // in-memory registration date would differ from the next read's and refuse the caller's first patch (T594).
        await db.Entry(host).ReloadAsync();
        return await DetailAsync(host, includeFindings);
    }

    public async Task<SystemicHostDetail> UpdateAsync(int id, string? ifMatch, JsonElement body, bool includeFindings)
    {
        var fields = SystemicBody.Parse(body, HostFields);
        await using var db = dal.GetContext();
        var host = await LoadVisibleAsync(db, id, tracked: true);
        SystemicEtag.Require(ifMatch, Project(host, null, false).Etag);
        if (fields.Names.Count == 0) throw SystemicRequestException.InvalidBody("The body changes nothing. Nothing was written.");

        // Clearing the entity would move the host out of a scoped caller's reach, which only a global caller may do.
        if (fields.IsNull("entityId") && !db.EntityScope.IsUnrestricted) throw SystemicRequestException.OutsideScope();
        var incoming = new Host { EntityId = host.EntityId };
        Apply(fields, host, creating: false, incoming);
        EnsureEntityAssignable(db, host, incoming);

        // The stamps read the stored host and the incoming values; only the entity can change here, so only its writer moves.
        HostRules.StampEntitySource(host, incoming);
        host.EntityId = incoming.EntityId;
        host.EntitySource = incoming.EntitySource;
        await db.SaveChangesAsync();
        return await DetailAsync(host, includeFindings);
    }

    public async Task<(SystemicHostService Service, string HostEtag)> AddServiceAsync(int id, string? ifMatch, JsonElement body)
    {
        var fields = SystemicBody.Parse(body, ServiceFields);
        await using var db = dal.GetContext();
        var host = await LoadVisibleAsync(db, id, tracked: true);
        SystemicEtag.Require(ifMatch, Project(host, null, false).Etag);

        var name = fields.Text("name", NameLength, required: true)!;
        var protocol = fields.Text("protocol", ProtocolLength, required: true)!.ToLowerInvariant();
        var port = fields.Int("port", 0, 65535);
        if (host.HostsServices.Any(s => s.Name == name && s.Protocol == protocol && s.Port == port))
            throw new SystemicRequestException(409, "service_exists",
                "This host already has a service with this name, protocol and port. Nothing was written.");

        var service = new DAL.Entities.HostsService { Name = name, Protocol = protocol, Port = port };
        host.HostsServices.Add(service);
        await db.SaveChangesAsync();
        return (new SystemicHostService(service.Id, service.Name, service.Protocol, service.Port), Project(host, null, false).Etag);
    }

    /// <summary>
    /// Copies the body's fields onto <paramref name="target"/>, validated (S77 D6): names and FQDN up to 255, the IP
    /// parsed, the MAC normalised, the comment up to the agent note length. The entity goes to <paramref name="entity"/>
    /// when given, so the caller can check and stamp it against the stored host first.
    /// </summary>
    private static void Apply(SystemicBody fields, Host target, bool creating, Host? entity = null)
    {
        if (creating || fields.Has("hostName")) target.HostName = fields.Text("hostName", NameLength, required: true);
        if (fields.Has("ip")) target.Ip = Address(fields.Text("ip", NameLength, allowEmpty: true));
        if (fields.Has("fqdn")) target.Fqdn = Blank(fields.Text("fqdn", NameLength, allowEmpty: true));
        if (fields.Has("os")) target.Os = Blank(fields.Text("os", NameLength, allowEmpty: true));
        if (fields.Has("macAddress")) target.MacAddress = Mac(fields.Text("macAddress", NameLength, allowEmpty: true));
        if (fields.Has("comment")) target.Comment = Blank(fields.Text("comment", EntityEditLimits.NoteLength, allowEmpty: true));
        if (fields.Has("status") && fields.Int("status", 0, short.MaxValue) is { } status) target.Status = (short)status;
        if (fields.Has("entityId")) (entity ?? target).EntityId = fields.Int("entityId", 1, int.MaxValue);
    }

    private static string? Blank(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private static string? Address(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var wellFormed = IPAddress.TryParse(text, out var address) &&
                         (address.AddressFamily == AddressFamily.InterNetworkV6 ? text.Contains(':') : text.Split('.').Length == 4);
        if (!wellFormed) throw SystemicRequestException.InvalidField("ip", "must be an IPv4 or IPv6 address");
        return address!.ToString();
    }

    /// <summary>Six octets in any of the usual spellings, written as <c>00-00-5E-00-53-01</c>.</summary>
    private static string? Mac(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var digits = new string(text.Where(c => c is not (':' or '-' or '.')).ToArray());
        if (digits.Length != 12 || !digits.All(Uri.IsHexDigit))
            throw SystemicRequestException.InvalidField("macAddress", "must be a MAC address of six octets");
        return string.Join("-", Enumerable.Range(0, 6).Select(i => digits.Substring(i * 2, 2).ToUpperInvariant()));
    }

    /// <summary>A new or changed entity must be in the caller's scope (403, before existence, T282), then must exist (400).</summary>
    private static void EnsureEntityAssignable(NRDbContext db, Host? stored, Host incoming)
    {
        if (incoming.EntityId is not { } entityId || stored?.EntityId == entityId) return;
        if (!db.EntityScope.Allows(entityId)) throw SystemicRequestException.OutsideScope();
        if (!db.Entities.AsNoTracking().Any(e => e.Id == entityId))
            throw SystemicRequestException.InvalidField("entityId", "names no entity");
    }

    private static async Task<Host> LoadVisibleAsync(AuditableContext db, int id, bool tracked)
    {
        var set = tracked ? db.Hosts : db.Hosts.AsNoTracking();
        return await set.Include(h => h.HostsServices).FirstOrDefaultAsync(h => h.Id == id)
               ?? throw SystemicRequestException.NotFound("host");
    }

    private async Task<SystemicHostDetail> DetailAsync(Host host, bool includeFindings)
    {
        SystemicFindingCounts? counts = null;
        if (includeFindings)
        {
            var open = (await hosts.GetVulnerabilitySummaryAsync(host.Id)).Open;
            counts = new SystemicFindingCounts(open.Critical, open.High, open.Medium, open.Low, open.None);
        }
        return Project(host, counts, !includeFindings);
    }

    /// <summary>
    /// The DTO of one host, never its <c>properties</c>. The tag covers the host's own fields — summary, comment and
    /// services — and not the finding counts, which other records move and which not every caller sees.
    /// </summary>
    private static SystemicHostDetail Project(Host host, SystemicFindingCounts? findings, bool withheld)
    {
        var services = host.HostsServices.OrderBy(s => s.Id)
            .Select(s => new SystemicHostService(s.Id, s.Name, s.Protocol, s.Port)).ToList();
        var etag = SystemicEtag.Compute(host.Id, host.HostName, host.Ip, host.Fqdn, host.Os, host.MacAddress, host.Status,
            host.Source, host.EntityId, host.RegistrationDate, host.LastVerificationDate, host.Comment, services);
        var summary = new SystemicHostSummary(host.Id, host.HostName, host.Ip, host.Fqdn, host.Os, host.MacAddress,
            host.Status, host.Source, host.EntityId, null, null, host.RegistrationDate, host.LastVerificationDate, etag);
        return new SystemicHostDetail(summary, host.Comment, services, findings, withheld, etag);
    }
}
