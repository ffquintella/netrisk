namespace DAL.Enums;

/// <summary>
/// The per-kind connector engine switch (connector spec S6 §8): one <c>settings</c> row per connector kind,
/// <c>connector_engine_&lt;kind&gt;</c>, holding <c>builtin</c>, <c>paused</c> or <c>plugin</c>. Audited by prefix
/// (<c>GovernanceAuditInterceptor.AuditedSettingPrefixes</c>), so every flip names who made it (S6 O6.3).
/// </summary>
public static class ConnectorEngineSettingKeys
{
    public const string Prefix = "connector_engine_";

    public static string For(string kind) => Prefix + kind;
}
