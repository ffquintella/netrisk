using DAL.Context;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.RiskIndex;
using ServerServices.Integrations.Tenable;
using static Model.RiskIndex.RiskIndexReferenceIndicatorKeys;
using Reader = ServerServices.RiskIndex.Read.RiskIndexReferenceIndicatorReader;

namespace ServerServices.RiskIndex.Read;

public sealed partial class RiskIndexReadService
{
    // ------------------------------------------------------------------------------------------------------------------
    // The reference indicators beside the index (S61 §5.1–§5.2; M71, T448, T449)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The windows of an indicator's history, in days (S61 §5.2).</summary>
    public static readonly IReadOnlyList<int> IndicatorWindows = [30, 90, 365];

    /// <summary>
    /// The node a caller may read reference indicators at (S40 §5.2.4, §11.3): the organization with global scope only, or
    /// an entity the scope allows. Null when the caller sees none there — the answer is then empty, never a 403.
    /// </summary>
    internal sealed record IndicatorNode(int? EntityId)
    {
        public bool IsOrganization => EntityId is null;

        /// <summary>A tenant reading belongs to the node of its connection's entity; the organization holds every one.</summary>
        public bool HoldsTenant(int? connectionEntity) => IsOrganization || connectionEntity == EntityId;

        /// <summary>An asset group's reading belongs to the node of its own entity (the mapping's); with none, the organization's.</summary>
        public bool HoldsGroup(int? readingEntity) => readingEntity == EntityId;
    }

    /// <summary>The pure half of the node rule: intersections, "Unassigned" and "my scope" carry no vendor reading.</summary>
    internal static IndicatorNode? IndicatorNodeOf(RiskIndexNodeKey key, DAL.Context.EntityScope scope)
    {
        if (key.IsScopeRoot || key.Unassigned || key.HasFilters) return null;
        if (key.EntityId is not { } id) return scope.IsUnrestricted ? new IndicatorNode((int?)null) : null;
        return scope.Allows(id) ? new IndicatorNode(id) : null;
    }

    /// <summary>A configured source of one indicator: the connection, its own table's id, name and entity.</summary>
    internal sealed record IndicatorSource(string Key, VendorScoreSource? Source, int ConnectionId, string ConnectionName,
        int? EntityId);

