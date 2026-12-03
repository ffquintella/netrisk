using System.Collections.Generic;
using System.Linq;

namespace GUIClient.Tools.Connectors;

/// <summary>
/// The resource keys the connector editor's pure half resolves at run time. <c>LocalizationCoverageTest</c> only sees
/// literal localizer lookups, so <see cref="AllKeys"/> is what a test checks against the three resource files.
/// </summary>
public static class ConnectorTexts
{
    public const string FieldRequired = "ConnectorFieldRequiredMSG";
    public const string FieldTooLong = "ConnectorFieldTooLongMSG";
    public const string FieldControlChars = "ConnectorFieldControlCharsMSG";
    public const string FieldNoSpaces = "ConnectorFieldNoSpacesMSG";
    public const string FieldIdentifier = "ConnectorFieldIdentifierMSG";
    public const string FieldNotNumber = "ConnectorFieldNotNumberMSG";
    public const string FieldBelowMinimum = "ConnectorFieldBelowMinimumMSG";
    public const string FieldAboveMaximum = "ConnectorFieldAboveMaximumMSG";
    public const string FieldNotBoolean = "ConnectorFieldNotBooleanMSG";

    public const string SecretRequired = "ConnectorSecretRequiredMSG";
    public const string SecretWhitespace = "ConnectorSecretWhitespaceMSG";
    public const string SecretLooksStored = "ConnectorSecretLooksStoredMSG";
    public const string SecretReenter = "ConnectorSecretReenterMSG";
    public const string SecretSet = "ConnectorSecretSet";
    public const string SecretSetFromVault = "ConnectorSecretSetFromVault";
    public const string SecretNotSet = "ConnectorSecretNotSet";
    public const string SecretWillReplace = "ConnectorSecretWillReplace";
    public const string SecretWillUseVault = "ConnectorSecretWillUseVault";
    public const string SecretWillClear = "ConnectorSecretWillClear";
    public const string SecretVaultUnreadable = "ConnectorSecretVaultUnreadable";

    public const string NameInvalid = "ConnectorNameInvalidMSG";
    public const string IntervalInvalid = "ConnectorIntervalInvalidMSG";

    public const string KindMissing = "ConnectorKindMissingMSG";
    public const string KindDisabled = "ConnectorKindDisabledMSG";
    public const string KindRefused = "ConnectorKindRefusedMSG";
    public const string DeclarationInvalid = "ConnectorDeclarationInvalidMSG";
    public const string EngineBuiltin = "ConnectorEngineBuiltinMSG";
    public const string EnginePaused = "ConnectorEnginePausedMSG";
    public const string StringsProblem = "ConnectorStringsProblemMSG";

    public const string SecretsReentry = "ConnectorSecretsReentryMSG";
    public const string SyncRunning = "ConnectorSyncRunningMSG";
    public const string ConnectionDisabled = "ConnectorConnectionDisabledMSG";

    /// <summary>Every key above plus the host probe keys, for the resource-coverage test.</summary>
    public static IReadOnlyList<string> AllKeys { get; } =
        typeof(ConnectorTexts).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Concat(ConnectorText.HostStepKeys)
            .ToList();
}
