using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using Model.Authentication;
using Model.RiskIndex;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>What the <c>vendor.v1cri</c> panel read: the connection's reading and its series, or null for the empty state.</summary>
public sealed record VisionOneCriRead(RiskIndexReferenceIndicatorDto? Indicator, RiskIndexReferenceIndicatorHistoryDto? History,
    DashboardPanelData Data);

/// <summary>What the <c>vendor.indicators</c> panel read: the readings other than the Vision One CRI.</summary>
public sealed record ReferenceIndicatorsRead(IReadOnlyList<RiskIndexReferenceIndicatorDto> Indicators, DashboardPanelData Data);

/// <summary>
/// The reads of the vendor panels (S61 §5.1, §5.2, §6.3; T459), through the dashboard's cache: <c>/RiskIndex/Indicators</c>
/// once per node, shared by both panels, and one connection's <c>/RiskIndex/Indicators/History</c>. Both routes answer
/// while the index is in shadow — the one exception to the shadow rule (P-1) — and each answer carries the publication
/// state, so the panel shows its content under the fixed "not yet official" alert. Display only (S39 §1.3).
/// </summary>
public static class DashboardVendorReads
{
    public const string IndicatorsRoute = "/RiskIndex/Indicators";
    public const string HistoryRoute = "/RiskIndex/Indicators/History";

    /// <summary>The panel names no connection: the user picks one in the customise mode.</summary>
    public const string ChooseConnectionKey = "DashboardVendorChooseConnectionMSG";

    /// <summary>The connection is gone, disabled, out of the user's scope, or no longer syncs its posture.</summary>
    public const string ConnectionUnavailableKey = "DashboardVendorConnectionUnavailableMSG";

    /// <summary>The connection is configured but has no reading yet.</summary>
    public const string NoReadingKey = ReferenceIndicatorFormatter.NoReading;

    /// <summary>No vendor reading reaches the node.</summary>
    public const string NoIndicatorsKey = "DashboardVendorNoIndicatorsMSG";

    /// <summary>The series window when the setting holds none the route accepts (the catalogue's default).</summary>
    public const int DefaultWindow = 90;

    private static readonly int[] Windows = [30, 90, 365];

    /// <summary>Every resource key the vendor panels' reads name.</summary>
    public static IReadOnlyList<string> AllKeys { get; } = [ChooseConnectionKey, ConnectionUnavailableKey, NoReadingKey, NoIndicatorsKey];

    /// <summary>The connection id the panel is configured with, or null.</summary>
    public static int? Connection(DashboardPanelLoad load)
    {
        ArgumentNullException.ThrowIfNull(load);
        return load.Settings.TryGetValue(DashboardPanelSetting.ConnectionKey, out var value) &&
               int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : null;
    }

    /// <summary>The series window of the panel: 30, 90 or 365 days.</summary>
    public static int Window(DashboardPanelLoad load)
    {
        ArgumentNullException.ThrowIfNull(load);
        return load.Settings.TryGetValue(DashboardPanelSetting.WindowDaysKey, out var value) &&
               int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && Windows.Contains(days)
            ? days
            : DefaultWindow;
    }

    /// <summary>The readings at <paramref name="node"/> (null: the server's default), through the cache.</summary>
    public static Task<RiskIndexReferenceIndicatorsDto> IndicatorsAsync(DashboardPanelLoad load, IRiskIndexService service,
        string? node, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(service);
        return load.ReadAsync(IndicatorsRoute, t => service.GetIndicatorsAsync(node, null, t), cancellationToken, ("node", node));
    }

    /// <summary>
    /// The Vision One CRI of the configured connection and its series over the configured window. No connection asks the
    /// user to choose one; a connection the server no longer lists says so; one without a reading says it has none. The
    /// series is read only once there is a reading to draw it beside.
    /// </summary>
    public static async Task<VisionOneCriRead> VisionOneCriAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(service);
        if (Connection(load) is not { } connection) return new(null, null, load.NoData(ChooseConnectionKey));

        var indicators = await IndicatorsAsync(load, service, null, cancellationToken);
        var unofficial = ReferenceIndicatorFormatter.IsUnofficial(indicators.Publication);
        var indicator = indicators.Indicators.FirstOrDefault(i =>
            i.Key == RiskIndexReferenceIndicatorKeys.V1Cri && i.ConnectionId == connection);
        if (indicator is null) return new(null, null, Nothing(load, unofficial, ConnectionUnavailableKey));
        if (indicator.Value is null) return new(null, null, Nothing(load, unofficial, NoReadingKey));

