using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Secrets;

namespace GUIClient.Tools;

/// <summary>One value of the FerroGate registration panel: its label, and the text its copy button copies.</summary>
public sealed record FerroGateRegistrationRow(string Label, string Text);

/// <summary>
/// The FerroGate registration panel of the vault connection editor (S59 §4.6, T418), as plain data: when
/// it shows, which rows it lists and how a state reads. No Avalonia, so <c>GUIClient.Tests</c> covers it.
/// Every value comes from the server; the client computes nothing but the layout.
/// </summary>
public static class FerroGateRegistrationPanel
{
    /// <summary>The BastionVault plugin's declared toggle (plugin 1.11.0, <c>BastionVaultMachineLogin.FieldKey</c>).</summary>
    public const string ToggleKey = "machine_identity";

    /// <summary>Shown for a saved connection whose machine-identity toggle is on — the only case the values matter.</summary>
    public static bool IsRequested(int connectionId, IEnumerable<PluginFieldState> fields) =>
        connectionId > 0
        && fields.Any(f => f.IsToggle && string.Equals(f.Key, ToggleKey, StringComparison.Ordinal) && f.BoolValue);

    /// <summary>The copyable values, in the order an administrator uses them.</summary>
    public static IReadOnlyList<FerroGateRegistrationRow> Rows(FerroGateRegistrationGuide guide,
        Func<string, string> text)
    {
        var unknown = text("FerroGateValueUnknown");

        var rows = new List<FerroGateRegistrationRow>
        {
            new(text("FerroGateMachineIdLabel"), guide.MachineId ?? unknown),
            new(text("FerroGateExecutableLabel"), guide.ExecutablePath),
            new(text("FerroGateSha384Label"), guide.Sha384 ?? unknown),
            new(text("FerroGateUidLabel"), guide.Uid?.ToString(CultureInfo.InvariantCulture) ?? unknown)
        };

        if (guide.RunsInContainer)
            rows.Add(new(text("FerroGateHostCopyLabel"), guide.HostCopyPath ?? unknown));

        rows.Add(new(text("FerroGateScriptLabel"), guide.HostScriptCommand));

        for (var i = 0; i < guide.ManualCommands.Count; i++)
            rows.Add(new(string.Format(CultureInfo.CurrentCulture, text("FerroGateManualStepLabel"), i + 1),
                guide.ManualCommands[i]));

        rows.Add(new(text("FerroGateApprovalScopeLabel"), guide.ApprovalScope));
        rows.Add(new(text("FerroGateResyncLabel"), guide.ResyncCommand));
        rows.Add(new(text("FerroGateDiagnoseLabel"), guide.DiagnoseCommand));

        return rows;
    }

    /// <summary>The resource key for a registration state the server reported.</summary>
    public static string StateKey(string? state) => state switch
    {
        "pending" => "FerroGateStatePending",
        "queued" => "FerroGateStateQueued",
        "approved_not_applied" => "FerroGateStateApprovedNotApplied",
        "denied" => "FerroGateStateDenied",
        "expired" => "FerroGateStateExpired",
        "refused" => "FerroGateStateRefused",
        "not_eligible" => "FerroGateStateNotEligible",
        "registration_disabled" => "FerroGateStateRegistrationDisabled",
        "rate_limited" => "FerroGateStateRateLimited",
        "no_answer" => "FerroGateStateNoAnswer",
        "admitted" => "FerroGateStateAdmitted",
        _ => "FerroGateStateUnknown"
    };

    /// <summary>The state as a sentence, with the request id where the state has one.</summary>
    public static string StateText(FerroGateRegistrationGuide guide, Func<string, string> text)
    {
        if (!guide.Supported) return text("FerroGateUnsupported");

        return string.Format(CultureInfo.CurrentCulture, text(StateKey(guide.RegistrationState)),
            guide.RegistrationRequestId ?? "—");
    }

    /// <summary>The resource key that says where the machine id came from.</summary>
    public static string SourceKey(FerroGateMachineIdSource source) => source switch
    {
        FerroGateMachineIdSource.AgentToken => "FerroGateMachineIdFromAgent",
        FerroGateMachineIdSource.Connection => "FerroGateMachineIdFromConnection",
        _ => "FerroGateMachineIdUnknown"
    };

    /// <summary>Every key computed above, so a test proves each resolves in the three resource files.</summary>
    public static IReadOnlyList<string> ComputedKeys { get; } =
    [
        "FerroGateValueUnknown", "FerroGateMachineIdLabel", "FerroGateExecutableLabel", "FerroGateSha384Label",
        "FerroGateUidLabel", "FerroGateHostCopyLabel", "FerroGateScriptLabel", "FerroGateManualStepLabel",
        "FerroGateApprovalScopeLabel", "FerroGateResyncLabel", "FerroGateDiagnoseLabel",
        "FerroGateStatePending", "FerroGateStateQueued", "FerroGateStateApprovedNotApplied", "FerroGateStateDenied",
        "FerroGateStateExpired", "FerroGateStateRefused", "FerroGateStateNotEligible",
        "FerroGateStateRegistrationDisabled", "FerroGateStateRateLimited", "FerroGateStateNoAnswer",
        "FerroGateStateAdmitted", "FerroGateStateUnknown", "FerroGateUnsupported",
        "FerroGateMachineIdFromAgent", "FerroGateMachineIdFromConnection", "FerroGateMachineIdUnknown"
    ];
}
