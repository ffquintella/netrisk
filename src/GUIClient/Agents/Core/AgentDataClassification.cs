using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using Model.Authentication;
using Model.DataCatalogue;
using Model.Entities;
using SharedServices.DataPolicy;

namespace GUIClient.Agents;

/// <summary>
/// Which data classes are withheld from agents (T362). Read on every call from the per-user encrypted settings store
/// (<see cref="SettingName"/>); absent means <see cref="Default"/>. Changed only from the Agents window by a user holding
/// <see cref="ChangePermission"/>. The store is a local file another process of the same OS user can rewrite (spec M64,
/// "same-user agent"), so a stored policy can only add to <see cref="Floor"/>, never go below it.
/// </summary>
public sealed class AgentExclusionPolicy
{
    public const string SettingName = "AgentExcludedDataClasses";

    /// <summary>
    /// The S52 permission of whoever catalogues personal data (the DPO's office), or the Admin role claim, and never the
    /// third line — the same audience that may write the data catalogue (S52 §7).
    /// </summary>
    public static AgentToolPermission ChangePermission { get; } =
        AgentToolPermission.Granted("data_catalogue_manage").And(AgentToolPermission.NotThirdLine);

    private AgentExclusionPolicy(IEnumerable<AgentDataClass> excluded) => Excluded = excluded.ToHashSet();

    /// <summary>
    /// The organisation-wide minimum (T359 review): sensitive personal data and children's data are withheld whatever the
    /// per-desktop setting says. A constant — NetRisk has no server-side DPO setting for it yet (follow-up in the spec).
    /// </summary>
    public static IReadOnlySet<AgentDataClass> Floor { get; } = new HashSet<AgentDataClass>
    {
        AgentDataClass.SensitivePersonalData, AgentDataClass.ChildrenData
    };

    public IReadOnlySet<AgentDataClass> Excluded { get; }

    /// <summary>With nothing excluded nothing is classified and nothing withheld — not even an unknown classification.</summary>
    public bool IsActive => Excluded.Count > 0;

    /// <summary>
    /// The default: sensitive personal data and children's data (the S52 categories the LGPD gives special treatment,
    /// art. 11 and art. 14) and anything at a security classification level marked sensitive (S46).
    /// </summary>
    public static AgentExclusionPolicy Default { get; } = new(new[]
    {
        AgentDataClass.SensitivePersonalData, AgentDataClass.ChildrenData, AgentDataClass.SensitiveClassification
    });

    /// <summary>Every class: what a stored value that cannot be read means (fails closed).</summary>
    public static AgentExclusionPolicy All { get; } = new(AgentDataClasses.All);

    /// <summary>Nothing excluded, below the floor: for tests that are not about T362 only — no stored value yields it.</summary>
    internal static AgentExclusionPolicy None { get; } = new(Array.Empty<AgentDataClass>());

    /// <summary>A policy the user chose: always the <see cref="Floor"/> plus <paramref name="excluded"/>.</summary>
    public static AgentExclusionPolicy Of(IEnumerable<AgentDataClass> excluded) => new(excluded.Concat(Floor));

    /// <summary>Whether an item holding <paramref name="classes"/> is withheld.</summary>
    public bool Excludes(IReadOnlySet<AgentDataClass> classes) => IsActive && classes.Overlaps(Excluded);

    /// <summary>
    /// The stored value: class names separated by commas, added to the <see cref="Floor"/>; only the empty string means
    /// "nothing beyond the floor". Absent (null) is the default. Anything else that does not parse — an unknown name, an
    /// empty entry such as <c>","</c> — makes the whole value unreadable, which excludes every class.
    /// </summary>
    public static AgentExclusionPolicy Parse(string? stored)
    {
        if (stored is null) return Default;
        if (stored.Length == 0) return Of(Array.Empty<AgentDataClass>());
        var classes = new HashSet<AgentDataClass>();
        foreach (var name in stored.Split(','))
        {
            if (!AgentDataClasses.TryParse(name.Trim(), out var dataClass)) return All;
            classes.Add(dataClass);
        }
        return Of(classes);
    }

