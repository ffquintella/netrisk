using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.Dashboard;
using GUIClient.Tools.RiskIndex;
using ReactiveUI;

namespace GUIClient.ViewModels.Dashboard.Panels;

/// <summary>
/// <c>controls.security</c> (S61 §6.3, §10.1; T458, T459): the security controls by framework — how many controls each maps
/// and their mean maturity against the desired one — then the controls whose open risks sum highest. The route requires
/// <c>governance</c> and <c>riskmanagement</c>; it is read with the client call that keeps a 403 a refusal, so the host shows
/// "no access" rather than "no controls" (§6.6). Avalonia-free, so <c>GUIClient.Tests</c> covers it.
/// </summary>
public sealed class SecurityControlsPanelViewModel : ReactiveObject, IDashboardPanelContent
{
    public const string Route = "/Statistics/SecurityControls";

    private readonly IStatisticsService _statistics;
    private readonly CultureInfo _culture;
    private SecurityControlsView _view = new([], []);

    public SecurityControlsPanelViewModel(IStatisticsService statistics, TextLookup text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(text);
        _statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
        _culture = culture ?? throw new ArgumentNullException(nameof(culture));
        StrFramework = RiskText.Get(text, SecurityControlsFormatter.FrameworkKey);
        StrControls = RiskText.Get(text, SecurityControlsFormatter.ControlsKey);
        StrMaturity = RiskText.Get(text, SecurityControlsFormatter.MaturityKey);
        StrTopControls = RiskText.Get(text, SecurityControlsFormatter.TopControlsKey);
        StrControl = RiskText.Get(text, SecurityControlsFormatter.ControlKey);
        StrOpenRisk = RiskText.Get(text, SecurityControlsFormatter.OpenRiskKey);
    }

    public string StrFramework { get; }
    public string StrControls { get; }
    public string StrMaturity { get; }
    public string StrTopControls { get; }
    public string StrControl { get; }
    public string StrOpenRisk { get; }

    public SecurityControlsView View
    {
        get => _view;
        private set
        {
            this.RaiseAndSetIfChanged(ref _view, value);
            this.RaisePropertyChanged(nameof(Frameworks));
            this.RaisePropertyChanged(nameof(TopControls));
            this.RaisePropertyChanged(nameof(HasTopControls));
        }
    }

    public IReadOnlyList<FrameworkControlsRow> Frameworks => _view.Frameworks;

    public IReadOnlyList<ControlRiskRow> TopControls => _view.TopControls;

    public bool HasTopControls => _view.HasTopControls;

    public async Task<DashboardPanelData> LoadAsync(DashboardPanelLoad load, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(load);
        var statistics = await load.ReadAsync(Route, t => _statistics.GetSecurityControlStatisticsOrRefusalAsync(t),
            cancellationToken);
        View = statistics is null ? new SecurityControlsView([], []) : SecurityControlsFormatter.View(statistics, _culture);
        return View.HasData ? load.Loaded() : load.NoData(SecurityControlsFormatter.NoneKey);
    }
}
