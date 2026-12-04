using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Model.Exceptions;
using Model.ExploitationSignals;
using Tools.ExploitationSignals;

namespace GUIClient.Tools;

/// <summary>What the loaded ATT&amp;CK catalogue says about a technique a risk or finding is linked to (S62 §10).</summary>
public enum AttackTechniqueSeal
{
    /// <summary>Nothing to say: active in the catalogue, or no catalogue to say anything against.</summary>
    None = 0,

    /// <summary>MITRE revoked it; the seal names the replacement when MITRE named one.</summary>
    Revoked = 1,

    /// <summary>MITRE no longer maintains it. Still a legitimate link — it describes real past events.</summary>
    Deprecated = 2,

    /// <summary>A catalogue is loaded and this identifier is not in it.</summary>
    OutsideCatalogue = 3
}

/// <summary>
/// The pure half of the ATT&amp;CK catalogue on the desktop (S62 §10, T467): what is searched and how, the seal a
/// linked technique carries, the sentence a server refusal becomes, what a link sends, and the address of the
/// technique on attack.mitre.org. Free of Avalonia so <c>GUIClient.Tests</c> compiles it directly.
///
/// While a catalogue is loaded the user <b>chooses</b> a technique; typed text is never what is sent. The server
/// decides regardless (<c>unknown_technique</c>, <c>revoked_technique</c>) — this only keeps the screen from offering
/// what would be refused. Without a catalogue the earlier rule holds unchanged: identifier checked for its shape,
/// name optional (<see cref="AttackTechniqueInput"/>).
/// </summary>
public static class AttackCatalogueChoices
{
    /// <summary>The server refuses a longer query (S62 §10).</summary>
    public const int QueryMaxLength = 64;

    /// <summary>Fewer characters match too much to be a useful suggestion list.</summary>
    public const int MinQueryLength = 2;

    /// <summary>How long the box waits after the last keystroke before it asks the server.</summary>
    public static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>One page of suggestions; the server allows 50.</summary>
    public const int SuggestionPageSize = 20;

    /// <summary>How many catalogue reads run at once when the seals of a list are resolved.</summary>
    public const int LookupConcurrency = 4;

    public const string RevokedKey = "AttackTechniqueRevokedMSG";
    public const string RevokedNoReplacementKey = "AttackTechniqueRevokedNoReplacementMSG";
    public const string DeprecatedKey = "AttackTechniqueDeprecatedMSG";
    public const string OutsideKey = "AttackTechniqueNotInCatalogueMSG";
    public const string ChooseKey = "AttackTechniqueChooseFromCatalogue";

    private const string RevokedTipKey = "AttackTechniqueRevokedTipMSG";
    private const string RevokedNoReplacementTipKey = "AttackTechniqueRevokedNoReplacementTipMSG";
    private const string DeprecatedTipKey = "AttackTechniqueDeprecatedTipMSG";
    private const string OutsideTipKey = "AttackTechniqueNotInCatalogueTipMSG";
    private const string UnknownRefusalKey = "AttackTechniqueUnknownMSG";
    private const string RevokedRefusalKey = "AttackTechniqueRevokedRefusedMSG";
    private const string RevokedNoReplacementRefusalKey = "AttackTechniqueRevokedRefusedNoReplacementMSG";
    private const string TooManyRefusalKey = "AttackTechniqueTooManyMSG";

    private const string TechniqueUrlBase = "https://attack.mitre.org/techniques/";

    /// <summary>Every key computed here — held against the three resource files by a test.</summary>
    public static IReadOnlyList<string> ComputedKeys { get; } =
    [
        RevokedKey, RevokedNoReplacementKey, DeprecatedKey, OutsideKey, ChooseKey,
        RevokedTipKey, RevokedNoReplacementTipKey, DeprecatedTipKey, OutsideTipKey,
        UnknownRefusalKey, RevokedRefusalKey, RevokedNoReplacementRefusalKey, TooManyRefusalKey
    ];

    // --- the search -------------------------------------------------------------------------------

