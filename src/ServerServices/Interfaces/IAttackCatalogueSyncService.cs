using Model.ExploitationSignals;

namespace ServerServices.Interfaces;

/// <summary>
/// The MITRE ATT&amp;CK Enterprise catalogue (S62, T466): the weekly download through <see cref="IOutboundHttpClient"/>
/// and the offline import of a local file. Both run the same reader, limits and integrity checks, write only by upsert,
/// never delete a row, and record every run — failures included — as feed <c>MitreAttack</c>.
/// </summary>
public interface IAttackCatalogueSyncService
{
    /// <summary>The master switch of the feeds and this feed's own switch (default off, S62 §12) are both on.</summary>
    bool Enabled { get; }

    /// <summary>Downloads and applies the configured bundle. Null, with no run recorded, when the feed is disabled.</summary>
    Task<ExploitationSignalSyncDto?> SyncAsync(CancellationToken ct = default);

    /// <summary>
    /// Applies a local bundle (<c>netrisk-console attack-catalogue import</c>): a regular file, not a link, at most the
    /// download's 128 MiB. <paramref name="expectedSha256"/> is checked when given; only here may an older version be
    /// applied, with <paramref name="allowDowngrade"/>. Runs whether or not the feed is enabled.
    /// </summary>
    Task<ExploitationSignalSyncDto> ImportFileAsync(string path, string? expectedSha256, bool allowDowngrade,
        CancellationToken ct = default);
}
