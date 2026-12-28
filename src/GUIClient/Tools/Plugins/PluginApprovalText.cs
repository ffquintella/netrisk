using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using Model.Plugins;

namespace GUIClient.Tools.Plugins;

/// <summary>
/// The resource keys the plugin approval dialog and history compute (S79 D2.3, T608). Every capability is explained in
/// the host's own words — never the plugin's — so an unknown capability gets the host's "not supported" text, not its
/// id dressed up as a title. <see cref="ComputedKeys"/> is what the resource test checks in all three files.
/// </summary>
public static class PluginApprovalText
{
    private static readonly IReadOnlyDictionary<string, string> CapabilityNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [PluginCapabilityIds.UiNavigation] = "UiNavigation",
        [PluginCapabilityIds.UiWindows] = "UiWindows",
        [PluginCapabilityIds.RisksRead] = "RisksRead",
        [PluginCapabilityIds.VulnerabilitiesRead] = "VulnerabilitiesRead",
        [PluginCapabilityIds.IncidentsRead] = "IncidentsRead",
        [PluginCapabilityIds.HostsRead] = "HostsRead",
        [PluginCapabilityIds.PermissionsRead] = "PermissionsRead",
        [PluginCapabilityIds.NetOutbound] = "NetOutbound"
    };

    private static string CapabilityName(string capability) =>
        CapabilityNames.TryGetValue(capability, out var name) ? name : "Unknown";

    public static string CapabilityTitleKey(string capability) => $"PluginCap{CapabilityName(capability)}Title";

    public static string CapabilityExplanationKey(string capability) => $"PluginCap{CapabilityName(capability)}Text";

    public static string DeltaKey(PluginCapabilityDelta delta) => $"PluginDelta{delta}";

    public static string BlockerKey(PluginApprovalDraft.Blocker blocker) => $"PluginApprovalBlocker{blocker}";

    public static string StateKey(PluginInstallationState state) => $"PluginState{state}";

    public static string EventKey(PluginGrantEventKind kind) => $"PluginEvent{kind}";

    public static string OperationKey(PluginDataAccessOperation operation) => $"PluginAccessOperation{operation}";

    public static string OutcomeKey(PluginDataAccessOutcome outcome) => $"PluginAccessOutcome{outcome}";

    public static string ListKey(PluginApprovalDraft.ListKind kind) => $"PluginApprovalList{kind}";

    /// <summary>What the host verified about the package's signature — never what the package declares.</summary>
    public static string SignerKey(PluginSignerView signer) =>
        !signer.Signed ? "PluginSignerUnsigned" : signer.Trusted ? "PluginSignerTrusted" : "PluginSignerUntrusted";

    /// <summary>The data families one window reads, in the host's words, so a denial's effect is visible first.</summary>
    public static string WindowReads(PluginWindowReadsView window, Func<string, string> localize) =>
        window.Reads.Count == 0
            ? localize(WindowReadsNothingKey)
            : string.Join(", ", window.Reads.Select(r => localize(CapabilityTitleKey(r))));

    /// <summary>A plugin's approval history as the history dialog lists it.</summary>
    public static IReadOnlyList<PluginHistoryRow> HistoryRows(IEnumerable<PluginGrantEventView> events,
        Func<string, string> localize, Func<DateTime, string> formatTime) =>
        events.Select(e => new PluginHistoryRow(
            formatTime(e.CreatedAt),
            localize(EventKey(e.Event)),
            string.IsNullOrEmpty(e.Capability) ? string.Empty : localize(CapabilityTitleKey(e.Capability)),
            e.Parameters ?? string.Empty,
            e.Actor,
            e.PluginVersion ?? string.Empty)).ToList();

    /// <summary>What a plugin read or was refused, as the access-log tab lists it (S79 D3.7, T612).</summary>
    public static IReadOnlyList<PluginAccessRow> AccessRows(IEnumerable<PluginDataAccessEventView> events,
        Func<string, string> localize, Func<DateTime, string> formatTime) =>
        events.Select(e => new PluginAccessRow(
            formatTime(e.CreatedAt),
            e.UserName ?? (e.UserId is { } id ? $"#{id}" : localize(DeletedUserKey)),
            localize(CapabilityTitleKey(e.Capability)),
            localize(OperationKey(e.Operation)),
            localize(OutcomeKey(e.Outcome)),
            e.RowCount,
            e.TargetHost ?? string.Empty,
            e.SourceId ?? string.Empty,
            e.PluginVersion ?? string.Empty)).ToList();

    private const string DeletedUserKey = "PluginAccessDeletedUser";

    private const string WindowReadsNothingKey = "PluginWindowReadsNothing";

    private static readonly string[] SignerKeys = ["PluginSignerTrusted", "PluginSignerUntrusted", "PluginSignerUnsigned"];

    /// <summary>The first 12 hex characters of a digest, as the dialog shows it (the full value on hover).</summary>
    public static string ShortDigest(string? digest) =>
        string.IsNullOrEmpty(digest) ? string.Empty : digest.Length <= 12 ? digest : digest[..12];

    public static IReadOnlyList<string> ComputedKeys =>
    [
        ..CapabilityNames.Keys.Append("x.unknown").SelectMany(c => new[] { CapabilityTitleKey(c), CapabilityExplanationKey(c) }),
        ..Enum.GetValues<PluginCapabilityDelta>().Select(DeltaKey),
        ..Enum.GetValues<PluginApprovalDraft.Blocker>().Select(BlockerKey),
        ..Enum.GetValues<PluginInstallationState>().Select(StateKey),
        ..Enum.GetValues<PluginGrantEventKind>().Select(EventKey),
        ..Enum.GetValues<PluginApprovalDraft.ListKind>().Select(ListKey),
        ..Enum.GetValues<PluginDataAccessOperation>().Select(OperationKey),
        ..Enum.GetValues<PluginDataAccessOutcome>().Select(OutcomeKey),
        ..SignerKeys,
        DeletedUserKey,
        WindowReadsNothingKey,
        PluginApprovalSubmissionResult.FailedKey,
        PluginApprovalSubmissionResult.KeyRequiredKey,
        PluginApprovalSubmissionResult.KeyRefusedKey
    ];
}

/// <summary>One line of a plugin's approval history, already in the reader's language.</summary>
public sealed record PluginHistoryRow(string When, string Event, string Capability, string Parameters, string Actor, string Version);

/// <summary>One line of a plugin's access log, already in the reader's language.</summary>
public sealed record PluginAccessRow(string When, string User, string Capability, string Operation, string Outcome, int Records,
    string Host, string Source, string Version);
