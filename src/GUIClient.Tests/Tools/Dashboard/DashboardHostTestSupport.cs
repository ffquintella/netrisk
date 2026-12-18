using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>A clock the host tests move by hand, in UTC so the footer texts do not depend on the machine.</summary>
internal sealed class DashboardClock : TimeProvider
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    public DateTimeOffset Now { get; private set; } = Start;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>
/// A panel content whose answer the test decides: data by default, or whatever <see cref="Answer"/> returns. Counts its
/// loads and remembers whether the host disposed it.
/// </summary>
internal sealed class FakePanelContent : IDashboardPanelContent, IDisposable
{
    public Func<DashboardPanelLoad, CancellationToken, Task<DashboardPanelData>> Answer { get; set; } =
        (load, _) => Task.FromResult(load.Loaded());

    public int Loads { get; private set; }

    public bool Disposed { get; private set; }

    public Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        Loads++;
        return Answer(load, cancellationToken);
    }

    /// <summary>Answers only when <paramref name="gate"/> completes, honouring the host's cancellation meanwhile.</summary>
    public void WaitFor(TaskCompletionSource gate) =>
        Answer = async (load, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return load.Loaded();
        };

    public void Fail(Exception failure) => Answer = (_, _) => Task.FromException<DashboardPanelData>(failure);

    public void Dispose() => Disposed = true;
}

/// <summary>A host wired to fakes: one <see cref="FakePanelContent"/> per panel id, a manual clock and a recorded log.</summary>
internal sealed class DashboardHostFixture : IDisposable
{
    public DashboardHostFixture(Func<string, bool>? hasView = null, bool withProbe = false)
    {
        HasView = hasView ?? (_ => true);
        Host = new DashboardHost(new DashboardHostOptions
        {
            Text = key => "T:" + key,
            Culture = CultureInfo.InvariantCulture,
            Clock = Clock,
            CreateContent = Create,
            LatestSnapshotStamp = withProbe ? ProbeAsync : null,
            ReportFailure = (what, ex) => Failures.Add((what, ex))
        });
    }

    public DashboardClock Clock { get; } = new();

    public DashboardHost Host { get; }

    public Func<string, bool> HasView { get; }

    /// <summary>Every content created, by panel id; a replaced panel's previous content stays in <see cref="Created"/>.</summary>
    public Dictionary<string, FakePanelContent> Contents { get; } = new(StringComparer.Ordinal);

    public List<FakePanelContent> Created { get; } = [];

    public List<(string What, Exception Failure)> Failures { get; } = [];

    /// <summary>What the snapshot probe answers; a throwing function makes the probe fail.</summary>
    public Func<string?> Stamp { get; set; } = () => "2026-12-01/1/Published";

    public int Probes { get; private set; }

    /// <summary>Called before the factory hands a new content to the host.</summary>
    public Action<string, FakePanelContent>? OnCreate { get; set; }

    public DashboardPanelSlot Slot(string id) => Host.Slots.Single(s => s.Id == id);

    public void Dispose() => Host.Dispose();

    private IDashboardPanelContent? Create(DashboardPanel panel, DashboardPanelDescriptor descriptor)
    {
        if (!HasView(panel.Type)) return null;
        var content = new FakePanelContent();
        OnCreate?.Invoke(panel.Id, content);
        Contents[panel.Id] = content;
        Created.Add(content);
        return content;
    }

    private Task<string?> ProbeAsync(CancellationToken cancellationToken)
    {
        Probes++;
        return Task.FromResult(Stamp());
    }
}

internal static class DashboardHostLayouts
{
    /// <summary>Today's four panels, readable by <see cref="DashboardTestSupport.ModulesOnly"/>.</summary>
    public static DashboardLayout TodaysFour() => DashboardTestSupport.Layout(
        DashboardTestSupport.Panel("p1", DashboardPanelCatalog.RisksOverTime, 6, 2),
        DashboardTestSupport.Panel("p2", DashboardPanelCatalog.VulnerabilitiesStats, 6, 2),
        DashboardTestSupport.Panel("p3", DashboardPanelCatalog.RisksPanel, 6, 2),
        DashboardTestSupport.Panel("p4", DashboardPanelCatalog.VulnerabilitiesSla, 6, 2));

    public static IReadOnlyList<DashboardPanelState> States(DashboardHost host) => host.Slots.Select(s => s.Status.State).ToList();
}