    public string Serialize() =>
        string.Join(",", Excluded.OrderBy(c => c).Select(AgentDataClasses.NameOf));

    public override string ToString() => IsActive ? Serialize() : "(none)";
}

/// <summary>
/// What an item names that carries a classification: entities, hosts (through their entity), risks (their entity, their
/// chain — where the GUI's "Entity" association lands, S41 §5.4 — and flag 5) and an assessment (its entity).
/// </summary>
public sealed record AgentItemLinks(IReadOnlyList<int> Entities, IReadOnlyList<int> Hosts, IReadOnlyList<int>? Risks = null,
    int? Assessment = null)
{
    public static AgentItemLinks Nothing { get; } = new(Array.Empty<int>(), Array.Empty<int>());

    public IReadOnlyList<int> RiskIds => Risks ?? Array.Empty<int>();

    private static IReadOnlyList<int> Ids(params int?[] ids) =>
        ids.Where(id => id is > 0).Select(id => id!.Value).Distinct().ToArray();

    public static AgentItemLinks ForEntity(int? id) => new(Ids(id), Array.Empty<int>());

    /// <summary>
    /// A risk: its <c>EntityId</c> column and its chain. The GUI never sets <c>EntityId</c>: its "Entity" field writes
    /// <c>risk_to_entity</c>, which the server mirrors into the chain as a Legacy link (T359 review, blocker 1).
    /// </summary>
    public static AgentItemLinks ForRisk(Risk r) => new(Ids(r.EntityId), Array.Empty<int>(), new[] { r.Id });

    /// <summary>
    /// M101: a risk known by id and, where the record that names it carries one, its <c>EntityId</c> column — the shape of
    /// <see cref="ForRisk"/> for a governance row (a top risk, a flagged risk, a linked risk) that is not a <c>Risk</c>.
    /// </summary>
    public static AgentItemLinks ForRiskId(int riskId, int? entityId = null) =>
        new(Ids(entityId), Array.Empty<int>(), new[] { riskId });

    /// <summary>
    /// M101: an item whose classification cannot be established (a risk the register does not list to this user, a third
    /// party the register does not hold). It names an entity no map holds, so <c>ClassesOfAsync</c> answers every class
    /// and the item is withheld while a policy is active, and kept when none is (fail closed, S52 D4).
    /// </summary>
    public static AgentItemLinks Unclassifiable { get; } = new(new[] { 0 }, Array.Empty<int>());

    /// <summary>A finding: its application, its host's entity, and every risk it is associated with (and theirs).</summary>
    public static AgentItemLinks ForFinding(Vulnerability v) =>
        new(Ids(new[] { v.EntityId }.Concat((v.Risks ?? Array.Empty<Risk>()).Select(r => r.EntityId)).ToArray()),
            Ids(v.HostId), (v.Risks ?? Array.Empty<Risk>()).Select(r => r.Id).Distinct().ToArray());

    public static AgentItemLinks ForIncident(Incident i) =>
        new(Ids(i.EntityId, i.ImpactedEntityId, i.ReportEntityId), Array.Empty<int>());

    public static AgentItemLinks ForHost(Host h) => new(Ids(h.EntityId), Array.Empty<int>());

    public static AgentItemLinks ForAssessment(int assessmentId) =>
        new(Array.Empty<int>(), Array.Empty<int>(), null, assessmentId);

    /// <summary>A run: the entity or host it assessed, and its assessment's own entity.</summary>
    public static AgentItemLinks ForRun(AssessmentRun r) => new(Ids(r.EntityId), Ids(r.HostId), null, r.AssessmentId);
}

/// <summary>What a risk's chain points at: entities and hosts; <see cref="Redacted"/> when a host link was hidden.</summary>
public sealed record AgentRiskChainTargets(IReadOnlyList<int> Entities, IReadOnlyList<int> Hosts, bool Redacted)
{
    public static AgentRiskChainTargets Of(Model.Risks.Chain.RiskChainDto chain)
    {
        var links = (chain.Levels ?? new()).SelectMany(l => l.Links ?? new()).ToList();
        return new AgentRiskChainTargets(
            links.Where(l => l.EntityId is > 0).Select(l => l.EntityId!.Value).Distinct().ToArray(),
            links.Where(l => l.HostId is > 0).Select(l => l.HostId!.Value).Distinct().ToArray(),
            links.Any(l => l.IsRedacted || (l.EntityId is null && l.HostId is null)));
    }
}

