using System;
using System.Collections.Generic;
using System.Globalization;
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
/// read into a DTO. T682 (S82 D1): the external identity is the pair on the host's own record, found also through
/// <c>host_external_ids</c>, and written under <see cref="IExternalIdentityLock"/> (see <see cref="FindHolderAsync"/>).
/// </summary>
public sealed class SystemicHostsService(IDalService dal, IHostsService hosts, IExternalIdentityLock? identityLock = null)
    : ISystemicHostsService
{
    private const int NameLength = 255, ProtocolLength = 32;

    /// <summary>
    /// T690 (S82 D7): the deployment environment and who answers for the machine, at most the columns' lengths
    /// (<c>hosts.environment</c> varchar(64), <c>hosts.owner</c> varchar(255)), single-line text.
    /// </summary>
    private const string EnvironmentField = "environment", OwnerField = "owner";
    private const int EnvironmentLength = 64, OwnerLength = 255;

    /// <summary>
    /// The imports that write a host's environment and owner on every run they match it (the Jira Assets import,
    /// <c>WriteHostFields</c>), named by the provider they stamp on the host's own record: on a host one holds, both fields
    /// are the import's, so a token's different value is refused rather than overwritten at the next run (S82 D7).
    /// </summary>
    private static readonly IReadOnlySet<string> ContextOwningImports =
        new HashSet<string>([Integrations.IssueTrackers.Jira.JiraIntegrationService.ExternalProvider],
            StringComparer.OrdinalIgnoreCase);

    /// <summary>T688 (S82 D5): the body field naming a host's entities, and how many ids it holds (counted as sent).</summary>
    private const string EntityIdsField = "entityIds";
    private const int MaxEntityIds = 20;

    private static readonly string[] HostFields =
    [
        "hostName", "ip", "fqdn", "os", "macAddress", "comment", "status", "entityId", EntityIdsField,
        SystemicExternalIdentity.ProviderField, SystemicExternalIdentity.IdField, EnvironmentField, OwnerField
    ];

    private static readonly string[] ServiceFields = ["name", "protocol", "port"];

    private readonly IExternalIdentityLock _identityLock = identityLock ?? ExternalIdentityLock.Default;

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
        var identity = SystemicExternalIdentity.FromQuery(query.ExternalProvider, query.ExternalId);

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
        if (identity is { } pair)
        {
            // Through the scoped sets (S82 D1.4): a host outside the scope is an empty page, like any other filter.
            var holders = await HoldersAsync(db.HostExternalIds.AsNoTracking(), db.Hosts.AsNoTracking(), pair.Provider, pair.Id);
            visible = visible.Where(h => holders.Contains(h.Id));
        }

        var (page, size) = SystemicPaging.Clamp(query.Page, query.PageSize);
        var ordered = order(visible);
        var total = await ordered.CountAsync();
        var rows = await ordered.Skip((page - 1) * size).Take(size).Include(h => h.HostsServices).ToListAsync();
        var hostIds = rows.Select(h => h.Id).ToList();
        var links = (await db.HostApplicationLinks.AsNoTracking().Where(l => hostIds.Contains(l.HostId))
            .Select(l => new { l.HostId, l.EntityId }).ToListAsync()).ToLookup(l => l.HostId, l => l.EntityId);
        return new SystemicPage<SystemicHostSummary>(
            rows.Select(h => Project(h, Visible(db, h.EntityId, links[h.Id]), null, false).Summary).ToList(), total, page,
            size, (long)page * size < total);
    }

    public async Task<SystemicHostDetail> GetAsync(int id, bool includeFindings)
    {
        await using var db = dal.GetContext();
        return await DetailAsync(db, await LoadVisibleAsync(db, id, tracked: false), includeFindings);
    }

    public async Task<SystemicHostDetail> CreateAsync(JsonElement body, bool includeFindings)
    {
        var fields = SystemicBody.Parse(body, HostFields);
        var identity = SystemicExternalIdentity.FromBody(fields);
        var listed = ListedEntities(fields);
        SystemicExternalIdentity.RefuseReserved(identity.Provider);

        await using var db = dal.GetContext();
        await using var held = identity.Provider is null
            ? null
            : await _identityLock.AcquireAsync(db, ExternalIdentityLock.Hosts, identity.Provider, identity.Id!);
        return await CreateCoreAsync(db, fields, listed, identity.Provider, identity.Id, checkHolder: true, includeFindings);
    }

    public async Task<SystemicHostDetail> UpdateAsync(int id, string? ifMatch, JsonElement body, bool includeFindings)
    {
        var fields = SystemicBody.Parse(body, HostFields);
        var identity = SystemicExternalIdentity.FromBody(fields);
        var listed = ListedEntities(fields);
        await using var db = dal.GetContext();
        var host = await LoadVisibleAsync(db, id, tracked: true);
        SystemicEtag.Require(ifMatch, await EtagAsync(db, host));
        if (fields.Names.Count == 0) throw SystemicRequestException.InvalidBody("The body changes nothing. Nothing was written.");

        var binding = Binding(host, identity);
        await using var held = binding is { } bind
            ? await _identityLock.AcquireAsync(db, ExternalIdentityLock.Hosts, bind.Provider, bind.Id)
            : null;
        if (binding is { } pair && await FindHolderAsync(db, pair.Provider, pair.Id) is { Found: true } holder)
            throw AlreadyExists(holder.VisibleId);
        return await ApplyUpdateAsync(db, host, fields, listed, binding, includeFindings);
    }

    public async Task<SystemicHostUpsertResult> UpsertByExternalAsync(string? provider, string? externalId, string? ifMatch,
        string? ifNoneMatch, JsonElement body, bool includeFindings)
    {
        // Everything the request alone decides, before any lookup (D1.7): the path, the headers, the body's shape.
        var (externalProvider, id) = SystemicExternalIdentity.FromPath(provider, externalId);
        SystemicExternalIdentity.RefuseReserved(externalProvider);
        var createOnly = SystemicEtag.CreateOnly(ifMatch, ifNoneMatch);
        var fields = SystemicBody.Parse(body, HostFields);
        var listed = ListedEntities(fields);
        var named = SystemicExternalIdentity.FromBody(fields);
        if (named.Given && !named.Matches(externalProvider, id))
            throw SystemicRequestException.InvalidField(named.Provider is null || named.Provider == externalProvider
                    ? SystemicExternalIdentity.IdField
                    : SystemicExternalIdentity.ProviderField,
                "must equal the identity the path names");

        await using var db = dal.GetContext();
        await using var held = await _identityLock.AcquireAsync(db, ExternalIdentityLock.Hosts, externalProvider, id);
        var holder = await FindHolderAsync(db, externalProvider, id);
        if (!holder.Found)
        {
            if (!string.IsNullOrWhiteSpace(ifMatch))
                throw new SystemicRequestException(412, "precondition_failed",
                    "No host has this external identity, so If-Match names no version of it. Nothing was written.");
            return new SystemicHostUpsertResult(
                await CreateCoreAsync(db, fields, listed, externalProvider, id, checkHolder: false, includeFindings), true);
        }

        // Found outside the scope: exactly a read's answer (D1.5), whatever the headers ask.
        if (holder.VisibleId is not { } hostId) throw SystemicRequestException.NotFound("host");
        var host = await LoadVisibleAsync(db, hostId, tracked: true);
        if (createOnly) throw AlreadyExists(hostId);
        SystemicEtag.RequireOnFound(ifMatch, await EtagAsync(db, host), "host");

        // The host holds the path's pair (that is how it was found), so the body's pair, equal to the path, is no change.
        return new SystemicHostUpsertResult(await ApplyUpdateAsync(db, host, fields, listed, null, includeFindings), false);
    }

    public async Task<(SystemicHostService Service, string HostEtag)> AddServiceAsync(int id, string? ifMatch, JsonElement body)
    {
        var fields = SystemicBody.Parse(body, ServiceFields);
        await using var db = dal.GetContext();
        var host = await LoadVisibleAsync(db, id, tracked: true);
        SystemicEtag.Require(ifMatch, await EtagAsync(db, host));

        var name = fields.Text("name", NameLength, required: true)!;
        var protocol = fields.Text("protocol", ProtocolLength, required: true)!.ToLowerInvariant();
        var port = fields.Int("port", 0, 65535);
        if (host.HostsServices.Any(s => s.Name == name && s.Protocol == protocol && s.Port == port))
            throw new SystemicRequestException(409, "service_exists",
                "This host already has a service with this name, protocol and port. Nothing was written.");

        var service = new DAL.Entities.HostsService { Name = name, Protocol = protocol, Port = port };
        host.HostsServices.Add(service);
        await db.SaveChangesAsync();
        return (new SystemicHostService(service.Id, service.Name, service.Protocol, service.Port), await EtagAsync(db, host));
    }

    /// <summary>
    /// A new host from a <c>POST</c> body, with the external identity given (both or neither, validated, the lock held).
    /// The entity's scope is checked before its existence; then a pair another host holds is 409 <c>already_exists</c>
    /// (when not already looked up), and an in-scope host the chain matches is 409 <c>host_exists</c> (D1.6).
    /// </summary>
    private async Task<SystemicHostDetail> CreateCoreAsync(AuditableContext db, SystemicBody fields, IReadOnlyList<int>? listed,
        string? externalProvider, string? externalId, bool checkHolder, bool includeFindings)
    {
        var host = new Host { Source = ISystemicHostsService.Source, Status = 1, RegistrationDate = DateTime.UtcNow };
        Apply(fields, host, creating: true);
        if (listed is not null) host.EntityId ??= listed[0];
        HostRules.FileUnderSoleClaim(db, host);
        EnsureListedInScope(db, listed);
        EnsureEntityAssignable(db, null, host);
        await EnsureListedAreApplicationsAsync(db, listed, host.EntityId);

        if (checkHolder && externalProvider is not null &&
            await FindHolderAsync(db, externalProvider, externalId!) is { Found: true } holder)
            throw AlreadyExists(holder.VisibleId);
        if (await ChainMatchAsync(db, host, externalProvider, externalId) is { } match)
            throw new SystemicRequestException(409, "host_exists",
                $"A host with this {match.Label} already exists: host {match.HostId}. Nothing was written.",
                id: match.HostId, matchedBy: match.Field);

        host.ExternalProvider = externalProvider;
        host.ExternalId = externalId;
        HostRules.StampServerOwnedFields(null, host);
        db.Hosts.Add(host);
        if (listed is not null) ApplyLinks(db, host, host.EntityId, listed, [], DateTime.UtcNow);
        await db.SaveChangesAsync();
        // Answer what is stored, not what was sent: the store keeps whole seconds and no UTC kind, so a tag over the
        // in-memory registration date would differ from the next read's and refuse the caller's first patch (T594).
        await db.Entry(host).ReloadAsync();
        return await DetailAsync(db, host, includeFindings);
    }

    /// <summary>
    /// The <c>PATCH</c> rules on a loaded, visible host whose tag was checked, binding <paramref name="binding"/> when
    /// given (its lock held, its holders checked). Nothing changed writes nothing — no row, no audit, the same tag — which
    /// is what makes a repeated upsert idempotent (D1.5).
    /// </summary>
    private async Task<SystemicHostDetail> ApplyUpdateAsync(AuditableContext db, Host host, SystemicBody fields,
        IReadOnlyList<int>? listed, (string Provider, string Id)? binding, bool includeFindings)
    {
        // Clearing the entity would move the host out of a scoped caller's reach, which only a global caller may do.
        if (fields.IsNull("entityId") && !db.EntityScope.IsUnrestricted) throw SystemicRequestException.OutsideScope();
        RefuseImportOwned(fields, host);
        var incoming = new Host { EntityId = host.EntityId };
        Apply(fields, host, creating: false, incoming);
        if (listed is not null) incoming.EntityId ??= listed[0];
        EnsureListedInScope(db, listed);
        EnsureEntityAssignable(db, host, incoming);
        await EnsureListedAreApplicationsAsync(db, listed, incoming.EntityId);

        // The stamps read the stored host and the incoming values; only the entity can change here, so only its writer moves.
        HostRules.StampEntitySource(host, incoming);
        host.EntityId = incoming.EntityId;
        host.EntitySource = incoming.EntitySource;
        if (binding is { } bound)
        {
            host.ExternalProvider = bound.Provider;
            host.ExternalId = bound.Id;
        }
        if (listed is not null)
            ApplyLinks(db, host, host.EntityId, listed,
                await db.HostApplicationLinks.Where(l => l.HostId == host.Id).ToListAsync(), DateTime.UtcNow);
        await db.SaveChangesAsync();
        return await DetailAsync(db, host, includeFindings);
    }

    /// <summary>
    /// The ids a body's <c>entityIds</c> lists (T688, S82 D5): 1 to 20 as sent, each once in the order given; null when the
    /// body names none, which leaves every link as it is. The set always holds the primary, so it cannot be cleared beside one.
    /// </summary>
    private static IReadOnlyList<int>? ListedEntities(SystemicBody fields)
    {
        if (!fields.Has(EntityIdsField)) return null;
        if (fields.IsNull("entityId"))
            throw SystemicRequestException.InvalidField("entityId", "cannot be cleared while entityIds is given");
        return fields.Ids(EntityIdsField, MaxEntityIds);
    }

    /// <summary>Scope before existence (S77 D6): every listed id is checked against the scope before any is looked up.</summary>
    private static void EnsureListedInScope(NRDbContext db, IReadOnlyList<int>? listed)
    {
        if (listed is not null && listed.Any(id => !db.EntityScope.Allows(id))) throw SystemicRequestException.OutsideScope();
    }

    /// <summary>
    /// Every listed id names an entity, and each but the <paramref name="primary"/> an application (400 <c>wrong_type</c>,
    /// as T687 answers). The primary keeps <c>entityId</c>'s rule, so a caller may send back the set it read.
    /// </summary>
    private static async Task EnsureListedAreApplicationsAsync(NRDbContext db, IReadOnlyList<int>? listed, int? primary)
    {
        if (listed is null) return;
        var types = await db.Entities.AsNoTracking().Where(e => listed.Contains(e.Id))
            .Select(e => new { e.Id, e.DefinitionName }).ToDictionaryAsync(e => e.Id, e => e.DefinitionName);
        foreach (var id in listed)
            if (!types.TryGetValue(id, out var type) || (id != primary && type != EntityLinkRules.ApplicationDefinition))
                throw new SystemicRequestException(400, "wrong_type",
                    $"The id {id.ToString(CultureInfo.InvariantCulture)} in '{EntityIdsField}' names no application. Nothing was written.");
    }

    /// <summary>
    /// Makes the links the caller sees equal <paramref name="listed"/> plus the primary (T688, S82 D5). A listed id without a
    /// row gets the token's (the primary lives on the host); the token's own row is confirmed, an import's is claimed (same
    /// rank), a person's is left alone. A row the set leaves out goes only when the token wrote it itself: an import's
    /// (a rank-equal peer, <see cref="AssetContextSources.IsPeerOf"/>) and a person's stay, and so does a row to an entity
    /// outside the scope.
    /// </summary>
    private static void ApplyLinks(AuditableContext db, Host host, int? primary, IReadOnlyList<int> listed,
        IReadOnlyList<HostApplicationLink> rows, DateTime now)
    {
        const string token = AssetContextSources.SystemicApi;
        foreach (var id in listed)
        {
            var row = rows.FirstOrDefault(r => r.EntityId == id);
            if (row is null)
            {
                if (id != primary)
                    db.HostApplicationLinks.Add(new HostApplicationLink
                        { Host = host, EntityId = id, Source = token, CreatedAt = now, LastSeenAt = now });
            }
            else if (row.Source == token) row.LastSeenAt = now;
            else if (AssetContextSources.MayOverwrite(row.Source, token))
            {
                row.Source = token;
                row.ConnectionId = null;
                row.UpdatedAt = now;
                row.LastSeenAt = now;
            }
        }

        foreach (var row in rows.Where(r => r.EntityId != primary && !listed.Contains(r.EntityId) &&
                                            db.EntityScope.Allows(r.EntityId) &&
                                            AssetContextSources.MayOverwrite(r.Source, token) &&
                                            !AssetContextSources.IsPeerOf(r.Source, token)))
            db.HostApplicationLinks.Remove(row);
    }

    /// <summary>
    /// What a <c>PATCH</c> body's pair asks of a stored host (D1.3): nothing when it names none or the pair the host holds,
    /// or a pair to bind onto a host that holds none — once, and never a provider an importer writes. Any other pair, or
    /// clearing one, is 400 <c>identity_immutable</c>.
    /// </summary>
    private static (string Provider, string Id)? Binding(Host host, SystemicExternalIdentity.Requested identity)
    {
        var empty = string.IsNullOrEmpty(host.ExternalProvider) && string.IsNullOrEmpty(host.ExternalId);
        if (!identity.Given || (empty ? identity.Provider is null : identity.Matches(host.ExternalProvider, host.ExternalId)))
            return null;
        if (!empty || identity.Provider is null)
            throw new SystemicRequestException(400, "identity_immutable",
                "A host's external identity is set once, when it has none, and never changed through this API. " +
                "Nothing was written.");
        SystemicExternalIdentity.RefuseReserved(identity.Provider);
        return (identity.Provider, identity.Id!);
    }

    /// <summary>Who holds a pair: whether any host does, in or out of the scope, and the first the caller may see.</summary>
    private readonly record struct Holder(bool Found, int? VisibleId);

    /// <summary>
    /// The holders of a pair across the whole store — uniqueness is not a per-scope rule — read as ids only, through the
    /// one narrow query that lifts the scope filter; which of them the caller may see is then asked of the scoped set.
    /// Hosts may already repeat a pair, so no unique index holds one host per pair: every write naming a pair runs this
    /// under <see cref="IExternalIdentityLock"/>, and a token's pair is written only to the host's own record.
    /// </summary>
    private static async Task<Holder> FindHolderAsync(AuditableContext db, string provider, string externalId)
    {
        var holders = await HoldersAsync(db.HostExternalIds.IgnoreQueryFilters().AsNoTracking(),
            db.Hosts.IgnoreQueryFilters().AsNoTracking(), provider, externalId);
        if (holders.Count == 0) return new Holder(false, null);
        var visible = await db.Hosts.AsNoTracking().Where(h => holders.Contains(h.Id)).Select(h => h.Id).ToListAsync();
        var first = holders.FirstOrDefault(visible.Contains);
        return new Holder(true, first == 0 ? null : first);
    }

    /// <summary>
    /// The hosts holding the pair in <paramref name="identities"/> (the scanner chain's rows, first) or on their own
    /// record, lowest id first. Both stores compare without regard to case (<c>utf8mb4_unicode_ci</c>) through the index;
    /// a register's id is exact, so the byte-for-byte equal ones are kept here, as entities compare.
    /// </summary>
    private static async Task<List<int>> HoldersAsync(IQueryable<HostExternalId> identities, IQueryable<Host> hostRecords,
        string provider, string externalId)
    {
        var rows = await identities.Where(x => x.Provider == provider && x.ExternalId == externalId).OrderBy(x => x.Id)
            .Select(x => new { x.HostId, x.Provider, x.ExternalId }).ToListAsync();
        var records = await hostRecords.Where(h => h.ExternalProvider == provider && h.ExternalId == externalId)
            .OrderBy(h => h.Id).Select(h => new { h.Id, h.ExternalProvider, h.ExternalId }).ToListAsync();
        return rows.Where(r => Exact(r.Provider, r.ExternalId)).Select(r => r.HostId)
            .Concat(records.Where(r => Exact(r.ExternalProvider, r.ExternalId)).Select(r => r.Id))
            .Distinct().ToList();

        bool Exact(string? p, string? i) =>
            string.Equals(p, provider, StringComparison.Ordinal) && string.Equals(i, externalId, StringComparison.Ordinal);
    }

    private static SystemicRequestException AlreadyExists(int? visibleId) =>
        new(409, "already_exists", "A host already has this external identity. Nothing was written.", id: visibleId);

    private sealed record ChainMatch(int HostId, string Field, string Label);

    private sealed record ChainRow(int Id, string? Mac, string? Fqdn, string? HostName, string? Ip, string? Provider,
        string? ExternalId);

    /// <summary>
    /// The identity chain on create (D1.6), in the Jira import's order — MAC, FQDN, host name only when one host has it,
    /// IP — among the caller's hosts only (the scoped set: a host outside the scope never matches, so the answer reveals
    /// nothing beyond it). A host the same register knows by another id is another of its objects on a recycled address,
    /// never a match (the scanner chain's rule). MACs compare without separators or case, names and FQDNs without case.
    /// </summary>
    private static async Task<ChainMatch?> ChainMatchAsync(AuditableContext db, Host incoming, string? provider,
        string? externalId)
    {
        var mac = MacKey(incoming.MacAddress);
        var fqdn = incoming.Fqdn?.ToLowerInvariant();
        var name = incoming.HostName?.ToLowerInvariant();
        var ip = incoming.Ip;

        var rows = await db.Hosts.AsNoTracking()
            .Where(h => (mac != null && h.MacAddress != null &&
                         h.MacAddress.Replace(":", "").Replace("-", "").Replace(".", "").Replace(" ", "").ToLower() == mac) ||
                        (fqdn != null && h.Fqdn != null && h.Fqdn.ToLower() == fqdn) ||
                        (name != null && h.HostName != null && h.HostName.ToLower() == name) ||
                        (ip != null && h.Ip == ip))
            .OrderBy(h => h.Id)
            .Select(h => new ChainRow(h.Id, h.MacAddress, h.Fqdn, h.HostName, h.Ip, h.ExternalProvider, h.ExternalId))
            .ToListAsync();

        if (provider is not null && rows.Count > 0)
        {
            var ids = rows.Select(r => r.Id).ToList();
            var known = await db.HostExternalIds.AsNoTracking().Where(x => ids.Contains(x.HostId) && x.Provider == provider)
                .Select(x => new { x.HostId, x.Provider, x.ExternalId }).ToListAsync();
            var others = rows.Where(r => Other(r.Provider, r.ExternalId)).Select(r => r.Id)
                .Concat(known.Where(k => Other(k.Provider, k.ExternalId)).Select(k => k.HostId)).ToHashSet();
            rows = rows.Where(r => !others.Contains(r.Id)).ToList();
        }

        if (mac is not null && rows.FirstOrDefault(r => MacKey(r.Mac) == mac) is { } byMac)
            return new ChainMatch(byMac.Id, "macAddress", "MAC address");
        if (fqdn is not null && rows.FirstOrDefault(r => string.Equals(r.Fqdn, fqdn, StringComparison.OrdinalIgnoreCase)) is { } byFqdn)
            return new ChainMatch(byFqdn.Id, "fqdn", "FQDN");
        if (name is not null && rows.Where(r => string.Equals(r.HostName, name, StringComparison.OrdinalIgnoreCase)).ToList()
                is [var byName])
            return new ChainMatch(byName.Id, "hostName", "host name");
        if (ip is not null && rows.FirstOrDefault(r => r.Ip == ip) is { } byIp)
            return new ChainMatch(byIp.Id, "ip", "IP address");
        return null;

        bool Other(string? p, string? i) =>
            string.Equals(p, provider, StringComparison.Ordinal) && i is not null &&
            !string.Equals(i, externalId, StringComparison.Ordinal);
    }

    /// <summary>A MAC as the chain compares it: lower case, without the separators importers write (<c>: - .</c> and space).</summary>
    private static string? MacKey(string? mac) =>
        string.IsNullOrWhiteSpace(mac)
            ? null
            : new string(mac.Where(c => c is not (':' or '-' or '.' or ' ')).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// 409 <c>field_owned_by_import</c> when the body would change the environment or the owner of a host an import that
    /// writes them holds (<see cref="ContextOwningImports"/>). The value it already holds is no change, so a register that
    /// echoes it is not refused.
    /// </summary>
    private static void RefuseImportOwned(SystemicBody fields, Host host)
    {
        if (!ContextOwningImports.Contains(host.ExternalProvider ?? "")) return;
        foreach (var (field, stored) in new[] { (EnvironmentField, host.Environment), (OwnerField, host.Owner) })
        {
            if (!fields.Has(field) || string.Equals(Context(fields, field), stored, StringComparison.Ordinal)) continue;
            throw new SystemicRequestException(409, "field_owned_by_import",
                $"The field '{field}' of this host is written by the {host.ExternalProvider} import on every run; change it " +
                "in the register that import reads. Nothing was written.");
        }
    }

    /// <summary>The environment or the owner a body names, null when it clears it (an empty string, as the other optional text).</summary>
    private static string? Context(SystemicBody fields, string field) =>
        Blank(fields.Text(field, field == EnvironmentField ? EnvironmentLength : OwnerLength, allowEmpty: true, singleLine: true));

    /// <summary>
    /// Copies the body's fields onto <paramref name="target"/>, validated (S77 D6): names and FQDN up to 255, the IP
    /// parsed, the MAC normalised, the comment up to the agent note length, the environment and the owner (T690) single-line
    /// within their columns. The entity goes to <paramref name="entity"/> when given, so the caller can check and stamp it
    /// against the stored host first.
    /// </summary>
    private static void Apply(SystemicBody fields, Host target, bool creating, Host? entity = null)
    {
        if (creating || fields.Has("hostName")) target.HostName = fields.Text("hostName", NameLength, required: true);
        if (fields.Has("ip")) target.Ip = Address(fields.Text("ip", NameLength, allowEmpty: true));
        if (fields.Has("fqdn")) target.Fqdn = Blank(fields.Text("fqdn", NameLength, allowEmpty: true));
        if (fields.Has("os")) target.Os = Blank(fields.Text("os", NameLength, allowEmpty: true));
        if (fields.Has("macAddress")) target.MacAddress = Mac(fields.Text("macAddress", NameLength, allowEmpty: true));
        if (fields.Has("comment")) target.Comment = Blank(fields.Text("comment", EntityEditLimits.NoteLength, allowEmpty: true));
        if (fields.Has(EnvironmentField)) target.Environment = Context(fields, EnvironmentField);
        if (fields.Has(OwnerField)) target.Owner = Context(fields, OwnerField);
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

    private async Task<SystemicHostDetail> DetailAsync(AuditableContext db, Host host, bool includeFindings)
    {
        SystemicFindingCounts? counts = null;
        if (includeFindings)
        {
            var open = (await hosts.GetVulnerabilitySummaryAsync(host.Id)).Open;
            counts = new SystemicFindingCounts(open.Critical, open.High, open.Medium, open.Low, open.None);
        }
        return Project(host, await LinkedAsync(db, host), counts, !includeFindings);
    }

    private static async Task<string> EtagAsync(AuditableContext db, Host host) =>
        Project(host, await LinkedAsync(db, host), null, false).Etag;

    /// <summary>The host's linked entities the caller may see beside its primary, as stored (T688).</summary>
    private static async Task<IReadOnlyList<int>> LinkedAsync(AuditableContext db, Host host) =>
        Visible(db, host.EntityId, await db.HostApplicationLinks.AsNoTracking().Where(l => l.HostId == host.Id)
            .Select(l => l.EntityId).ToListAsync());

    /// <summary>
    /// The linked entities a caller is shown (S82 D5): those its scope reaches, the primary left out (it leads the set), in
    /// ascending id order. A link outside the scope is neither listed nor hashed, so it moves no tag the caller holds.
    /// </summary>
    private static IReadOnlyList<int> Visible(NRDbContext db, int? primary, IEnumerable<int> linked) =>
        linked.Where(id => id != primary && db.EntityScope.Allows(id)).Distinct().Order().ToList();

    /// <summary>
    /// The DTO of one host, never its <c>properties</c>. The tag covers the host's own fields — summary (the external
    /// identity included, T682), comment and services — and the other entities the caller sees (T688), hashed only when
    /// there are any so a host without them keeps its tag; likewise the environment and the owner (T690), hashed only when
    /// either is set. Not the finding counts, which other records move.
    /// </summary>
    private static SystemicHostDetail Project(Host host, IReadOnlyList<int> linked, SystemicFindingCounts? findings,
        bool withheld)
    {
        var services = host.HostsServices.OrderBy(s => s.Id)
            .Select(s => new SystemicHostService(s.Id, s.Name, s.Protocol, s.Port)).ToList();
        object?[] exposed =
        [
            host.Id, host.HostName, host.Ip, host.Fqdn, host.Os, host.MacAddress, host.Status, host.Source, host.EntityId,
            host.ExternalProvider, host.ExternalId, host.RegistrationDate, host.LastVerificationDate, host.Comment, services
        ];
        if (linked.Count > 0) exposed = [.. exposed, linked];
        if (host.Environment is not null || host.Owner is not null) exposed = [.. exposed, new[] { host.Environment, host.Owner }];
        var etag = SystemicEtag.Compute(exposed);
        IReadOnlyList<int> entityIds = host.EntityId is { } primary ? [primary, .. linked] : linked;
        var summary = new SystemicHostSummary(host.Id, host.HostName, host.Ip, host.Fqdn, host.Os, host.MacAddress,
            host.Status, host.Source, host.Environment, host.Owner, host.EntityId, entityIds, host.ExternalProvider, host.ExternalId, host.RegistrationDate,
            host.LastVerificationDate, etag);
        return new SystemicHostDetail(summary, host.Comment, services, findings, withheld, etag);
    }
}
