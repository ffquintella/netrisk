using Contracts.Connectors;
using DAL.Entities;

namespace ServerServices.Integrations.Connectors;

/// <summary>
/// The seam between the generic engine and one connector run (S4 §4). The engine decides whether and as which log row a
/// connection runs; the executor builds the context and sink (T9), calls the plugin, and reports the host's counts.
/// </summary>
public interface IConnectorRunExecutor
{
    /// <summary>
    /// A run-level failure throws. Only a <see cref="ConnectorRunFailedException"/> message (already redacted) is stored;
    /// any other exception is stored as its type name.
    /// </summary>
    Task<ConnectorRunResult> ExecuteAsync(ConnectorRunRequest request, CancellationToken ct);
}

/// <summary>One run handed to the executor. <c>Connection</c> is untracked, read at the run's start (S6 §4 config guard).</summary>
public sealed record ConnectorRunRequest(
    IntegrationConnection Connection,
    INetriskIntegrationConnectorPlugin Plugin,
    ConnectorRunMode Mode,
    IntegrationSyncRun Run,
    DateTime RunStartedUtc);

/// <summary>What one run wrote, counted by the host (S2 §2.6): the plugin reports only what it received.</summary>
public sealed class ConnectorRunResult
{
    public int AssetsReceived { get; init; }
    public int FindingsReceived { get; init; }
    public int Created { get; init; }
    public int Updated { get; init; }
    public int Closed { get; init; }

    /// <summary>Records the host failed to write; the run is then partial.</summary>
    public int Failed { get; init; }

    /// <summary>Records dropped with a <c>skipped</c> warning (S2 §2.6); the run is then partial.</summary>
    public int Skipped { get; init; }

    /// <summary>Hosts the asset step created and refreshed; part of <see cref="Created"/> and <see cref="Updated"/>.</summary>
    public int HostsCreated { get; init; }

    public int HostsUpdated { get; init; }

    /// <summary>Hosts a tag rule attributed (a new or unassigned host) or moved under its restamp policy.</summary>
    public int HostsAssignedByRule { get; init; }

    public int HostsReassignedByRule { get; init; }

    /// <summary>Score readings opened or extended (<c>vendor_scores</c>).</summary>
    public int ScoresWritten { get; init; }
}

/// <summary>
/// A run-level failure whose message the executor has already redacted with the connection's secrets. <see cref="Partial"/>
/// is what the run wrote before it failed (assets are applied per batch, a committed step stays), so the sync log can
/// count it as the built-in connector did; null when the run failed before the connector was called.
/// </summary>
public class ConnectorRunFailedException(string redactedMessage, ConnectorRunResult? partial = null) : Exception(redactedMessage)
{
    public ConnectorRunResult? Partial { get; } = partial;
}
