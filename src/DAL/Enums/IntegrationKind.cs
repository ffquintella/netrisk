namespace DAL.Enums;

/// <summary>
/// Which integration a sync-log row belongs to (Track 4), persisted in
/// <c>integration_sync_logs.integration</c>.
///
/// One log table for every integration rather than one per provider: the operator question is
/// "what ran, and did it work", and answering it from four tables with four shapes means four
/// screens that drift apart.
/// </summary>
public enum IntegrationKind
{
    /// <summary>Issue-tracker push/pull (4.2).</summary>
    IssueTracker = 1,

    /// <summary>Trend Micro Vision One (4.4).</summary>
    TrendMicroVisionOne = 2,

    /// <summary>SecurityScorecard (4.5).</summary>
    SecurityScorecard = 3,

    /// <summary>SCIM provisioning (4.3.2).</summary>
    Scim = 4,

    /// <summary>Jira Service Management request and SLA mirror (4.6).</summary>
    JiraServiceManagement = 5,

    /// <summary>Jira Assets register import (4.6).</summary>
    JiraAssets = 6,

    /// <summary>Tenable Vulnerability Management (M56, T265–T268; S40 §6.8, §7.3, §9.4).</summary>
    Tenable = 7,

    /// <summary>The Consolidated Risk Index's daily snapshot (M53, T247; S40 §9.3): one row per run, with its counts.</summary>
    RiskIndex = 8,

    /// <summary>
    /// A plugin-supplied connector whose kind has no value of its own (connector spec S6 §5); the row's connection, in
    /// <c>integration_connections</c>, names the kind. <c>tenable-vm</c> keeps <see cref="Tenable"/>.
    /// </summary>
    Connector = 9
}