/// <summary>
/// Where the classification comes from: the API, with the user's session, through the same ClientServices the GUI uses.
/// Every method throws when it cannot answer; the scope reads a failure as "unknown", which withholds (fails closed).
/// </summary>
public interface IAgentClassificationSource
{
    /// <summary>
    /// T677 (S81): what the classification reads of the entities <paramref name="query"/> names, always from the server.
    /// Null only when the server has no such route (an older one, 404): the scope then reads <see cref="EntitiesAsync"/>
    /// and <see cref="DataRecordsAsync"/>, as it did before the skeleton existed. Any other failure throws.
    /// </summary>
    Task<EntitySkeletonDto?> SkeletonAsync(EntitySkeletonQuery query, CancellationToken cancellationToken);

    /// <summary>The entity map: the client's cache, or the server when <paramref name="fresh"/> names why (S55).</summary>
    Task<IReadOnlyList<Entity>> EntitiesAsync(AgentFreshRead? fresh, CancellationToken cancellationToken);

    /// <summary>
    /// True only when <see cref="EntitiesAsync"/> is exactly <see cref="AgentFreshRead.EntityMapAsync"/>, and
    /// <see cref="SkeletonAsync"/> exactly <see cref="IEntitiesService.GetSkeletonFromServerAsync"/>, over that very
    /// <paramref name="entities"/> instance, so what a tool has just read through it, the same way, is what this source would
    /// have answered (<see cref="AgentClassificationScope.ReadEntitiesAsync"/>,
    /// <see cref="AgentClassificationScope.ReadSkeletonAsync"/>). Any other source answers false.
    /// </summary>
    bool ReadsEntitiesFrom(IEntitiesService entities) => false;

    /// <summary>The S52 catalogue of every data record (<c>GET /DataCatalogue/Records</c>).</summary>
    Task<IReadOnlyList<DataRecordSummaryDto>> DataRecordsAsync(CancellationToken cancellationToken);

    /// <summary>The ids of the risks carrying flag 5, declared or derived (<c>GET /RiskFlags/Flagged?flag=5</c>).</summary>
    Task<IReadOnlyCollection<int>> SensitiveDataRiskIdsAsync(CancellationToken cancellationToken);

    /// <summary>What one risk's chain links to (<c>GET /RiskChain/Risks/{id}</c>), the GUI's "Entity" field included.</summary>
    Task<AgentRiskChainTargets> RiskChainAsync(int riskId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Host>> HostsAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken);

    Task<IReadOnlyList<Assessment>> AssessmentsAsync(CancellationToken cancellationToken);
}

/// <summary>The production source: the GUI's own ClientServices instances.</summary>
public sealed class ClientServicesClassificationSource : IAgentClassificationSource
{
    private readonly IEntitiesService _entities;
    private readonly IDataCatalogueService _catalogue;
    private readonly IRiskFlagsService _flags;
    private readonly IHostsService _hosts;
    private readonly IAssessmentsService _assessments;
    private readonly IRiskChainService _chains;

    public ClientServicesClassificationSource(IEntitiesService entities, IDataCatalogueService catalogue,
        IRiskFlagsService flags, IHostsService hosts, IAssessmentsService assessments, IRiskChainService chains)
    {
        _chains = chains;
        _entities = entities;
        _catalogue = catalogue;
        _flags = flags;
        _hosts = hosts;
        _assessments = assessments;
    }

    public Task<EntitySkeletonDto?> SkeletonAsync(EntitySkeletonQuery query, CancellationToken cancellationToken) =>
        _entities.GetSkeletonFromServerAsync(query);

