using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Threading;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Dashboard;
using GUIClient.ViewModels.Dashboard.RiskIndex;

namespace GUIClient.ViewModels;

/// <summary>
/// The main dashboard (S61 §6.6, §6.7, §9.3): a host of panels, each loading, failing and refreshing on its own. This
/// view-model only wires <see cref="DashboardHost"/> — which holds every rule and is tested in <c>GUIClient.Tests</c> — to
/// the session, a UI-thread timer and the module's visibility. Until T455 persists a layout, the host shows the
/// permission-derived default (§6.5) and saves nothing.
/// </summary>
public class DashboardViewModel : ViewModelBase
{
    /// <summary>How often the host is asked what fell due; each panel's own cadence decides whether it reads.</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(10);

    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public string StrWelcome { get; } = Localizer["WelcomeMSG"];

    public string StrNoPanels { get; } = Localizer[DashboardHostTexts.NoPanels];

    public DashboardHost Host { get; }

    /// <summary>The panels in layout order.</summary>
    public ReadOnlyObservableCollection<DashboardPanelSlot> Panels => Host.Slots;

    public DashboardViewModel()
    {
        Host = new DashboardHost(new DashboardHostOptions
        {
            Text = Text,
            Culture = CultureInfo.CurrentCulture,
            CreateContent = DashboardPanelRegistry.Create,
            LatestSnapshotStamp = DashboardRiskIndexReads.LatestSnapshotStamp(Program.ServiceProvider),
            ReportFailure = (what, ex) => Logger.Warning("Dashboard read {What} failed: {Message}", what, ex.Message)
        });

        _timer = new DispatcherTimer { Interval = TickInterval };
        _timer.Tick += OnTick;
        AuthenticationService.AuthenticationSucceeded += OnAuthenticationSucceeded;
    }

    /// <summary>The module was shown or hidden (§6.7): hidden pauses the cadence, shown loads what fell due.</summary>
    public void SetVisible(bool visible)
    {
        if (_disposed) return;
        _ = Host.SetVisibleAsync(visible);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AuthenticationService.AuthenticationSucceeded -= OnAuthenticationSucceeded;
        _timer.Stop();
        _timer.Tick -= OnTick;
        Host.Dispose();
        base.Dispose();
    }

    private static string? Text(string key)
    {
        var localized = Localizer[key];
        return localized.ResourceNotFound ? null : localized.Value;
    }

    /// <summary>Every sign-in starts a session: another user must not see the previous one's panels or cached reads.</summary>
    private void OnAuthenticationSucceeded(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = StartAsync());

    private async Task StartAsync()
    {
        if (_disposed) return;
        var user = AuthenticationService.AuthenticatedUserInfo;
        Host.Start(user, DashboardHostLayout.DefaultFor(user, DashboardPanelRegistry.CanRender));
        _timer.Start();
        await Host.RefreshAsync();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_disposed) _ = Host.RefreshAsync();
    }
}