    /// <summary>
    /// The query to send for what the user typed, or null when nothing should be asked yet: trimmed, control
    /// characters dropped (the server refuses them), cut to <see cref="QueryMaxLength"/>.
    /// </summary>
    public static string? SearchQuery(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;

        var clean = new string(typed.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > QueryMaxLength) clean = clean[..QueryMaxLength].Trim();

        return clean.Length < MinQueryLength ? null : clean;
    }

    /// <summary>"T1059.001 — PowerShell": how a catalogue entry reads in the suggestions and once chosen.</summary>
    public static string EntryText(AttackCatalogueTechniqueDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return string.IsNullOrWhiteSpace(entry.Name) ? entry.TechniqueId : $"{entry.TechniqueId} — {entry.Name.Trim()}";
    }

    // --- the seals --------------------------------------------------------------------------------

    /// <summary>
    /// The seal of a linked technique. <paramref name="entry"/> is the catalogue's entry for it, null when the
    /// catalogue answered "unknown"; <paramref name="lookupFailed"/> means the catalogue could not be asked — which
    /// says nothing about the technique, so it is never read as "outside the catalogue".
    /// </summary>
    public static AttackTechniqueSeal SealFor(bool catalogueLoaded, AttackCatalogueTechniqueDto? entry, bool lookupFailed)
    {
        if (!catalogueLoaded || lookupFailed) return AttackTechniqueSeal.None;
        if (entry is null) return AttackTechniqueSeal.OutsideCatalogue;
        if (entry.Revoked) return AttackTechniqueSeal.Revoked;

        return entry.Deprecated ? AttackTechniqueSeal.Deprecated : AttackTechniqueSeal.None;
    }

    /// <summary>The words on the seal, or null for <see cref="AttackTechniqueSeal.None"/>.</summary>
    public static string? SealText(AttackTechniqueSeal seal, string? replacementId, Func<string, string> localize) =>
        Format(seal switch
        {
            AttackTechniqueSeal.Revoked => HasReplacement(replacementId) ? RevokedKey : RevokedNoReplacementKey,
            AttackTechniqueSeal.Deprecated => DeprecatedKey,
            AttackTechniqueSeal.OutsideCatalogue => OutsideKey,
            _ => null
        }, localize, replacementId);

    /// <summary>The sentence behind the seal, for its tooltip; null for <see cref="AttackTechniqueSeal.None"/>.</summary>
    public static string? SealTooltip(AttackTechniqueSeal seal, string? replacementId, Func<string, string> localize) =>
        Format(seal switch
        {
            AttackTechniqueSeal.Revoked => HasReplacement(replacementId) ? RevokedTipKey : RevokedNoReplacementTipKey,
            AttackTechniqueSeal.Deprecated => DeprecatedTipKey,
            AttackTechniqueSeal.OutsideCatalogue => OutsideTipKey,
            _ => null
        }, localize, replacementId);

    private static bool HasReplacement(string? id) => !string.IsNullOrWhiteSpace(id);

    private static string? Format(string? key, Func<string, string> localize, string? argument) =>
        key is null
            ? null
            : string.Format(CultureInfo.CurrentCulture, localize(key), argument?.Trim() ?? string.Empty);

    // --- the refusals -----------------------------------------------------------------------------

    /// <summary>The message key of a refusal code the server sends (S62 §8), null for any other code.</summary>
    public static string? RefusalKey(string? code, string? replacementId) => code switch
    {
        AttackTechniqueRejectedException.UnknownTechnique => UnknownRefusalKey,
        AttackTechniqueRejectedException.RevokedTechnique =>
            HasReplacement(replacementId) ? RevokedRefusalKey : RevokedNoReplacementRefusalKey,
        AttackTechniqueRejectedException.TooManyTechniques => TooManyRefusalKey,
        _ => null
    };

    /// <summary>
    /// What the user reads for a refused technique: the localized sentence with the identifier, the replacement or
    /// the cap in it. A code this client does not know keeps the server's own sentence.
    /// </summary>
    public static string RefusalText(AttackTechniqueRejectedException refusal, Func<string, string> localize)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        if (RefusalKey(refusal.Code, refusal.ReplacementTechniqueId) is not { } key) return refusal.Message;