    public async Task<IReadOnlyList<Entity>> EntitiesAsync(AgentFreshRead? fresh, CancellationToken cancellationToken) =>
        await AgentFreshRead.EntityMapAsync(_entities, fresh) ?? throw new InvalidOperationException("no entity list");

    /// <summary>The same instance only: both entity reads above are its own.</summary>
    public bool ReadsEntitiesFrom(IEntitiesService entities) => ReferenceEquals(entities, _entities);

    public async Task<IReadOnlyList<DataRecordSummaryDto>> DataRecordsAsync(CancellationToken cancellationToken) =>
        await _catalogue.GetRecordsAsync() ?? throw new InvalidOperationException("no data catalogue");

    public async Task<IReadOnlyCollection<int>> SensitiveDataRiskIdsAsync(CancellationToken cancellationToken) =>
        ((await _flags.GetFlaggedAsync(RiskFlagCode.SensitiveData) ?? throw new InvalidOperationException("no flags"))
            .Where(f => f.Flags.Contains(RiskFlagCode.SensitiveData)).Select(f => f.RiskId).ToHashSet());

    /// <summary>
    /// The most ids one host lookup names. The server refuses a filter that expands to more than a hundred conditions
    /// (<c>SieveSyntaxTranslator.MaxConditions</c>, M81 review: a longer chain can overflow its stack), and every id of
    /// <c>id==1|2|…</c> is one; a refusal here would leave every host unknown and withhold the items that link to one.
    /// </summary>
    public const int HostLookupBatch = 100;

    public async Task<IReadOnlyList<Host>> HostsAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return Array.Empty<Host>();

        // The filtered list by id, as the findings screen reads the hosts of its page: always the API, never a cache. Kept
        // under the amended S55: an explicit mark, and the host cache is the whole host list (no lookup by id to switch to).
        var hosts = new List<Host>(ids.Count);
        foreach (var batch in ids.Distinct().Chunk(HostLookupBatch))
        {
            var filter = "id==" + string.Join("|", batch.Select(i => i.ToString(CultureInfo.InvariantCulture)));
            var (items, _) = await _hosts.GetFilteredAsync(batch.Length, 1, filter, null);
            hosts.AddRange(items ?? throw new InvalidOperationException("no hosts"));
        }

        return hosts;
    }

    public async Task<IReadOnlyList<Assessment>> AssessmentsAsync(CancellationToken cancellationToken) =>
        await _assessments.GetAssessmentsAsync() ?? throw new InvalidOperationException("no assessments");

    public async Task<AgentRiskChainTargets> RiskChainAsync(int riskId, CancellationToken cancellationToken) =>
        AgentRiskChainTargets.Of(await _chains.GetRiskChainAsync(riskId) ?? throw new InvalidOperationException("no chain"));
}

/// <summary>A source that answers nothing: every classified link reads as unknown.</summary>
public sealed class UnavailableClassificationSource : IAgentClassificationSource
{
    public static UnavailableClassificationSource Instance { get; } = new();

    private static Exception Unavailable() => new InvalidOperationException("no classification source");

    public Task<EntitySkeletonDto?> SkeletonAsync(EntitySkeletonQuery query, CancellationToken cancellationToken) => throw Unavailable();
    public Task<IReadOnlyList<Entity>> EntitiesAsync(AgentFreshRead? fresh, CancellationToken cancellationToken) => throw Unavailable();
    public Task<IReadOnlyList<DataRecordSummaryDto>> DataRecordsAsync(CancellationToken cancellationToken) => throw Unavailable();
    public Task<IReadOnlyCollection<int>> SensitiveDataRiskIdsAsync(CancellationToken cancellationToken) => throw Unavailable();
    public Task<IReadOnlyList<Host>> HostsAsync(IReadOnlyCollection<int> ids, CancellationToken cancellationToken) => throw Unavailable();
    public Task<IReadOnlyList<Assessment>> AssessmentsAsync(CancellationToken cancellationToken) => throw Unavailable();
    public Task<AgentRiskChainTargets> RiskChainAsync(int riskId, CancellationToken cancellationToken) => throw Unavailable();
}

