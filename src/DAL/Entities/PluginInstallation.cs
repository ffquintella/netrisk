using System;
using System.Collections.Generic;
using DAL.Enums;

namespace DAL.Entities;

/// <summary>
/// One plugin package that carries a manifest, as the API saw it (S79 D2.11) — <c>plugin_installations</c>. The approval
/// is bound to <see cref="PackageSha256"/>, <see cref="ManifestSha256"/> and <see cref="SignatureThumbprint"/>: the load
/// gate recomputes all three on every pass and loads the package only while they match an active row. A package without
/// a manifest (a legacy plugin) has no row.
/// </summary>
public class PluginInstallation
{
    public int Id { get; set; }

    /// <summary>The manifest <c>id</c>: the stable key every grant is stored under.</summary>
    public string PluginKey { get; set; } = null!;

    public string PluginName { get; set; } = null!;

    public string PluginVersion { get; set; } = null!;

    /// <summary>The publisher the package <em>declares</em>; the verified signer is <see cref="SignatureThumbprint"/>.</summary>
    public string? Publisher { get; set; }

    public int ManifestSchema { get; set; }

    /// <summary>SHA-256 of the embedded resource's exact bytes, uppercase hex: what the administrator reviewed.</summary>
    public string ManifestSha256 { get; set; } = null!;

    /// <summary><c>PluginSyncDigest.Package</c> over the installation directory, uppercase hex.</summary>
    public string PackageSha256 { get; set; } = null!;

    /// <summary>The manifest as reviewed (at most 64 KiB).</summary>
    public string ManifestJson { get; set; } = null!;

    /// <summary>The signing certificate's SHA-256 thumbprint when the package was registered; null when unsigned.</summary>
    public string? SignatureThumbprint { get; set; }

    /// <summary>Whether the signature was from a publisher this installation trusts when the package was registered.</summary>
    public bool SignatureTrusted { get; set; }

    /// <summary>Whether the approving administrator acknowledged that the package is not signed by a trusted publisher.</summary>
    public bool UnsignedAcknowledged { get; set; }

    /// <summary>The directory name under the plugins root — a name, never a path.</summary>
    public string InstallDirectory { get; set; } = null!;

    /// <summary>
    /// Only an active installation can become <see cref="PluginInstallationState.BindingBroken"/>; "Verify again" restores
    /// the active state its grants describe (S79 D2.8), so the state before the break needs no column of its own.
    /// </summary>
    public PluginInstallationState State { get; set; }

    /// <summary>32 random bytes (hex) keying the caller pseudonym (S79 D3.5); carried over on upgrade.</summary>
    public string CallerSalt { get; set; } = null!;

    public int? DecidedById { get; set; }

    public DateTime? DecidedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public virtual User? DecidedBy { get; set; }

    public virtual ICollection<PluginCapabilityGrant> Grants { get; set; } = new List<PluginCapabilityGrant>();
}

/// <summary>The current decision on one capability one installation requested (S79 D2.11) — <c>plugin_capability_grants</c>.</summary>
public class PluginCapabilityGrant
{
    public int Id { get; set; }

    public int PluginInstallationId { get; set; }

    public string Capability { get; set; } = null!;

    /// <summary>The manifest's parameters, canonical JSON (sorted keys); null for a capability the host does not know.</summary>
    public string? RequestedParameters { get; set; }

    /// <summary>What was granted, canonical JSON, always ⊆ <see cref="RequestedParameters"/>; null unless granted.</summary>
    public string? GrantedParameters { get; set; }

    public bool Required { get; set; }

    public PluginCapabilityDecision Decision { get; set; }

    /// <summary>The grant of the previous installation this one was carried over from (an upgrade without a delta).</summary>
    public int? CarriedOverFromId { get; set; }

    public int? DecidedById { get; set; }

    public DateTime? DecidedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public virtual PluginInstallation PluginInstallation { get; set; } = null!;

    public virtual PluginCapabilityGrant? CarriedOverFrom { get; set; }

    public virtual User? DecidedBy { get; set; }
}

/// <summary>
/// One entry of a plugin's approval trail (S79 D2.11) — <c>plugin_grant_events</c>. Append-only: the application refuses
/// an update or a delete (<c>PluginGrantRecorder</c>) and so does the database (triggers <c>trg_plugin_grant_events_no_update</c>
/// and <c>…_no_delete</c>).
/// </summary>
public class PluginGrantEvent
{
    public long Id { get; set; }

    public int PluginInstallationId { get; set; }

    public string PluginKey { get; set; } = null!;

    public PluginGrantEventKind Event { get; set; }

    public string? Capability { get; set; }

    /// <summary>Canonical JSON of the parameters the event put in force; never a record, filter value or secret.</summary>
    public string? Parameters { get; set; }

    public int? ActorId { get; set; }

    /// <summary>The acting login, or <c>system</c> for the load gate.</summary>
    public string Actor { get; set; } = null!;

    public string? CorrelationId { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual PluginInstallation PluginInstallation { get; set; } = null!;

    public virtual User? ActorUser { get; set; }
}

/// <summary>
/// One plugin data read or outbound request (S79 D2.11, written from M93 on) — <c>plugin_data_access_events</c>.
/// Append-only like <see cref="PluginGrantEvent"/>. No record content, filter value or parameter is ever written.
/// </summary>
public class PluginDataAccessEvent
{
    public long Id { get; set; }

    public int PluginInstallationId { get; set; }

    public int? UserId { get; set; }

    public string Capability { get; set; } = null!;

    public PluginDataAccessOperation Operation { get; set; }

    public string? SourceId { get; set; }

    public int RowCount { get; set; }

    public PluginDataAccessOutcome Outcome { get; set; }

    public string? TargetHost { get; set; }

    public string? CorrelationId { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual PluginInstallation PluginInstallation { get; set; } = null!;

    public virtual User? User { get; set; }
}
