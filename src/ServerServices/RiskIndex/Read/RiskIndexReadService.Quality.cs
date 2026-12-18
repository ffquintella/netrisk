using System.Globalization;
using DAL.Context;
using DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Model.RiskIndex;
using ServerServices.RiskIndex.Closure;
using ServerServices.RiskIndex.Engine;

namespace ServerServices.RiskIndex.Read;

public sealed partial class RiskIndexReadService
{
    // ------------------------------------------------------------------------------------------------------------------
    // Data quality (S40 §5.12; S39 §8.5–§8.6) — always visible beside the index, never in it
    // ------------------------------------------------------------------------------------------------------------------

    public async Task<RiskIndexQualityDto> GetQualityAsync(string? node, DateOnly? date, RiskIndexCaller caller,
        CancellationToken ct = default)
    {
        await EnsureNotInShadowAsync(caller, ct);
        var day = await ResolveDayAsync(date, ct);
        var resolved = await ResolveNodeAsync(ParseKey(node), day, ct);
        return await cache.GetOrCreateAsync(CacheKey("quality", resolved, day, caller), RiskIndexReadCache.SnapshotTimeToLive,
            async () =>
            {
                // The counts need the node's visible object rows and their stored readings — one derived computation, under
                // one slot of the budget; coverage and freshness are the overview's own.
                var (composition, readings) = await budget.RunAsync(caller.UserId, async token =>
                {
                    await using var db = dalService.GetContext();
                    var composed = await ComposeWithinAsync(db, resolved, day, token);
                    return (composed, await ReadingsAsync(db, day, composed.Rows, token));
                }, ct);
                var values = resolved.Official
                    ? await ValuesAsync(resolved, day, caller, ct)
                    : DerivedValues(composition, day.P, DateTime.UtcNow);
                var organization = resolved is { Official: true, IsRoot: true, Key.HasFilters: false };
                return QualityOf(values, composition.Rows, day.Map, day.P, StaleSources(readings, day.P), organization,
                    day.Profile.Mode);
            });
    }