    /// <summary>
    /// Every configured source (S61 §5.1): enabled Vision One connections syncing posture (CRI, adoption, asset groups) or the
    /// Workbench, enabled Tenable connections (the CES once a reading exists — nothing collects it yet) and enabled
    /// SecurityScorecard connections. Connections are global configuration; the node rule places them.
    /// </summary>
    private static async Task<List<IndicatorSource>> IndicatorSourcesAsync(NRDbContext db, CancellationToken ct)
    {
        var sources = new List<IndicatorSource>();

        var v1 = await db.TrendMicroConnections.AsNoTracking().Where(c => c.Enabled).OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.EntityId, c.SyncPosture, c.SyncWorkbenchAlerts })
            .ToListAsync(ct);
        foreach (var c in v1)
        {
            if (c.SyncPosture)
            {
                sources.Add(new IndicatorSource(V1Cri, VendorScoreSource.V1Cri, c.Id, c.Name, c.EntityId));
                sources.Add(new IndicatorSource(V1AssetGroup, VendorScoreSource.V1AssetGroup, c.Id, c.Name, c.EntityId));
                sources.Add(new IndicatorSource(V1SecurityConfig, VendorScoreSource.V1SecurityConfig, c.Id, c.Name, c.EntityId));
            }

            if (c.SyncWorkbenchAlerts)
                sources.Add(new IndicatorSource(V1AttackIntensity, VendorScoreSource.V1AttackIntensity, c.Id, c.Name, c.EntityId));
        }

        foreach (var c in (await TenableConnectionStore.ListAsync(db, ct)).Where(c => c.Enabled))
            sources.Add(new IndicatorSource(TenableCes, VendorScoreSource.TenableCes, c.Id, c.Name ?? "", c.EntityId));

        var ssc = await db.SecurityScorecardConnections.AsNoTracking().Where(c => c.Enabled).OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.EntityId })
            .ToListAsync(ct);
        sources.AddRange(ssc.Select(c => new IndicatorSource(SscRating, null, c.Id, c.Name, c.EntityId)));

        return sources;
    }

    /// <summary>One stored vendor reading, without anything the response must not carry.</summary>
    private sealed record IndicatorRow(VendorScoreSource Source, int ConnectionId, VendorScoreObjectKind Kind, string? Ref,
        int? EntityId, double Value, double ScaleMax, string? Level, string? Details, DateTime FirstUtc, DateTime LastUtc);

    /// <summary>
    /// The vendor readings of <paramref name="sources"/> that started before <paramref name="endUtc"/> and, when given, last
    /// reached <paramref name="sinceUtc"/>. Read under the caller's scope filter (S40 §7.4), and by each provider's own ids:
    /// a Vision One and a Tenable connection may share an id.
    /// </summary>
    private static async Task<List<IndicatorRow>> IndicatorRowsAsync(NRDbContext db, IReadOnlyCollection<IndicatorSource> sources,
        DateTime endUtc, DateTime? sinceUtc, CancellationToken ct)
    {
        var rows = new List<IndicatorRow>();
        foreach (var group in sources.Where(s => s.Source is not null).GroupBy(s => s.Source!.Value))
        {
            var source = group.Key;
            var ids = group.Select(s => s.ConnectionId).Distinct().ToList();
            var query = db.VendorScores.AsNoTracking()
                .Where(v => v.Source == source && ids.Contains(v.ConnectionId) && v.FirstCapturedAt < endUtc &&
                            (v.ObjectKind == VendorScoreObjectKind.Tenant || v.ObjectKind == VendorScoreObjectKind.AssetGroup));
            if (sinceUtc is { } since) query = query.Where(v => v.LastCapturedAt >= since);
            rows.AddRange(await query
                .Select(v => new IndicatorRow(v.Source, v.ConnectionId, v.ObjectKind, v.ExternalRef, v.EntityId, v.Value, v.ScaleMax,
                    v.Level, v.Details, v.FirstCapturedAt, v.LastCapturedAt))
                .ToListAsync(ct));
        }

        return rows;
    }

    /// <summary>The validity window <c>W</c> of an indicator's source in the profile in force (S40 §5.2.4); the default without one.</summary>
    private static async Task<RiskIndexParameters> ParametersInForceAsync(NRDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var profile = await db.RiskIndexProfiles.AsNoTracking()
            .Where(p => p.Status == RiskIndexProfileStatus.Active && (p.RetiredAt == null || p.RetiredAt > now))
            .OrderByDescending(p => p.EffectiveFrom).ThenByDescending(p => p.Id)
            .Select(p => p.Parameters)
            .FirstOrDefaultAsync(ct);
        return profile is null ? new RiskIndexParameters() : RiskIndexParametersJson.Deserialize(profile);
    }

    internal static int FreshnessDays(string key, RiskIndexParameters p)
    {
        var source = key switch
        {
            SscRating => RiskIndexSources.SscTotal,
            TenableCes => RiskIndexSources.TenableVm,
            _ => RiskIndexSources.V1SecurityConfiguration // the Vision One posture phase feeds V1-SCS and these readings alike
        };
        return p.FreshnessDays.TryGetValue(source, out var days) ? days : 7;
    }

    /// <summary>The scale when no reading says it: CRI and asset groups 0–100, adoption 0–1, SSC 0–100; a count has none.</summary>
    internal static double? DefaultScale(string key) => key switch
    {
        V1Cri or V1AssetGroup or SscRating => 100,
        V1SecurityConfig => 1,
        _ => null
    };

    private static double? Scale(string key, double stored) => stored > 0 ? stored : key == V1AttackIntensity ? null : DefaultScale(key);

    internal static IReadOnlyList<RiskIndexReferenceIndicatorPartDto> Parts(string key, string? details) => key switch
    {
        V1Cri => Reader.CriParts(details),
        V1SecurityConfig => Reader.SecurityConfigParts(details),
        V1AttackIntensity => Reader.AttackIntensityParts(details),
        V1AssetGroup => Reader.AssetGroupParts(details),
        _ => []
    };

    // --- GET /RiskIndex/Indicators ---------------------------------------------------------------------------------------

    public async Task<RiskIndexReferenceIndicatorsDto> GetIndicatorsAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default)
    {
        // On RiskIndexShadowRule.ExemptReads (S61 §5.1, P-1): passes in shadow; the response says so.
        await EnsureNotInShadowAsync(caller, ct);
        var at = IndicatorNodeOf(ParseKey(DefaultNode(node)), dalService.GetCurrentEntityScope());

        await using var db = dalService.GetContext();
        var publication = await PublicationStateAsync(db, ct);
        if (at is null) return new RiskIndexReferenceIndicatorsDto(publication, []);

        var now = DateTime.UtcNow;
        var end = date is { } d ? d.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : now;
        var asOf = end < now ? end : now;
        var p = await ParametersInForceAsync(db, ct);

        var sources = (await IndicatorSourcesAsync(db, ct))
            .Where(s => s.Key == V1AssetGroup || at.HoldsTenant(s.EntityId)).ToList();
        var rows = await IndicatorRowsAsync(db, sources, end, null, ct);

        var indicators = new List<RiskIndexReferenceIndicatorDto>();
        foreach (var key in All)
        foreach (var source in sources.Where(s => s.Key == key))
        {
            if (key == SscRating)
            {
                indicators.Add(await SscIndicatorAsync(db, source, end, asOf, FreshnessDays(key, p), ct));
                continue;
            }

            var own = rows.Where(r => r.Source == source.Source && r.ConnectionId == source.ConnectionId).ToList();
            if (key == V1AssetGroup)
            {
                // Each group's latest reading, at the node its own entity names (S40 §6.6), whatever the connection's is.
                foreach (var latest in own.Where(r => r.Kind == VendorScoreObjectKind.AssetGroup).GroupBy(r => r.Ref)
                             .Select(g => g.MaxBy(r => r.FirstUtc)!).Where(r => at.HoldsGroup(r.EntityId))
                             .OrderBy(r => r.Ref, StringComparer.Ordinal))
                    indicators.Add(Indicator(key, source, latest, latest.EntityId, asOf, FreshnessDays(key, p)));
                continue;
            }

            var reading = own.Where(r => r.Kind == VendorScoreObjectKind.Tenant).MaxBy(r => r.FirstUtc);
            // Nothing collects the Tenable CES yet: a connection without one has no such indicator rather than a "—".
            if (reading is null && key == TenableCes) continue;
            indicators.Add(Indicator(key, source, reading, source.EntityId, asOf, FreshnessDays(key, p)));
        }

        return new RiskIndexReferenceIndicatorsDto(publication, indicators);
    }

    /// <summary>One indicator from its latest reading, or the "configured, no reading yet" row (S61 §5.1).</summary>
    private static RiskIndexReferenceIndicatorDto Indicator(string key, IndicatorSource source, IndicatorRow? reading, int? entityId,
        DateTime asOf, int freshnessDays)
    {
        if (reading is null)
            return new RiskIndexReferenceIndicatorDto(key, null, DefaultScale(key), null, null, false, source.ConnectionId,
                source.ConnectionName, entityId, []);

        // A reading still current after the day asked for was current through its end.
        var readAt = reading.LastUtc < asOf ? reading.LastUtc : asOf.AddSeconds(-1);
        return new RiskIndexReferenceIndicatorDto(key, reading.Value, Scale(key, reading.ScaleMax), reading.Level, readAt,
            Reader.IsStale(readAt, asOf, freshnessDays), source.ConnectionId, source.ConnectionName, entityId,
            Parts(key, reading.Details));
    }

    /// <summary>The connection's latest overall SecurityScorecard rating and, as parts, the factors of the same capture.</summary>
    private static async Task<RiskIndexReferenceIndicatorDto> SscIndicatorAsync(NRDbContext db, IndicatorSource source, DateTime end,
        DateTime asOf, int freshnessDays, CancellationToken ct)
    {
        var overall = await db.SecurityScorecardFactors.AsNoTracking()
            .Where(f => f.ConnectionId == source.ConnectionId && f.IsOverall && f.CapturedAt < end)
            .OrderByDescending(f => f.CapturedAt).ThenByDescending(f => f.Id)
            .Select(f => new { f.Score, f.Grade, f.CapturedAt })
            .FirstOrDefaultAsync(ct);
        if (overall is null)
            return new RiskIndexReferenceIndicatorDto(SscRating, null, DefaultScale(SscRating), null, null, false,
                source.ConnectionId, source.ConnectionName, source.EntityId, []);

        var factors = await db.SecurityScorecardFactors.AsNoTracking()
            .Where(f => f.ConnectionId == source.ConnectionId && !f.IsOverall && f.CapturedAt == overall.CapturedAt)
            .OrderBy(f => f.FactorName)
            .Select(f => new { f.FactorName, f.Score, f.Grade })
            .ToListAsync(ct);

        return new RiskIndexReferenceIndicatorDto(SscRating, overall.Score, DefaultScale(SscRating), overall.Grade,
            overall.CapturedAt, Reader.IsStale(overall.CapturedAt, asOf, freshnessDays), source.ConnectionId,
            source.ConnectionName, source.EntityId,
            factors.Select(f => new RiskIndexReferenceIndicatorPartDto(f.FactorName, f.Score, f.Grade)).ToList());
    }

    // --- GET /RiskIndex/Indicators/History -------------------------------------------------------------------------------

    public async Task<RiskIndexReferenceIndicatorHistoryDto> GetIndicatorHistoryAsync(string? key, string? node, int days,
        int? connectionId, RiskIndexCaller caller, CancellationToken ct = default)
    {
        // On RiskIndexShadowRule.ExemptReads (S61 §5.1–§5.2, P-1): passes in shadow; the response says so.
        await EnsureNotInShadowAsync(caller, ct);
        if (key is null || !All.Contains(key, StringComparer.Ordinal))
            throw RiskIndexException.BadRequest(RiskIndexErrors.InvalidIndicator,
                "The indicator is one of " + string.Join(", ", All) + ".");
        if (!IndicatorWindows.Contains(days))
            throw RiskIndexException.BadRequest(RiskIndexErrors.UnsupportedWindow, "The window is 30, 90 or 365 days.");
        var at = IndicatorNodeOf(ParseKey(DefaultNode(node)), dalService.GetCurrentEntityScope());

        await using var db = dalService.GetContext();
        var publication = await PublicationStateAsync(db, ct);
        var empty = new RiskIndexReferenceIndicatorHistoryDto(key, DefaultScale(key), days, publication, []);
        if (at is null) return empty;

        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddDays(1 - days);
        var since = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var sources = (await IndicatorSourcesAsync(db, ct))
            .Where(s => s.Key == key && (connectionId is null || s.ConnectionId == connectionId) &&
                        (key == V1AssetGroup || at.HoldsTenant(s.EntityId)))
            .ToList();

        // Each candidate series: (its stretches, its scale). More than one is ambiguous; none is an empty answer.
        var series = new List<(IReadOnlyList<Reader.Segment> Segments, double? Scale)>();
        if (key == SscRating)
            foreach (var source in sources)
            {
                var captures = await db.SecurityScorecardFactors.AsNoTracking()
                    .Where(f => f.ConnectionId == source.ConnectionId && f.IsOverall && f.CapturedAt >= since && f.CapturedAt < end)
                    .Select(f => new { f.CapturedAt, f.Score, f.Grade })
                    .ToListAsync(ct);
                series.Add((captures.Select(c => new Reader.Segment(c.CapturedAt, c.CapturedAt, c.Score, c.Grade)).ToList(),
                    DefaultScale(key)));
            }
        else
        {
            var rows = await IndicatorRowsAsync(db, sources, end, since, ct);
            if (key == V1AssetGroup)
                series.AddRange(rows.Where(r => r.Kind == VendorScoreObjectKind.AssetGroup && at.HoldsGroup(r.EntityId))
                    .GroupBy(r => (r.ConnectionId, r.Ref))
                    .Select(g => (Stretches(g), Scale(key, g.MaxBy(r => r.FirstUtc)!.ScaleMax))));
            else
                foreach (var source in sources)
                {
                    var own = rows.Where(r => r.ConnectionId == source.ConnectionId && r.Kind == VendorScoreObjectKind.Tenant).ToList();
                    if (own.Count == 0 && key == TenableCes) continue;
                    series.Add((Stretches(own), own.Count == 0 ? DefaultScale(key) : Scale(key, own.MaxBy(r => r.FirstUtc)!.ScaleMax)));
                }
        }

        if (series.Count == 0) return empty;
        if (series.Count > 1)
            throw RiskIndexException.Conflict(RiskIndexErrors.IndicatorAmbiguous,
                "More than one series of this indicator reaches the node; name the connection.");

        var (segments, scale) = series[0];
        return new RiskIndexReferenceIndicatorHistoryDto(key, scale, days, publication, Reader.Expand(segments, from, to));

        static IReadOnlyList<Reader.Segment> Stretches(IEnumerable<IndicatorRow> rows) =>
            rows.Select(r => new Reader.Segment(r.FirstUtc, r.LastUtc, r.Value, r.Level)).ToList();
    }
}