        var days = Window(load);
        var history = await load.ReadAsync(HistoryRoute,
            t => service.GetIndicatorHistoryAsync(RiskIndexReferenceIndicatorKeys.V1Cri, null, days, connection, t), cancellationToken,
            ("key", RiskIndexReferenceIndicatorKeys.V1Cri), ("days", days.ToString(CultureInfo.InvariantCulture)),
            ("connectionId", connection.ToString(CultureInfo.InvariantCulture)));
        return new(indicator, history, Shown(indicator.ReadAtUtc, load, unofficial || ReferenceIndicatorFormatter.IsUnofficial(history.Publication)));
    }

    /// <summary>The readings at the configured node other than the Vision One CRI, which has a panel of its own.</summary>
    public static async Task<ReferenceIndicatorsRead> OtherIndicatorsAsync(DashboardPanelLoad load, IRiskIndexService service,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(service);
        var indicators = await IndicatorsAsync(load, service, DashboardIcrReads.Node(load), cancellationToken);
        var unofficial = ReferenceIndicatorFormatter.IsUnofficial(indicators.Publication);
        var others = indicators.Indicators.Where(i => i.Key != RiskIndexReferenceIndicatorKeys.V1Cri).ToList();
        return others.Count == 0
            ? new(others, Nothing(load, unofficial, NoIndicatorsKey))
            : new(others, new DashboardPanelData(true, load.Now, IsUnofficial: unofficial));
    }

    /// <summary>
    /// The user's Vision One connection with a reading, as the setting stores it: the first one the server lists at its
    /// default node. Null when the user has none (the factory default then leaves <c>vendor.v1cri</c> out, §6.5).
    /// </summary>
    public static async Task<string?> VisionOneConnectionAsync(IRiskIndexService service, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        var indicators = await service.GetIndicatorsAsync(null, null, cancellationToken);
        return indicators.Indicators
            .Where(i => i.Key == RiskIndexReferenceIndicatorKeys.V1Cri && i.Value is not null && i.ConnectionId is > 0)
            .Select(i => i.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture))
            .FirstOrDefault();
    }

    /// <summary>
    /// The resolver <c>DashboardCustomisation</c> asks at sign-in, over the index service of <paramref name="services"/>,
    /// so the dashboard's own code never names the index's contracts.
    /// </summary>
    public static Func<AuthenticatedUserInfo?, CancellationToken, Task<string?>> VisionOneConnection(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return (_, cancellationToken) => VisionOneConnectionAsync(Service(services), cancellationToken);
    }

    /// <summary>The Vision One connections a <c>vendor.v1cri</c> can show, labelled by name (by id when the name is blank).</summary>
    public static async Task<IReadOnlyList<DashboardSettingOption>> ConnectionChoicesAsync(IRiskIndexService service,
        Func<string, string> unnamed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(unnamed);
        var indicators = await service.GetIndicatorsAsync(null, null, cancellationToken);
        return indicators.Indicators
            .Where(i => i.Key == RiskIndexReferenceIndicatorKeys.V1Cri && i.ConnectionId is > 0)
            .GroupBy(i => i.ConnectionId!.Value)
            .Select(g => g.First())
            .Select(i =>
            {
                var id = i.ConnectionId!.Value.ToString(CultureInfo.InvariantCulture);
                return new DashboardSettingOption(id, string.IsNullOrWhiteSpace(i.ConnectionName) ? unnamed(id) : i.ConnectionName);
            })
            .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    internal static IRiskIndexService Service(IServiceProvider services) =>
        services.GetService(typeof(IRiskIndexService)) as IRiskIndexService
        ?? throw new InvalidOperationException("The risk index service is not registered.");

    // The vendor's reading, dated by the reading rather than by the tick: the footer says when the vendor measured it.
    private static DashboardPanelData Shown(DateTime? readAtUtc, DashboardPanelLoad load, bool unofficial) =>
        new(true, readAtUtc is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : load.Now,
            IsUnofficial: unofficial);

    // An empty state keeps the alert: what is missing is a vendor reading, and it would still not be official.
    private static DashboardPanelData Nothing(DashboardPanelLoad load, bool unofficial, string reasonKey) =>
        new(false, load.Now, IsUnofficial: unofficial, EmptyReasonKey: reasonKey);
}