/// <summary>What the dispatcher hands every call: where the classification comes from and the policy, read per call.</summary>
public sealed class AgentClassificationOptions
{
    public AgentClassificationOptions(IAgentClassificationSource source, Func<AgentExclusionPolicy> policy)
    {
        Source = source;
        Policy = policy;
    }

    public IAgentClassificationSource Source { get; }
    public Func<AgentExclusionPolicy> Policy { get; }

    /// <summary>
    /// What a dispatcher composed without a classification gets: the default policy over a source that answers nothing,
    /// so every item that names an entity, a host, a risk or an assessment is withheld. Forgetting to wire the source
    /// therefore withholds rather than leaks.
    /// </summary>
    public static AgentClassificationOptions Unconfigured { get; } =
        new(UnavailableClassificationSource.Instance, () => AgentExclusionPolicy.Default);

    /// <summary>Nothing excluded — the policy a user with the change permission may choose; used by tests not about T362.</summary>
    internal static AgentClassificationOptions Off { get; } =
        new(UnavailableClassificationSource.Instance, () => AgentExclusionPolicy.None);
}

/// <summary>
/// One call's view of the classification (T362): loads what it needs once, lazily, through the source, and answers
/// whether an item is withheld. Withheld items are counted in the call's <see cref="AgentWithholding"/>; a single item
/// asked for by id is refused with <see cref="AgentToolErrors.Withheld"/>. Every failure to classify withholds.
/// </summary>
public sealed class AgentClassificationScope
{
    private readonly IAgentClassificationSource _source;
    private readonly AgentWithholding _withheld;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>>? _entities;
    private bool _entitiesUnavailable;

    /// <summary>
    /// T677: the classes a closure established, for the ids it answers for and nothing else. Replaced whole, never changed.
    /// </summary>
    private IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>> _answered = new Dictionary<int, IReadOnlySet<AgentDataClass>>();
    private IReadOnlyCollection<int>? _flaggedRisks;
    private bool _flagsUnavailable;
    private readonly Dictionary<int, int?> _hostEntities = new();
    private readonly HashSet<int> _hostsUnavailable = new();
    private IReadOnlyDictionary<int, int?>? _assessmentEntities;
    private bool _assessmentsUnavailable;
    private readonly Dictionary<int, AgentRiskChainTargets?> _riskChains = new();

    /// <summary>How many risk chains one call reads at the same time (a search reads one per risk).</summary>
    public const int ParallelChainReads = 8;

    /// <param name="entityReads">How this scope reads the entity map: null, the client's cache (a read tool's call);
    /// otherwise the server, for the reason named (an edit call, or the step after the user's approval).</param>
    public AgentClassificationScope(AgentClassificationOptions options, AgentWithholding withheld, AgentFreshRead? entityReads)
    {
        _source = options.Source;
        _withheld = withheld;
        EntityReads = entityReads;
        try
        {
            Policy = options.Policy();
        }
        catch (Exception)
        {
            Policy = AgentExclusionPolicy.All; // an unreadable policy withholds every class
        }
    }

    public AgentExclusionPolicy Policy { get; }

    /// <summary>Null: the entity map comes from the client's cache. Otherwise why it comes from the server.</summary>
    public AgentFreshRead? EntityReads { get; }

    public bool IsActive => Policy.IsActive;