        return refusal.Code switch
        {
            AttackTechniqueRejectedException.TooManyTechniques =>
                string.Format(CultureInfo.CurrentCulture, localize(key), AttackTechniqueIds.MaxPerRisk),
            AttackTechniqueRejectedException.RevokedTechnique =>
                string.Format(CultureInfo.CurrentCulture, localize(key), refusal.TechniqueId,
                    refusal.ReplacementTechniqueId?.Trim() ?? string.Empty),
            _ => string.Format(CultureInfo.CurrentCulture, localize(key), refusal.TechniqueId)
        };
    }

    // --- what is sent -----------------------------------------------------------------------------

    /// <summary>
    /// The link to send. With a catalogue it is the <b>chosen entry</b> — its identifier and name — and the typed
    /// text is ignored; a revoked entry is not sent (the server would refuse it). Without one, the typed identifier
    /// and optional name. Null when there is nothing valid to send.
    /// </summary>
    public static AttackTechniqueRequest? RequestFor(bool catalogueLoaded, AttackCatalogueTechniqueDto? chosen,
        string? typedId, string? typedName)
    {
        if (!catalogueLoaded) return AttackTechniqueInput.ToRequest(typedId, typedName);

        if (chosen is null || chosen.Revoked) return null;

        return AttackTechniqueInput.ToRequest(chosen.TechniqueId, chosen.Name);
    }

    /// <summary>Why the current input cannot be linked, as a resource key, or null when it can or nothing is typed.</summary>
    public static string? InputErrorKey(bool catalogueLoaded, AttackCatalogueTechniqueDto? chosen, string? typedId,
        string? typedName, IEnumerable<string>? linked)
    {
        if (!catalogueLoaded) return AttackTechniqueInput.ErrorKey(typedId, typedName, linked);

        if (chosen is null) return string.IsNullOrWhiteSpace(typedId) ? null : ChooseKey;

        return AttackTechniqueInput.ErrorKey(chosen.TechniqueId, chosen.Name, linked);
    }

    public static bool CanSubmit(bool catalogueLoaded, AttackCatalogueTechniqueDto? chosen, string? typedId,
        string? typedName, IEnumerable<string>? linked) =>
        RequestFor(catalogueLoaded, chosen, typedId, typedName) is not null
        && InputErrorKey(catalogueLoaded, chosen, typedId, typedName, linked) is null;

    // --- the link and the version -----------------------------------------------------------------

    /// <summary>
    /// The technique's page on attack.mitre.org, computed from the identifier — never taken from catalogue text. Null
    /// for anything that is not a technique identifier, so nothing else can reach the browser launcher.
    /// </summary>
    public static string? TechniqueUrl(string? techniqueId) =>
        AttackTechniqueIds.Normalize(techniqueId) is { } id
            ? TechniqueUrlBase + id.Replace('.', '/') + "/"
            : null;

    /// <summary>"ATT&amp;CK catalogue version 18.1", or the sentence that no catalogue is loaded.</summary>
    public static string VersionLine(AttackCatalogueStatusDto? status, string versionFormat, string missingText) =>
        status is { Loaded: true, Version: { } version } && !string.IsNullOrWhiteSpace(version)
            ? string.Format(CultureInfo.CurrentCulture, versionFormat, version.Trim())
            : missingText;

    /// <summary>
    /// The status line of the catalogue in the feeds report: version, when it was applied and the counts — or
    /// <paramref name="neverApplied"/> when no run was applied. Counts are the server's; nothing here substitutes a zero.
    /// </summary>
    public static string AppliedLine(AttackCatalogueStatusDto? status, string format, string neverApplied) =>
        status is { Loaded: true, Version: { } version } && !string.IsNullOrWhiteSpace(version)
            ? string.Format(CultureInfo.CurrentCulture, format, version.Trim(),
                ExploitationSignalsSummary.Instant(status.AppliedAt, string.Empty), status.Count, status.RevokedCount,
                status.DeprecatedCount, status.MissingCount)
            : neverApplied;
}
