namespace DAL.Entities;

/// <summary>
/// Who wrote a CMDB-fed asset-context fact (M58, T291, S39 §3.2 CMDB-INET / CMDB-REL): <c>hosts.internet_facing_source</c>
/// and <c>host_application_links.source</c>. Ranked like <see cref="CriticalitySources"/>: a person's statement (manual)
/// outranks a register's (cmdb, systemic-api, alike since T688), so no import or token overwrites what somebody set by hand;
/// an unknown or null writer ranks 0. A token may claim an import's link; the import leaves a token's (<see cref="IsPeerOf"/>).
/// </summary>
public static class AssetContextSources
{
    /// <summary>A person, through the hosts API. No import moves it.</summary>
    public const string Manual = "manual";

    /// <summary>A Jira Assets import.</summary>
    public const string Cmdb = "cmdb";

    /// <summary>
    /// An external register writing through the systemic API with a token (T688, S82 D5): a host's links beyond its
    /// primary entity. The same value as the <c>source</c> of a host that API creates.
    /// </summary>
    public const string SystemicApi = "systemic-api";

    /// <summary>Higher wins; an unknown or null source ranks 0, so any known writer may replace it.</summary>
    public static int Rank(string? source) => source switch
    {
        Manual => 2,
        Cmdb or SystemicApi => 1,
        _ => 0
    };

    /// <summary>Whether <paramref name="writer"/> may write a fact currently owned by <paramref name="stored"/>.</summary>
    public static bool MayOverwrite(string? stored, string writer) => Rank(writer) >= Rank(stored);

    /// <summary>
    /// Whether <paramref name="stored"/> is another known writer of <paramref name="writer"/>'s own rank: the Jira import
    /// meeting a token's link (T688). Such a row is left to the writer that owns it — claiming it would let a later run
    /// that no longer names the fact delete what the other register still states.
    /// </summary>
    public static bool IsPeerOf(string? stored, string writer) =>
        stored != writer && Rank(stored) > 0 && Rank(stored) == Rank(writer);
}
