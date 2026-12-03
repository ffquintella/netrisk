using Microsoft.Extensions.Configuration;
using ServerServices.Integrations.Connectors;

namespace ServerServices.Integrations.Adoption;

/// <summary>Which way an operation copies (connector spec S6 §8).</summary>
public enum ConnectorAdoptionDirection
{
    /// <summary><c>builtin</c> → <c>plugin</c>: the built-in rows are copied into the generic store.</summary>
    Adopt,

    /// <summary><c>plugin</c> → <c>builtin</c>: the generic state is copied back onto the built-in rows.</summary>
    Rollback
}

public enum ConnectorAdoptionOutcome
{
    /// <summary>Paused, drained, copied in one transaction and switched.</summary>
    Completed,

    /// <summary>The switch already named the target engine: nothing was paused, copied or moved.</summary>
    AlreadyDone,

    /// <summary>An interrupted run's copy had committed; only the switch was moved (<c>--resume</c>).</summary>
    SwitchOnly
}

/// <summary>What the operator asked for. <see cref="Actor"/> names every audit row the operation writes.</summary>
public sealed record ConnectorAdoptionRequest
{
    public required string Actor { get; init; }

    /// <summary>Continue from <c>paused</c>, the state an interrupted adoption or rollback leaves.</summary>
    public bool Resume { get; init; }

    /// <summary>How long to wait for running syncs; null takes <see cref="ConnectorAdoptionOptions.DrainTimeout"/>.</summary>
    public TimeSpan? DrainTimeout { get; init; }

    /// <summary>Rollback only: proceed although some connections exist only in the generic store (they stop syncing).</summary>
    public bool LeavePluginOnly { get; init; }
}

/// <summary>
/// The result of an adoption or a rollback: counts and connection ids, never a credential, so it is safe to print and log.
/// The audit rows of the copy share <see cref="CorrelationId"/> and carry <see cref="Actor"/>.
/// </summary>
public sealed record ConnectorAdoptionReport(
    string Kind,
    ConnectorAdoptionDirection Direction,
    ConnectorAdoptionOutcome Outcome,
    ConnectorEngine EngineBefore,
    ConnectorEngine EngineAfter,
    string Actor,
    string? CorrelationId,
    int Created,
    int Refreshed,
    int SecretsCopied,
    int CursorsCopied,
    IReadOnlyList<int> ConnectionIds,
    IReadOnlyList<int> PluginOnlyIds,
    IReadOnlyList<int> UnreadableSettingsIds,
    TimeSpan Drained)
{
    public override string ToString() =>
        $"{Direction} of {Kind} by {Actor}: {Outcome}; switch {ConnectorEngineRules.Text(EngineBefore)} -> " +
        $"{ConnectorEngineRules.Text(EngineAfter)}; {ConnectionIds.Count} connection(s) [{string.Join(", ", ConnectionIds)}], " +
        (Direction == ConnectorAdoptionDirection.Adopt
            ? $"{Created} created, {Refreshed} refreshed"
            : $"{Refreshed} restored to the built-in rows") +
        $", {SecretsCopied} secret(s) copied as stored, {CursorsCopied} cursor(s) " +
        $"converted; plugin-only [{string.Join(", ", PluginOnlyIds)}]; unreadable settings " +
        $"[{string.Join(", ", UnreadableSettingsIds)}]; drained in {Drained.TotalSeconds:0}s; correlation {CorrelationId ?? "-"}";
}

/// <summary>
/// The state of a kind's adoption. <see cref="Store"/> is the store holding the authoritative copy: the switch's value,
/// except while paused, when it is the side an interrupted operation last committed.
/// </summary>
public sealed record ConnectorAdoptionStatus(
    string Kind,
    ConnectorEngine Engine,
    ConnectorEngine Store,
    int BuiltinConnections,
    int BuiltinEnabled,
    int AdoptedConnections,
    int PluginOnlyConnections,
    int RunningSyncs,
    int QueuedSyncs);

/// <summary>The stable codes of a refused or failed adoption, rollback or abort.</summary>
public static class ConnectorAdoptionErrors
{
    public const string KindUnsupported = "connector_adoption_kind_unsupported";
    public const string PluginUnavailable = "connector_adoption_plugin_unavailable";
    public const string IdClash = "connector_adoption_id_clash";
    public const string NameClash = "connector_adoption_name_clash";
    public const string InProgress = "connector_adoption_in_progress";
    public const string NotPaused = "connector_adoption_not_paused";
    public const string DrainTimeout = "connector_adoption_drain_timeout";
    public const string PluginOnly = "connector_rollback_plugin_only_connections";

    /// <summary>Another operator moved the switch while this operation ran; the switch's own code, kept.</summary>
    public const string SwitchMoved = ConnectorEngineSwitchErrors.Moved;
}

public sealed class ConnectorAdoptionException(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>
/// The drain's bounds (S6 §8 step 3, O6.4). Default 30 minutes: long enough for a built-in run already exporting to finish,
/// short enough that a stuck run sends the operator back to <c>builtin</c> the same session. Configurable as
/// <c>Connectors:Adoption:DrainTimeoutMinutes</c> and <c>Connectors:Adoption:DrainPollSeconds</c>, per run by the command.
/// </summary>
public sealed class ConnectorAdoptionOptions
{
    public static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxDrainTimeout = TimeSpan.FromHours(6);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(5);

    public TimeSpan DrainTimeout { get; init; } = DefaultDrainTimeout;

    public TimeSpan PollInterval { get; init; } = DefaultPollInterval;

    public static ConnectorAdoptionOptions FromConfiguration(IConfiguration configuration)
    {
        var minutes = Number(configuration["Connectors:Adoption:DrainTimeoutMinutes"]);
        var seconds = Number(configuration["Connectors:Adoption:DrainPollSeconds"]);
        return new ConnectorAdoptionOptions
        {
            DrainTimeout = minutes is { } m ? ClampTimeout(TimeSpan.FromMinutes(m)) : DefaultDrainTimeout,
            PollInterval = seconds is > 0 and <= 300 ? TimeSpan.FromSeconds(seconds.Value) : DefaultPollInterval
        };
    }

    private static double? Number(string? text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out var value) && double.IsFinite(value)
            ? value
            : null;

    public static TimeSpan ClampTimeout(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value > MaxDrainTimeout ? MaxDrainTimeout : value;
}