    /// <summary>The classes <paramref name="links"/> reach; <see cref="AgentDataClasses.All"/> when any cannot be told.</summary>
    public async Task<IReadOnlySet<AgentDataClass>> ClassesOfAsync(AgentItemLinks links, CancellationToken cancellationToken = default)
    {
        var classes = new HashSet<AgentDataClass>();
        var entityIds = links.Entities.ToList();
        var hostIds = links.Hosts.ToList();
        if (links.RiskIds.Count > 0)
        {
            var flagged = await FlaggedRisksAsync(cancellationToken).ConfigureAwait(false);
            if (flagged is null) return AgentDataClasses.All;
            await LoadRiskChainsAsync(links.RiskIds, cancellationToken).ConfigureAwait(false);
            foreach (var riskId in links.RiskIds)
            {
                if (flagged.Contains(riskId)) classes.UnionWith(AgentDataClasses.SensitiveDataFlag);
                // The chain carries the GUI's "Entity" association (Legacy links) and the declared links; a chain that
                // cannot be read, or hides a host from this user, cannot be classified.
                if (!_riskChains.TryGetValue(riskId, out var chain) || chain is null || chain.Redacted)
                    return AgentDataClasses.All;
                entityIds.AddRange(chain.Entities);
                hostIds.AddRange(chain.Hosts);
            }
        }

        if (links.Assessment is { } assessmentId)
        {
            var assessments = await AssessmentEntitiesAsync(cancellationToken).ConfigureAwait(false);
            if (assessments is null || !assessments.TryGetValue(assessmentId, out var assessmentEntity)) return AgentDataClasses.All;
            if (assessmentEntity is > 0) entityIds.Add(assessmentEntity.Value);
        }
        if (hostIds.Count > 0)
        {
            await LoadHostsAsync(hostIds, cancellationToken).ConfigureAwait(false);
            foreach (var hostId in hostIds.Distinct())
            {
                if (!_hostEntities.TryGetValue(hostId, out var hostEntity)) return AgentDataClasses.All;
                if (hostEntity is > 0) entityIds.Add(hostEntity.Value);
            }
        }

        if (entityIds.Count > 0)
        {
            var entities = await EntityClassesAsync(cancellationToken, asked: entityIds).ConfigureAwait(false);
            if (entities is null) return AgentDataClasses.All;
            foreach (var id in entityIds)
            {
                if (!entities.TryGetValue(id, out var entityClasses)) return AgentDataClasses.All; // a dangling link
                classes.UnionWith(entityClasses);
            }
        }
        return classes;
    }

    /// <summary>Whether the item is withheld under the policy. Never loads anything when the policy excludes nothing.</summary>
    public async Task<bool> IsExcludedAsync(AgentItemLinks links, CancellationToken cancellationToken = default) =>
        IsActive && Policy.Excludes(await ClassesOfAsync(links, cancellationToken).ConfigureAwait(false));

    /// <summary>The items that are not withheld, in order; each withheld one is counted, never named.</summary>
    public async Task<List<T>> KeepAsync<T>(IEnumerable<T> items, Func<T, AgentItemLinks> links,
        CancellationToken cancellationToken = default)
    {
        var list = items as IList<T> ?? items.ToList();
        if (!IsActive) return list.ToList();

        // Every risk chain of the list first (a few at a time), then the hosts of the whole list in one read.
        var allLinks = list.Select(links).ToList();
        var riskIds = allLinks.SelectMany(l => l.RiskIds).Distinct().ToList();
        if (riskIds.Count > 0) await LoadRiskChainsAsync(riskIds, cancellationToken).ConfigureAwait(false);
        var hostIds = allLinks.SelectMany(l => l.Hosts)
            .Concat(riskIds.SelectMany(id => _riskChains.TryGetValue(id, out var c) && c is not null ? c.Hosts : Array.Empty<int>()))
            .Distinct().ToList();
        if (hostIds.Count > 0) await LoadHostsAsync(hostIds, cancellationToken).ConfigureAwait(false);

        var kept = new List<T>(list.Count);
        foreach (var item in list)
        {
            if (await IsExcludedAsync(links(item), cancellationToken).ConfigureAwait(false)) _withheld.Add(AgentWithheldKind.Classified);
            else kept.Add(item);
        }
        return kept;
    }

    /// <summary>Refuses an item asked for by id when it is withheld: no data, no hint of which class.</summary>
    public async Task EnsureVisibleAsync(AgentItemLinks links, bool edit = false, CancellationToken cancellationToken = default)
    {
        if (!await IsExcludedAsync(links, cancellationToken).ConfigureAwait(false)) return;
        _withheld.Add(AgentWithheldKind.Classified);
        throw AgentToolErrors.WithheldError(edit);
    }

    /// <summary>Whether entity <paramref name="id"/> is withheld (for references inside a returned item).</summary>
    public Task<bool> IsEntityExcludedAsync(int id, CancellationToken cancellationToken = default) =>
        IsExcludedAsync(AgentItemLinks.ForEntity(id), cancellationToken);

