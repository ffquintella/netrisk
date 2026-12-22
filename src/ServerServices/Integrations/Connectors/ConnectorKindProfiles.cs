using Contracts.Connectors;
using DAL.Enums;
using ServerServices.Integrations.Tenable;
using ServerServices.Interfaces;

namespace ServerServices.Integrations.Connectors;

/// <summary>Records one run's per-CVE signal values; returns how many findings changed.</summary>
public delegate Task<int> ConnectorSignalRecorder(IExploitationSignalsSyncService signals,
    IReadOnlyDictionary<string, double> valuesByCve, DateTime asOfUtc, CancellationToken ct);

/// <summary>A score kind a connector kind may report, as the host stores it.</summary>
public sealed record ConnectorScoreKind(VendorScoreSource Source, double ScaleMax);

/// <summary>
/// What the host knows about one connector kind (connector spec S2 §2.3, D6). The plugin declares none of this: a kind
/// it could name would let it write as, and close the findings of, another source.
/// </summary>
public sealed class ConnectorKindProfile
{
    public required string Kind { get; init; }

    /// <summary>The <c>integration_sync_logs.integration</c> and <c>vendor_entity_mappings.provider</c> value.</summary>
    public required IntegrationKind Integration { get; init; }

    /// <summary><c>hosts.external_provider</c> and <c>host_external_ids.provider</c>; not the kind.</summary>
    public required string IdentityProvider { get; init; }

    /// <summary><c>vulnerabilities.import_source</c>: the key findings are deduplicated and closed under.</summary>
    public required string ImportSource { get; init; }

    /// <summary>The <c>audit_logs.actor</c> of every host the asset step writes.</summary>
    public required string AuditActor { get; init; }

    /// <summary>The name a scan import is filed under (<c>"{Label} {connection} {date}"</c>).</summary>
    public required string Label { get; init; }

    /// <summary>The lifecycle justification of a closure that carries no reason of its own.</summary>
    public required string DefaultCloseReason { get; init; }

    /// <summary>The response cap a connection of this kind runs with unless configured (S2 §3).</summary>
    public long DefaultMaxResponseBytes { get; init; } = OutboundHttpRequest.DefaultMaxResponseBytes;

    /// <summary>Score kind (case-insensitive) → reading source; any other kind is a skipped warning.</summary>
    public IReadOnlyDictionary<string, ConnectorScoreKind> Scores { get; init; } =
        new Dictionary<string, ConnectorScoreKind>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Signal kind (case-insensitive) → how it is recorded; any other kind is a skipped warning.</summary>
    public IReadOnlyDictionary<string, ConnectorSignalRecorder> Signals { get; init; } =
        new Dictionary<string, ConnectorSignalRecorder>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>The host-side table of connector kinds (S2 §2.3). A kind not listed here is refused.</summary>
public static class ConnectorKindProfiles
{
    /// <summary><c>tenable-vm</c>: the built-in connector's provider, import source, actor and readings, for parity (S4 §8).</summary>
    public static readonly ConnectorKindProfile TenableVm = new()
    {
        Kind = ConnectorIntegrationKinds.TenableVm,
        Integration = IntegrationKind.Tenable,
        IdentityProvider = TenableService.ProviderName,
        ImportSource = TenableNormalizer.ImporterName,
        AuditActor = TenableService.ImportAuditActor,
        Label = TenableClient.ProviderLabel,
        DefaultCloseReason = "Reported as fixed by Tenable Vulnerability Management.",
        DefaultMaxResponseBytes = TenableClient.ChunkMaxBytes,
        Scores = new Dictionary<string, ConnectorScoreKind>(StringComparer.OrdinalIgnoreCase)
        {
            ["aes"] = new(VendorScoreSource.TenableAes, 1000),
            ["acr"] = new(VendorScoreSource.TenableAcr, 10)
        },
        Signals = new Dictionary<string, ConnectorSignalRecorder>(StringComparer.OrdinalIgnoreCase)
        {
            [ExploitSignalKinds.Epss] = (signals, values, asOf, ct) => signals.RecordTenableEpssAsync(values, asOf, ct)
        }
    };

    private static readonly Dictionary<string, ConnectorKindProfile> ByKind =
        new(StringComparer.Ordinal) { [TenableVm.Kind] = TenableVm };

    /// <summary>Every kind the host knows; their identity providers are reserved (<see cref="ReservedExternalProviders"/>).</summary>
    public static IEnumerable<ConnectorKindProfile> All => ByKind.Values;

    /// <summary>The profile of <paramref name="kind"/> (exact, ordinal), or null when the host does not know it.</summary>
    public static ConnectorKindProfile? Find(string? kind) =>
        kind is not null && ByKind.TryGetValue(kind, out var profile) ? profile : null;
}