    /// <summary>
    /// The pure half of <see cref="GetQualityAsync"/>. Unassigned is the share of hosts and applications attributed to no
    /// entity of the map (the "u" node, S39 §8.5); default criticality the share of every object of the node; both by the
    /// object's weight. The tree counts come from the organization's stored data-quality chip, at the root only.
    /// </summary>
    internal static RiskIndexQualityDto QualityOf(NodeValues values, IReadOnlyList<RiskIndexObjectRow> rows, EntityMap map,
        RiskIndexParameters p, IReadOnlyList<RiskIndexStaleSourceDto> staleSources, bool organization,
        RiskIndexMode mode = RiskIndexMode.Interim)
    {
        var summary = Quality(values, p);

        var assets = rows.Where(r => r.Category is RiskIndexCategory.Exp or RiskIndexCategory.Gov &&
                                     r.Key.Kind is RiskIndexObjectKind.Host or RiskIndexObjectKind.Application or
                                         RiskIndexObjectKind.UnassignedGroup)
            .DistinctBy(r => r.Key).ToList();
        var unassigned = Share(assets, r => !r.Attribution.Any(map.Contains));

        var objects = rows.DistinctBy(r => r.Key).ToList();
        var defaults = Share(objects, r => string.Equals(r.CriticalitySource, RiskIndexQualityFilters.DefaultCriticalitySource,
            StringComparison.Ordinal));

        var presumedCritical = rows.Where(r => r.State == RiskIndexObjectState.Presumed &&
                                                r.Criticality >= RiskIndexQualityFilters.CriticalFrom)
            .Select(r => r.Key).Distinct().Count();
        var residualAboveInherent = rows.Count(r => r.Category == RiskIndexCategory.Reg &&
                                                    r.ScenarioInputs is { ResidualAboveInherent: true });

        var stored = organization
            ? values.Chips.FirstOrDefault(c => c.Key == RiskIndexChipKeys.DataQuality)?.Args
            : null;

        // M40's evidence confidence (S39 §15.1, §17; S40 §5.11; T287): beside the quality, never in it — full mode only.
        RiskIndexEvidenceConfidenceDto? confidence = null;
        if (mode == RiskIndexMode.Full)
        {
            var scenarios = rows.Where(r => r.Key.Kind == RiskIndexObjectKind.Scenario && r.ScenarioInputs is not null)
                .DistinctBy(r => r.Key).Select(r => r.ScenarioInputs!.EvidenceConfidence).ToList();
            confidence = new RiskIndexEvidenceConfidenceDto(
                scenarios.Count(c => c == (int)EvidenceConfidence.Confirmed),
                scenarios.Count(c => c == (int)EvidenceConfidence.Indicative),
                scenarios.Count(c => c == (int)EvidenceConfidence.Hypothesis),
                scenarios.Count(c => c is null or < 1 or > 3));
        }

        return new RiskIndexQualityDto(summary.Coverage, summary.Freshness, summary.Quality, summary.QualityBandKey, unassigned,
            unassigned > p.UnassignedThreshold, defaults, staleSources, presumedCritical, Count(stored, "divergent_links"),
            Count(stored, "orphan_applications"), null, null, Count(stored, "legacy_lifecycle_disagreements"),
            residualAboveInherent,
            confidence is null ? RiskIndexQualityFilters.EvidenceConfidenceRequiresM40 : RiskIndexQualityFilters.EvidenceConfidenceAvailable,
            confidence);

        static double Share(IReadOnlyList<RiskIndexObjectRow> population, Func<RiskIndexObjectRow, bool> predicate)
        {
            var total = population.Sum(r => r.Weight);
            return total > 0 ? population.Where(predicate).Sum(r => r.Weight) / total : 0;
        }

        static int? Count(IReadOnlyDictionary<string, string>? args, string name) =>
            args is not null && args.TryGetValue(name, out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                ? count
                : null;
    }

    /// <summary>
    /// "Fontes obsoletas" (S39 §8.6): an enabled source with readings in the node (one list per row), none current, dated
    /// by its freshest. A stale reading on a row a current reading keeps assessed is superseded (S39 §8.1; T623); a source
    /// with only such readings, or none, is not listed.
    /// </summary>
    internal static IReadOnlyList<RiskIndexStaleSourceDto> StaleSources(IEnumerable<IReadOnlyList<StoredFactor>> rows,
        RiskIndexParameters p)
    {
        var enabled = p.EnabledSources.ToHashSet(StringComparer.Ordinal);
        return rows.SelectMany(row => row.Select(f => (Reading: f, Superseded: row.Any(o => o.V >= 1))))
            .Where(r => r.Reading.Source is { Length: > 0 } source && enabled.Contains(source))
            .GroupBy(r => r.Reading.Source!, StringComparer.Ordinal)
            .Where(g => g.All(r => r.Reading.V < 1) && g.Any(r => !r.Superseded))
            .Select(g => new RiskIndexStaleSourceDto(g.Key, g.Max(r => r.Reading.ReadAt)))
            .OrderBy(s => s.SourceKey, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The stored factor readings of each visible (object, category) row of the node; hidden rows never enter.</summary>
    private static async Task<IReadOnlyList<IReadOnlyList<StoredFactor>>> ReadingsAsync(NRDbContext db, Day day,
        IReadOnlyList<RiskIndexObjectRow> rows, CancellationToken ct)
    {
        var keys = rows.Select(r => (r.Key, r.Category)).ToHashSet();
        var stored = await ObjectDaysOf(db, day, keys)
            .Select(o => new { o.ObjectKind, o.ObjectRef, o.Category, o.Factors })
            .ToListAsync(ct);
        return stored.Where(o => keys.Contains((new IcrObjectKey(o.ObjectKind, o.ObjectRef), o.Category)))
            .Select(o => (IReadOnlyList<StoredFactor>)(RiskIndexStoredJson.Deserialize<List<StoredFactor>>(o.Factors) ?? []))
            .ToList();
    }
}