    /// <summary>
    /// Every entity for the caller, read as <see cref="EntityReads"/> says (the cache, or the server), and classified from
    /// that same list when the policy is active, the source reads that very service the same way
    /// (<see cref="IAgentClassificationSource.ReadsEntitiesFrom"/>) and nothing was loaded or failed yet; otherwise the scope
    /// reads its own copy. One scope is one step: a check after the user's approval takes a new scope and a new read.
    /// </summary>
    public async Task<List<Entity>> ReadEntitiesAsync(IEntitiesService entities, CancellationToken cancellationToken = default)
    {
        var all = await AgentFreshRead.EntityMapAsync(entities, EntityReads).ConfigureAwait(false)
                  ?? throw AgentToolErrors.NoAnswerError();
        if (IsActive && _source.ReadsEntitiesFrom(entities))
            await EntityClassesAsync(cancellationToken, all).ConfigureAwait(false);
        return all;
    }

    /// <summary>
    /// T677, T678 (S81 §4): the skeleton for the caller, always from the server, and classified from that same answer as
    /// <see cref="ReadEntitiesAsync"/> does from its list. Null when the server has no such route (404), and only then: the
    /// caller reads the whole map instead. An answer this client cannot read fails the call; nothing is read into it.
    /// </summary>
    public async Task<EntitySkeletonDto?> ReadSkeletonAsync(IEntitiesService entities, EntitySkeletonQuery query,
        CancellationToken cancellationToken = default)
    {
        var skeleton = await entities.GetSkeletonFromServerAsync(query).ConfigureAwait(false);
        if (skeleton is null) return null;
        if (!skeleton.Answers(query)) throw AgentToolErrors.NoAnswerError();
        if (IsActive && _source.ReadsEntitiesFrom(entities))
            await AdoptAsync(skeleton, query, cancellationToken).ConfigureAwait(false);
        return skeleton;
    }

    /// <summary>
    /// T678: the rows of <paramref name="query"/>, from the skeleton or, on a server without it, from the whole map read and
    /// classified exactly as before (<see cref="ReadEntitiesAsync"/>). The map's rows may be more than a closure asks for.
    /// </summary>
    public async Task<IReadOnlyList<EntitySkeletonRow>> ReadEntityRowsAsync(IEntitiesService entities, EntitySkeletonQuery query,
        CancellationToken cancellationToken = default)
    {
        if (await ReadSkeletonAsync(entities, query, cancellationToken).ConfigureAwait(false) is { } skeleton) return skeleton.Rows;
        var all = await ReadEntitiesAsync(entities, cancellationToken).ConfigureAwait(false);
        return all.Select(e => new EntitySkeletonRow
        {
            Id = e.Id, ParentId = e.Parent, Type = e.DefinitionName, Status = e.Status, UpdatedAt = e.Updated,
            Name = e.EntitiesProperties?.Where(p => p.Type == "name").MinBy(p => p.Id)?.Value
        }).ToList();
    }

    /// <summary>
    /// Takes the classes of an answer the tool has just read, unless a whole reading was made, or failed, before it. Of a
    /// closure only the ids it answers for are taken; one asked for and not answered does not exist, which is a dangling link:
    /// every class, as on the whole map.
    /// </summary>
    private async Task AdoptAsync(EntitySkeletonDto skeleton, EntitySkeletonQuery query, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_entities is not null || _entitiesUnavailable) return;
            var classes = AgentEntityClassifier.Classify(skeleton);
            if (query.IsComplete)
            {
                _entities = classes;
                return;
            }

