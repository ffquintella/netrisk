namespace DAL.Enums;

/// <summary>
/// The lifecycle of one plugin package that carries a manifest (S79 D2.1). <see cref="Approved"/> and
/// <see cref="PartiallyApproved"/> are <em>active</em>: the only states whose package the load gate loads. Stored as
/// <c>plugin_installations.state</c> with an explicit <c>int</c> conversion; the values are pinned by
/// <c>ck_plugin_installations_state</c> and must never be renumbered.
/// </summary>
public enum PluginInstallationState
{
    PendingApproval = 1,
    Approved = 2,
    PartiallyApproved = 3,
    Rejected = 4,
    Revoked = 5,
    BindingBroken = 6,
    Superseded = 7,
    Uninstalled = 8
}

/// <summary>The current decision on one requested capability (<c>plugin_capability_grants.decision</c>, S79 D2.11).</summary>
public enum PluginCapabilityDecision
{
    Pending = 1,
    Granted = 2,
    Denied = 3,
    Revoked = 4
}

/// <summary>One entry of the append-only approval trail (<c>plugin_grant_events.event</c>, S79 D2.11).</summary>
public enum PluginGrantEventKind
{
    Registered = 1,
    Granted = 2,
    Denied = 3,
    CarriedOver = 4,
    Rejected = 5,
    Revoked = 6,
    BindingBroken = 7,
    BindingRestored = 8,
    Superseded = 9,
    Uninstalled = 10,
    Enabled = 11,
    Disabled = 12,
    UnsignedAcknowledged = 13,
    HighRiskAcknowledged = 14
}

/// <summary>What a plugin asked the host's data reader for (<c>plugin_data_access_events.operation</c>, S79 D2.11, M93).</summary>
public enum PluginDataAccessOperation
{
    List = 1,
    Get = 2,
    CallerPermissions = 3,
    OutboundHttp = 4
}

/// <summary>How a plugin's data request ended (<c>plugin_data_access_events.outcome</c>, S79 D2.11, M93).</summary>
public enum PluginDataAccessOutcome
{
    Allowed = 1,
    DeniedGrant = 2,
    DeniedPermission = 3,
    DeniedFaceId = 4,
    BudgetExceeded = 5,
    Failed = 6
}
