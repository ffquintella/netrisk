using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Threading;
using ClientServices.Interfaces;
using GUIClient.Models;
using GUIClient.Navigation;
using GUIClient.Tools;
using GUIClient.Tools.Dashboard;
using GUIClient.ViewModels.Dashboard;
using GUIClient.ViewModels.Dashboard.RiskIndex;
using Microsoft.Extensions.DependencyInjection;

namespace GUIClient.ViewModels;

/// <summary>
/// The main dashboard (S61 §6.2, §6.6, §6.7, §9.3): a host of panels, each loading, failing and refreshing on its own,
/// in the layout the user chose. This view-model only wires <see cref="DashboardHost"/> and
/// <see cref="DashboardCustomisation"/> — which hold every rule and are tested in <c>GUIClient.Tests</c> — to the session,
/// a UI-thread timer, the module's visibility and the shell's unsaved-changes guard.
/// </summary>
public class DashboardViewModel : ViewModelBase, IModuleLeaveGuard
{
    /// <summary>How often the host is asked what fell due; each panel's own cadence decides whether it reads.</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(10);

    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public string StrWelcome { get; } = Localizer["WelcomeMSG"];

    public string StrNoPanels { get; } = Localizer[DashboardHostTexts.NoPanels];

    public DashboardHost Host { get; }

    /// <summary>The customise mode (T455): the header's [Customise], the edit toolbar and each panel's edit bar.</summary>
    public DashboardCustomisation Customisation { get; }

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
            SettingChoices = DashboardSettingChoiceProviders.For(Program.ServiceProvider, Text),
            ReportFailure = (what, ex) => Logger.Warning("Dashboard read {What} failed: {Message}", what, ex.Message)
        });

        Customisation = new DashboardCustomisation(Host, new DashboardCustomisationOptions
        {
            Layouts = GetService<IDashboardLayoutsService>(),
            Text = Text,
            Culture = CultureInfo.CurrentCulture,
            CanRender = DashboardPanelRegistry.CanRender,
            VisionOneConnection = DashboardVendorReads.VisionOneConnection(Program.ServiceProvider),
            Confirm = ConfirmationDialog.ConfirmAsync,
            ReportFailure = (what, ex) => Logger.Warning("Dashboard layout {What} failed: {Message}", what, ex.Message)
        });

        _timer = new DispatcherTimer { Interval = TickInterval };
        _timer.Tick += OnTick;
        AuthenticationService.AuthenticationSucceeded += OnAuthenticationSucceeded;
        LeaveGuards?.Register(AvaliableViews.Dashboard, this);
    }

    /// <summary>A host without the registry (design time, a test container) has no guard to register with.</summary>
    private static ModuleLeaveGuards? LeaveGuards => Program.ServiceProvider?.GetService<ModuleLeaveGuards>();

    /// <summary>§6.2: switching module or closing the window with an unsaved customisation asks first.</summary>
    public bool HasUnsavedChanges => !_disposed && Customisation.HasUnsavedChanges;

    public Task<bool> ConfirmLeaveAsync() => _disposed ? Task.FromResult(true) : Customisation.ConfirmLeaveAsync();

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
        LeaveGuards?.Unregister(AvaliableViews.Dashboard, this);
        _timer.Stop();
        _timer.Tick -= OnTick;
        Customisation.Dispose();
        Host.Dispose();
        base.Dispose();
    }

    private static string? Text(string key)
    {
        var localized = Localizer[key];
        return localized.ResourceNotFound ? null : localized.Value;
    }

    /// <summary>Every sign-in starts a session: another user must not see the previous one's panels, layout or reads.</summary>
    private void OnAuthenticationSucceeded(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = StartAsync());

    private async Task StartAsync()
    {
        if (_disposed) return;
        try
        {
            await Customisation.StartAsync(AuthenticationService.AuthenticatedUserInfo);
            if (_disposed) return;
            _timer.Start();
            await Host.RefreshAsync();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "The dashboard could not start");
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_disposed) _ = Host.RefreshAsync();
    }
}
