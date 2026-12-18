using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;

namespace GUIClient.ViewModels.Dashboard.RiskIndex;

/// <summary>
/// The dashboard's index reads (S61 §6.7) — the one folder outside the Cyber Risk Overview allowed to name the index's
/// contracts (<c>RiskOverviewSourceScanTest</c>). Display only: nothing here orders, filters or decides anything by the
/// index (S39 §1.3). T457 and T459 put the index and vendor panels' view-models here.
/// </summary>
public static class DashboardRiskIndexReads
{
    /// <summary>
    /// The snapshot probe the host gates the index panels with, resolving the index service from
    /// <paramref name="services"/> on each call — so the dashboard view-model never names the index's contracts.
    /// </summary>
    public static Func<CancellationToken, Task<string?>> LatestSnapshotStamp(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return cancellationToken =>
        {
            var riskIndex = services.GetService(typeof(IRiskIndexService)) as IRiskIndexService
                            ?? throw new InvalidOperationException("The risk index service is not registered.");
            return LatestSnapshotStampAsync(riskIndex, cancellationToken);
        };
    }

    /// <summary>
    /// The version of the latest snapshot, which gates the index panels' rereads: its day, its profile and its
    /// publication state — a new day, an approved profile or a publication rereads; null when there is no snapshot yet.
    /// </summary>
    public static async Task<string?> LatestSnapshotStampAsync(IRiskIndexService riskIndex, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(riskIndex);
        var latest = await riskIndex.GetLatestAsync(cancellationToken);
        return latest is null
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{latest.Date:yyyy-MM-dd}/{latest.ProfileId}/{latest.Publication}");
    }
}
