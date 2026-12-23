using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace GUIClient.Tools.ServerConnection;

/// <summary>What the report says about the client itself.</summary>
public sealed record ConnectionReportContext(string ClientVersion, string OperatingSystem, bool IsUrlManaged);

/// <summary>
/// The words for a diagnosis. The keys are computed, so <c>LocalizationCoverageTest</c> cannot see them;
/// <see cref="AllKeys"/> is what the tests check against the three resource files.
/// </summary>
public static class ConnectionDiagnosticsText
{
    private const string Prefix = "ConnDiag";

    public static string StageKey(ConnectionStage stage) => $"{Prefix}Stage{stage}";

    public static string StatusKey(ConnectionStageStatus status) => $"{Prefix}Status{status}";

    public static string CauseKey(ConnectionFinding finding) => $"{Prefix}{finding}Cause";

    /// <summary>What to do about it; null when there is nothing to do about that step itself.</summary>
    public static string? FixKey(ConnectionFinding finding) =>
        finding is ConnectionFinding.ViaProxy or ConnectionFinding.NotReached ? null : $"{Prefix}{finding}Fix";

    /// <summary>Every key this class and <see cref="ConnectionDiagnosticsModel"/> look up by a computed or passed name.</summary>
    public static IEnumerable<string> AllKeys() =>
        Enum.GetValues<ConnectionStage>().Select(StageKey)
            .Concat(Enum.GetValues<ConnectionStageStatus>().Select(StatusKey))
            .Concat(Enum.GetValues<ConnectionFinding>().Select(CauseKey))
            .Concat(Enum.GetValues<ConnectionFinding>().Select(FixKey).OfType<string>())
            .Concat(ConnectionDiagnosticsModel.MessageKeys)
            .Concat(ReportKeys);

    private const string TitleKey = "ConnDiagTitle";
    private const string DateKey = "ConnDiagReportDate";
    private const string VersionKey = "ConnDiagReportVersion";
    private const string SystemKey = "ConnDiagReportSystem";
    private const string ManagedKey = "ConnDiagReportManaged";
    private const string AddressKey = "ConnDiagServerUrl";
    private const string InvalidCertificateKey = "ConnDiagAllowInvalid";
    private const string CauseLabelKey = "ConnDiagReportCause";
    private const string FixLabelKey = "ConnDiagReportFix";
    private const string DetailLabelKey = "ConnDiagReportDetail";
    private const string YesKey = "Yes";
    private const string NoKey = "No";

    private static readonly string[] ReportKeys =
    [
        TitleKey, DateKey, VersionKey, SystemKey, ManagedKey, AddressKey, InvalidCertificateKey, CauseLabelKey,
        FixLabelKey, DetailLabelKey, YesKey, NoKey
    ];

    /// <summary>
    /// The report as plain text, to paste into a support request. Each step also carries its language-neutral code, so a
    /// report written in one language can be read by someone who works in another. The address is reduced by
    /// <see cref="ConnectionRedaction"/>, and nothing else in the store is read.
    /// </summary>
    public static string Report(ConnectionReport report, ConnectionReportContext context, Func<string, string> localize)
    {
        string YesNo(bool value) => localize(value ? YesKey : NoKey);

        var text = new StringBuilder();
        text.AppendLine($"NetRisk - {localize(TitleKey)}");
        text.AppendLine($"{localize(DateKey)}: {report.StartedAtUtc.ToString("u", CultureInfo.InvariantCulture)}");
        text.AppendLine($"{localize(VersionKey)}: {context.ClientVersion}");
        text.AppendLine($"{localize(SystemKey)}: {context.OperatingSystem}");
        text.AppendLine($"{localize(AddressKey)}: {ConnectionRedaction.Url(report.Settings.Url)}");
        text.AppendLine($"{localize(ManagedKey)}: {YesNo(context.IsUrlManaged)}");
        text.AppendLine($"{localize(InvalidCertificateKey)}: {YesNo(report.Settings.AllowInvalidCertificate)}");

        foreach (var stage in report.Stages)
        {
            text.AppendLine();
            text.AppendLine($"[{localize(StatusKey(stage.Status))}] {localize(StageKey(stage.Stage))} - {Elapsed(stage.Elapsed)}"
                            + (stage.Findings.Count == 0 ? "" : $" ({string.Join(", ", stage.Findings)})"));

            foreach (var finding in stage.Findings)
            {
                text.AppendLine($"  {localize(CauseLabelKey)}: {localize(CauseKey(finding))}");
                if (FixKey(finding) is { } fix) text.AppendLine($"  {localize(FixLabelKey)}: {localize(fix)}");
            }

            if (!string.IsNullOrWhiteSpace(stage.Detail))
                text.AppendLine($"  {localize(DetailLabelKey)}: {stage.Detail}");
        }

        return text.ToString();
    }

    public static string Elapsed(TimeSpan elapsed) =>
        ((long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms";
}