            var answered = new Dictionary<int, IReadOnlySet<AgentDataClass>>(_answered);
            foreach (var id in query.Ids!) answered[id] = AgentDataClasses.All;
            foreach (var id in skeleton.Answerable!) answered[id] = classes.GetValueOrDefault(id, AgentDataClasses.All);
            _answered = answered;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <param name="sharedRead">What <see cref="ReadEntitiesAsync"/> just read through the source's own service.</param>
    /// <param name="asked">
    /// The ids the caller will look up: answered from a closure when it answers for every one of them. With any other id among
    /// them the whole skeleton is read, never an answer from partial data.
    /// </param>
    private async Task<IReadOnlyDictionary<int, IReadOnlySet<AgentDataClass>>?> EntityClassesAsync(CancellationToken cancellationToken,
        IReadOnlyList<Entity>? sharedRead = null, IReadOnlyCollection<int>? asked = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_entities is not null || _entitiesUnavailable) return _entities;
            if (asked is not null && asked.All(_answered.ContainsKey)) return _answered;
            IReadOnlyList<Entity> entities;
            if (sharedRead is not null) entities = sharedRead;
            else
                try
                {
                    // T677 (S81): what the classification reads and nothing else; the whole map only on a server without it.
                    var query = EntitySkeletonQuery.Complete();
                    if (await _source.SkeletonAsync(query, cancellationToken).ConfigureAwait(false) is { } skeleton)
                    {
                        if (skeleton.Answers(query)) _entities = AgentEntityClassifier.Classify(skeleton);
                        else _entitiesUnavailable = true;
                        return _entities;
                    }
                    entities = await _source.EntitiesAsync(EntityReads, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _entitiesUnavailable = true;
                    return null;
                }

            IReadOnlyList<DataRecordSummaryDto>? records = null;
            if (entities.Any(e => e.DefinitionName == AgentEntityClassifier.DataRecordDefinition))
            {
                try
                {
                    records = await _source.DataRecordsAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    records = null; // a user who cannot read the catalogue: every data record is unknown
                }
            }
            _entities = AgentEntityClassifier.Classify(entities, records);
            return _entities;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyCollection<int>?> FlaggedRisksAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_flaggedRisks is not null || _flagsUnavailable) return _flaggedRisks;
            try
            {
                _flaggedRisks = await _source.SensitiveDataRiskIdsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _flagsUnavailable = true;
            }
            return _flaggedRisks;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyDictionary<int, int?>?> AssessmentEntitiesAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_assessmentEntities is not null || _assessmentsUnavailable) return _assessmentEntities;
            try
            {
                var assessments = await _source.AssessmentsAsync(cancellationToken).ConfigureAwait(false);
                _assessmentEntities = assessments.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First().EntityId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _assessmentsUnavailable = true;
            }
            return _assessmentEntities;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads the chains not read yet, <see cref="ParallelChainReads"/> at a time; a failed read is kept as unknown.</summary>
    private async Task LoadRiskChainsAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        List<int> missing;
        lock (_riskChains) missing = ids.Distinct().Where(id => !_riskChains.ContainsKey(id)).ToList();
        if (missing.Count == 0) return;
        using var limit = new SemaphoreSlim(ParallelChainReads);
        await Task.WhenAll(missing.Select(async id =>
        {
            await limit.WaitAsync(cancellationToken).ConfigureAwait(false);
            AgentRiskChainTargets? chain;
            try
            {
                chain = await _source.RiskChainAsync(id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                chain = null; // unknown: the risk is withheld
            }
            finally
            {
                limit.Release();
            }
            lock (_riskChains) _riskChains[id] = chain;
        })).ConfigureAwait(false);
    }

    private async Task LoadHostsAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var missing = ids.Where(id => !_hostEntities.ContainsKey(id) && !_hostsUnavailable.Contains(id)).Distinct().ToList();
            if (missing.Count == 0) return;
            try
            {
                foreach (var host in await _source.HostsAsync(missing, cancellationToken).ConfigureAwait(false))
                    if (missing.Contains(host.Id)) _hostEntities[host.Id] = host.EntityId;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // left out below: unknown
            }
            foreach (var id in missing.Where(id => !_hostEntities.ContainsKey(id))) _hostsUnavailable.Add(id);
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Who may see and change the policy in the Agents window.</summary>
public static class AgentExclusionPolicyAccess
{
    public static bool CanChange(AuthenticatedUserInfo? user) => AgentExclusionPolicy.ChangePermission.IsHeldBy(user);
}
