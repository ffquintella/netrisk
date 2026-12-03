using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Integrations;

namespace GUIClient.Tools.Connectors;

/// <summary>One probe step as the connector editor shows it: a pass/fail shape, a sentence and the redacted detail.</summary>
public sealed record ConnectorProbeStep(bool Passed, string Text, string? Detail)
{
    public bool Failed => !Passed;

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
}

/// <summary>
/// How the connector editor turns plugin-declared text into what the operator reads (connector spec S2 §2.4–§2.5; T30).
/// Pure, so the culture fallback and the probe wording are tested in <c>GUIClient.Tests</c>.
/// </summary>
public static class ConnectorText
{
    /// <summary>The culture every connector must ship, and the last one tried.</summary>
    public const string FallbackCulture = "en-US";

    /// <summary>The probe refusals the host itself writes (ConnectorConnectionService); localized here, not by the plugin.</summary>
    public static readonly IReadOnlyList<string> HostStepKeys =
        ["ConnectorTest_NotInstalled", "ConnectorTest_Disabled", "ConnectorTest_Incompatible"];

    /// <summary>The cultures tried, in order: exact, its neutral parent, then en-US and en.</summary>
    public static IEnumerable<string> Lookup(CultureInfo culture)
    {
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string> { culture.Name };
        if (!culture.IsNeutralCulture && !string.IsNullOrEmpty(culture.Parent.Name)) names.Add(culture.Parent.Name);
        names.Add(FallbackCulture);
        names.Add("en");

        foreach (var name in names.Where(n => !string.IsNullOrEmpty(n)))
            if (tried.Add(name))
                yield return name;
    }

    /// <summary>A per-culture text (a field's label or help) in <paramref name="culture"/>, else <paramref name="fallback"/>.</summary>
    public static string? Localized(IReadOnlyDictionary<string, string>? translations, string? fallback, CultureInfo culture)
    {
        if (translations is { Count: > 0 })
        {
            var byCulture = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, text) in translations)
                if (!string.IsNullOrWhiteSpace(text))
                    byCulture.TryAdd(name, text);

            foreach (var name in Lookup(culture))
                if (byCulture.TryGetValue(name, out var text))
                    return text;
        }

        return string.IsNullOrWhiteSpace(fallback) ? null : fallback;
    }

    public static string Label(ConnectorFieldView field, CultureInfo culture) =>
        Localized(field.LabelTranslations, field.Label, culture) ?? field.Key;

    public static string? Help(ConnectorFieldView field, CultureInfo culture) =>
        Localized(field.HelpTranslations, field.Help, culture);

    /// <summary>
    /// A probe step's sentence. A host refusal is localized from the client's resources; a plugin's step uses the text
    /// the server resolved through the connector's string table, then its detail, then its key, so it never renders blank.
    /// </summary>
    public static ConnectorProbeStep Step(ConnectorTestStepView step, Func<string, string> localize)
    {
        string? text = null;
        if (step.MessageKey is { } key && HostStepKeys.Contains(key, StringComparer.Ordinal))
        {
            var localized = localize(key);
            if (!string.Equals(localized, key, StringComparison.Ordinal)) text = localized;
        }

        text ??= FirstText(step.Text, step.Detail, step.MessageKey, step.StepKey) ?? string.Empty;
        var detail = string.Equals(step.Detail?.Trim(), text.Trim(), StringComparison.Ordinal) ? null : step.Detail;
        return new ConnectorProbeStep(step.Passed, text, detail);
    }

    public static List<ConnectorProbeStep> Steps(ConnectorTestResultView? result, Func<string, string> localize) =>
        (result?.Steps ?? []).Select(s => Step(s, localize)).ToList();

    /// <summary>The resource key for a refusal code the screen words itself, or null to show the server's message.</summary>
    public static string? RefusalKey(string? errorCode) => errorCode switch
    {
        "secrets_reentry_required" => ConnectorTexts.SecretsReentry,
        "connector_engine_builtin" => ConnectorTexts.EngineBuiltin,
        "adoption_in_progress" => ConnectorTexts.EnginePaused,
        "sync_running" => ConnectorTexts.SyncRunning,
        "connection_disabled" => ConnectorTexts.ConnectionDisabled,
        _ => null
    };

    private static string? FirstText(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
}
