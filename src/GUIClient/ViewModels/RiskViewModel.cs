using GUIClient.Tools.Severity;
using GUIClient.ViewModels.Dialogs.Results;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs;
using GUIClient.Tools;
using GUIClient.Navigation;
using GUIClient.Tools.Navigation;
using GUIClient.ViewModels.Track9;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reactive;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ClientServices;
using ClientServices.Interfaces;
using ClientServices.Services;
using GUIClient.Views;
using DAL.Entities;
using GUIClient.Models;
using GUIClient.Models.Events;
using Model.DTO;
using Model.File;
using Model.Governance;
using Model.Risks;
using Model.Risks.Chain;
using RiskChainLevel = DAL.Enums.RiskChainLevel;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;
using Serilog;
using Tools.Risks;
using Tools.Security;

namespace GUIClient.ViewModels;

public class RiskViewModel: ViewModelBase, ISelectableModule
{

    #region CONSTS
    
        private const int _irpWindowWidth = 1000;
        private const int _irpWindowHeight = 900;
        
    #endregion
    
    #region LANGUAGE-STRINGS
    public string StrIdLabel => Localizer["Id"] + ": ";
    public string StrIrp => Localizer["IRP"];
    public string StrIrpDate => Localizer["IRPDate"] + ":";

    public string StrRisk { get; }
    public string StrDetails { get; }
    public string StrSubject { get; }
    public string StrCtrlNumber { get; }
    public string StrDate { get; }
    public string StrStatus { get; }
    public string StrSource { get; }
    public string StrCategory { get; }
    public string StrNotes { get; }
    public string StrOwner { get; }
    public string StrManager { get; }
    public string StrCreation { get; }
    public string StrSubmittedBy { get; }
    public string StrImpactTypes { get; }
    public string StrStatusFilter { get; }
    public string StrValue { get; }
    public string StrScoring { get; }
    public string StrProbability { get; }
    public string StrImpact { get; }
    public string StrMitigationNotPlanned { get; }
    public string StrMitigation { get; }
    public string StrUpdate { get; }
    public string StrStrategy { get; }
    public string StrProjected { get; }
    public string StrCost { get; }
    public string StrEffort { get; }
    public string StrClosed { get; }
    public string StrReopen { get; }

    /// <summary>Label of the Track 8 governance record button on the risk toolbar.</summary>
    public string StrGovernance { get; }

    public string StrResidual { get; }

    public string StrResidualDelta { get; }

    public string StrBusinessRank { get; }
    public string StrPlanMitigation { get; }
    public string StrReviseMitigation { get; }
    public string StrAddReview { get; }
    public string StrLifecycle { get; }
    public string StrCloseRisk { get; }
    public string StrReason { get; }
    public string StrFiles { get; }
    public string StrEntity { get; }
    public string StrSaveDocumentMsg { get; }
    public string StrAddDocumentMsg { get; }
    public string StrNew { get; }
    public string StrMitigationPlanned { get; }
    public string StrManagerReviewed { get; }
    public string StrReviewNotDonne { get; }
    public string StrLastReview { get; }
    public string StrNext { get; }
    public string StrReviewDecision { get; }
    public string StrNextStep { get; }
    public string StrVulnerabilities { get; } = Localizer["Vulnerabilities"];
    public string StrTitle { get; } = Localizer["Title"];
    public string StrScore { get; } = Localizer["Score"];
    public string StrFirstDetection { get; } = Localizer["FirstDetection"];
    public string StrFixTeam { get; } = Localizer["FixTeam"];
    public string StrAnalyst { get; } = Localizer["Analyst"];
    public string StrContributingRisk { get; } = Localizer["ContributingRisk"] + ": ";
    public string StrTotalScore { get; } = Localizer["TotalScore"] + ": ";
    public string StrNoIRPFound { get; } = Localizer["NoIRPFound"] ;
    public string StrApproved { get; } = Localizer["Approved"] + ": ";

    // Stage 9.1 (S41 §7) — the linkage chain block under the Entity row.
    public string StrLinkageChain { get; } = Localizer["LinkageChain"];
    public string StrChainObjective { get; } = Localizer["ChainLevelObjective"] + ":";
    public string StrChainProcess { get; } = Localizer["ChainLevelProcess"] + ":";
    public string StrChainItService { get; } = Localizer["ChainLevelItService"] + ":";
    public string StrChainData { get; } = Localizer["ChainLevelData"] + ":";
    public string StrChainAsset { get; } = Localizer["ChainLevelAsset"] + ":";
    public string StrChainNotInformed { get; } = Localizer["ChainNotInformed"];
    public string StrChainHostRedacted { get; } = Localizer["ChainHostRedacted"];
    public string StrEditChain { get; } = Localizer["EditChain"];

    // Stage 9.2 (S42 §7) — the structured scenario block, also under the Entity row.
    public string StrStructuredScenario { get; } = Localizer["StructuredScenario"];
    public string StrScenarioCause { get; } = Localizer["ScenarioCause"] + ":";
    public string StrScenarioVulnerability { get; } = Localizer["ScenarioVulnerability"] + ":";
    public string StrScenarioCentralEvent { get; } = Localizer["ScenarioCentralEvent"] + ":";
    public string StrScenarioConsequences { get; } = Localizer["ScenarioConsequences"] + ":";
    public string StrEvidenceConfidence { get; } = Localizer["EvidenceConfidence"] + ":";
    
    
    #endregion

    #region PROPERTIES



    private string _riskFilter = "";
    public string RiskFilter
    {
        get => _riskFilter;
        set
        {
            this.RaiseAndSetIfChanged(ref _riskFilter, value);
            ApplyFilter();
        }
    }
    
    private Hydrated.Risk? _hdRisk;
    public Hydrated.Risk? HdRisk
    {
        get => _hdRisk;
        set
        {
            if (_hdRisk != value)
            {
                // Unsubscribe from the old risk's PropertyChanged event
                if (_hdRisk != null)
                {
                    _hdRisk.RiskPropertyChanged -= Risk_PropertyChanged;
                }

                this.RaiseAndSetIfChanged(ref _hdRisk, value);

                // Subscribe to the new risk's PropertyChanged event
                if (_hdRisk != null)
                {
                    _hdRisk.RiskPropertyChanged += Risk_PropertyChanged;
                }
            }


            
        }
    }

    private string _selectedMitigationStrategy = "";

    public string SelectedMitigationStrategy
    {
        get => _selectedMitigationStrategy;
        set => this.RaiseAndSetIfChanged(ref _selectedMitigationStrategy, value);
    }

    private MgmtReview? _lastReview;
    public MgmtReview? LastReview
    {
        get => _lastReview!;
        set
        {
            if (value != null)
            {
                SelectedReviewer = UsersService.GetUserName(value.Reviewer);
            }else SelectedReviewer = null;
            this.RaiseAndSetIfChanged(ref _lastReview, value);
        }
    }

    private string _selectedMitigationCost = "";

    public string SelectedMitigationCost
    {
        get => _selectedMitigationCost;
        set => this.RaiseAndSetIfChanged(ref _selectedMitigationCost, value);
    }
    
    private int _selectedMitigationCostId = 0;

    public int SelectedMitigationCostId
    {
        get => _selectedMitigationCostId;
        set => this.RaiseAndSetIfChanged(ref _selectedMitigationCostId, value);
    }
    
    private bool _loadingSpinner = false;

    public bool LoadingSpinner
    {
        get => _loadingSpinner;
        set => this.RaiseAndSetIfChanged(ref _loadingSpinner, value);
    }
    
    private string _selectedMitigationEffort = "";

    public string SelectedMitigationEffort
    {
        get => _selectedMitigationEffort;
        set => this.RaiseAndSetIfChanged(ref _selectedMitigationEffort, value);
    }
    
    private int _selectedMitigationEffortId = 0;

    public int SelectedMitigationEffortId
    {
        get => _selectedMitigationEffortId;
        set => this.RaiseAndSetIfChanged(ref _selectedMitigationEffortId, value);
    }

    private string? _selectedReviewer;

    public string? SelectedReviewer
    {
        get => _selectedReviewer;
        set => this.RaiseAndSetIfChanged(ref _selectedReviewer, value);
    }

    private bool _selectedRiskHasIncidentResponsePlan;
    public bool SelectedRiskHasIncidentResponsePlan
    {
        get => _selectedRiskHasIncidentResponsePlan;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskHasIncidentResponsePlan, value);
    }
    
    private IncidentResponsePlan? _selectedRiskIncidentResponsePlan;
    public IncidentResponsePlan? SelectedRiskIncidentResponsePlan
    {
        get => _selectedRiskIncidentResponsePlan;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskIncidentResponsePlan, value);
    }

    // M72 D6: link an existing plan / unlink the plan. Both routes need the risk audience AND the plan permission
    // (RiskRecordAccess.CanLinkResponsePlan mirrors them); the choices are the plans the user can read.
    public string StrLinkExistingPlan { get; } = Localizer["LinkExistingPlanLabel"];
    public string StrUnlinkPlan { get; } = Localizer["UnlinkPlanLabel"];

    private bool _canLinkResponsePlan;
    public bool CanLinkResponsePlan
    {
        get => _canLinkResponsePlan;
        set => this.RaiseAndSetIfChanged(ref _canLinkResponsePlan, value);
    }

    private IReadOnlyList<IncidentResponsePlan> _linkablePlans = [];
    public IReadOnlyList<IncidentResponsePlan> LinkablePlans
    {
        get => _linkablePlans;
        set => this.RaiseAndSetIfChanged(ref _linkablePlans, value);
    }

    private IncidentResponsePlan? _selectedLinkablePlan;
    public IncidentResponsePlan? SelectedLinkablePlan
    {
        get => _selectedLinkablePlan;
        set => this.RaiseAndSetIfChanged(ref _selectedLinkablePlan, value);
    }
    
    private int? _selectedRiskId;
    public int? SelectedRiskId
    {
        get => _selectedRiskId;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskId, value);
    }

    private string? _selectedRiskCtrlNumber;
    public string? SelectedRiskCtrlNumber
    {
        get => _selectedRiskCtrlNumber;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskCtrlNumber, value);
    }

    private string? _selectedRiskStatus;
    public string? SelectedRiskStatus
    {
        get => _selectedRiskStatus;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskStatus, value);
    }

    private DateTime? _selectedRiskSubmissionDate;
    public DateTime? SelectedRiskSubmissionDate
    {
        get => _selectedRiskSubmissionDate;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskSubmissionDate, value);
    }

    private DateTime? _irpDate;
    public DateTime? IrpDate
    {
        get => _irpDate;
        set => this.RaiseAndSetIfChanged(ref _irpDate, value);
    }

    private bool _irpIsApproved;
    public bool IrpIsApproved
    {
        get => _irpIsApproved;
        set => this.RaiseAndSetIfChanged(ref _irpIsApproved, value);
    }

    private int _selectedVulnerabilityPage = 1;
    
    public int SelectedVulnerabilityPage
    {
        get => _selectedVulnerabilityPage;
        set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilityPage, value);
    }

    private int _totalSelectedVulnerabilities = 0;
    public int TotalSelectedVulnerabilities
    {
        get => _totalSelectedVulnerabilities;
        set => this.RaiseAndSetIfChanged(ref _totalSelectedVulnerabilities, value);
    }
    
    
    private Risk? _selectedRisk;
    private int _riskSelectionGeneration;
    public Risk? SelectedRisk
    {
        get => _selectedRisk;
        set
        {
            var generation = Interlocked.Increment(ref _riskSelectionGeneration);
            LoadingSpinner = true;
            this.RaiseAndSetIfChanged(ref _selectedRisk, value);
            this.RaisePropertyChanged(nameof(IsEditChainEnabled));

            var riskId = value?.Id;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!IsCurrentRiskSelection(generation, riskId)) return;
                _ = LoadSelectedRiskAsync(value, generation);
                _ = RiskTechniques.LoadAsync(riskId);
                _ = RiskAssessmentCitations.LoadAsync(riskId);
                _ = LoadTrack9RiskAsync(riskId);
            });
            this.RaisePropertyChanged(nameof(ScenarioCauseSummary));
            this.RaisePropertyChanged(nameof(ScenarioVulnerabilitySummary));
            this.RaisePropertyChanged(nameof(ScenarioCentralEventSummary));
            this.RaisePropertyChanged(nameof(ScenarioConsequencesSummary));
            this.RaisePropertyChanged(nameof(EvidenceConfidenceSummary));
            AgentWatch?.Refresh();
        }
    }

    /// <summary>T356: agent presence on the selected risk, and the refresh after an agent's change to any listed risk.</summary>
    public GUIClient.ViewModels.Agents.AgentItemWatcher? AgentWatch { get; }

    /// <summary>
    /// Replaces the one risk an agent changed with the server's copy, in place, so the list keeps its filter and the
    /// detail panel shows the new values (T356).
    /// </summary>
    private async Task RefreshRiskAfterAgentChangeAsync(int id)
    {
        if (AllRisks is null) return;
        var fresh = (await RisksService.GetAllRisksAsync(includeClosed: true)).FirstOrDefault(r => r.Id == id);
        if (fresh is null) return;
        if (AllRisks.All(r => r.Id != id))
        {
            // T354: a risk the agent created (the user approved it) joins the register list, highlighted (T356).
            AllRisks.Add(fresh);
            return;
        }
        var wasSelected = SelectedRisk?.Id == id;
        ReplaceRisk(AllRisks, id, fresh);
        if (!ReferenceEquals(Risks, AllRisks)) ReplaceRisk(Risks, id, fresh);
        if (wasSelected) SelectedRisk = fresh;
    }

    private static void ReplaceRisk(ObservableCollection<Risk> list, int id, Risk fresh)
    {
        for (var i = 0; i < list.Count; i++)
            if (list[i].Id == id) list[i] = fresh;
    }

    private bool IsCurrentRiskSelection(int generation, int? riskId) =>
        GUIClient.Tools.Track9.Track9RiskPresentation.IsLatestLoad(generation, _riskSelectionGeneration) &&
        (riskId is null
            ? SelectedRisk is null
            : GUIClient.Tools.Track9.Track9RiskPresentation.IsCurrentSelection(riskId.Value, SelectedRisk?.Id));

    private async Task LoadSelectedRiskAsync(Risk? risk, int generation)
    {
        var riskId = risk?.Id;
        try
        {
            if (!IsCurrentRiskSelection(generation, riskId)) return;
            ClearSelectedRiskDetail();
            if (risk is null) return;

            HdRisk = new Hydrated.Risk(risk);
            IsMitigationVisible = HdRisk.Mitigation is not null;
            HasReviews = HdRisk.LastReview is not null;
            LastReview = HdRisk.LastReview;
            SelectedRiskFiles = new ObservableCollection<FileListing>(HdRisk.Files);
            SelectedRiskId = risk.Id;
            SelectedRiskCtrlNumber = risk.ControlNumber;
            SelectedRiskStatus = risk.Status;
            SelectedRiskSubmissionDate = risk.SubmissionDate;
            SelectedVulnerabilityPage = 1;
            ProcessLifecycleButtons();

            var plan = await RisksService.GetIncidentResponsePlanAsync(risk.Id);
            if (!IsCurrentRiskSelection(generation, risk.Id)) return;
            ShowSelectedRiskPlan(plan);
            if (plan is null) await LoadLinkablePlansAsync();
            if (!IsCurrentRiskSelection(generation, risk.Id)) return;

            var page = await RisksService.GetOpenVulnerabilitiesPageAsync(risk.Id, 1, 10);
            if (!IsCurrentRiskSelection(generation, risk.Id)) return;
            SelectedVulnerabilities = new ObservableCollection<Vulnerability>(page.Item2);
            TotalSelectedVulnerabilities = page.Item1;

            await LoadSelectedRiskChainAsync(risk.Id, generation);
            if (IsCurrentRiskSelection(generation, risk.Id)) ProcessLifecycleButtons();
        }
        catch (Exception ex)
        {
            if (IsCurrentRiskSelection(generation, riskId))
                Logger.Error(ex, "Could not load the detail of risk {RiskId}", riskId);
        }
        finally
        {
            if (IsCurrentRiskSelection(generation, riskId)) LoadingSpinner = false;
        }
    }

    private void ClearSelectedRiskDetail()
    {
        HdRisk = null;
        IsMitigationVisible = false;
        HasReviews = false;
        SelectedReviewer = null;
        LastReview = null;
        SelectedRiskId = null;
        SelectedRiskCtrlNumber = null;
        SelectedRiskStatus = null;
        SelectedRiskSubmissionDate = null;
        SelectedRiskIncidentResponsePlan = null;
        SelectedRiskHasIncidentResponsePlan = false;
        SelectedRiskFiles = null;
        SelectedVulnerabilities = null;
        TotalSelectedVulnerabilities = 0;
        IrpDate = null;
        IrpIsApproved = false;
        SelectedRiskChain = null;
        ProcessLifecycleButtons();
    }

    // Stage 9.2 (S42 §7): an empty field reads "not informed" — the same words as an empty chain
    // level — rather than disappearing, so a legacy risk shows plainly that its scenario was never
    // structured. NULL confidence reads "not declared".
    public RiskMonitoringPanelViewModel Track9Monitoring { get; } = new();
    public string StrTrack9FlagFilter => Localizer["Track9FlagFilter"];
    public string StrTrack9FlagsUnavailable => Localizer["Track9FlagsUnavailable"];
    public string StrTrack9NoFlags => Localizer["Track9NoFlags"];
    private bool _track9FlagsLoaded;
    public bool Track9FlagsLoaded { get => _track9FlagsLoaded; private set => this.RaiseAndSetIfChanged(ref _track9FlagsLoaded, value); }
    private IReadOnlyDictionary<int, Model.RiskFlags.FlaggedRiskDto>? _track9FlagRows;
    private IReadOnlyDictionary<int, string> _track9FlagSummaries = new Dictionary<int, string>();
    public IReadOnlyDictionary<int, string> Track9FlagSummaries
    {
        get => _track9FlagSummaries;
        private set => this.RaiseAndSetIfChanged(ref _track9FlagSummaries, value);
    }
    public ObservableCollection<Track9FlagFilterOption> Track9FlagOptions { get; } = [];
    private Track9FlagFilterOption? _track9FlagFilter;
    public Track9FlagFilterOption? Track9FlagFilter
    {
        get => _track9FlagFilter;
        set { this.RaiseAndSetIfChanged(ref _track9FlagFilter, value); if (_allRisks != null) ApplyFilter(); }
    }
    private int _track9FlagGeneration;
    private async Task LoadTrack9FlagSummariesAsync()
    {
        var generation = System.Threading.Interlocked.Increment(ref _track9FlagGeneration);
        try
        {
            var rows = await GetService<IRiskFlagsService>().GetFlaggedAsync();
            if (generation != _track9FlagGeneration) return;
            _track9FlagRows = rows.ToDictionary(r => r.RiskId);
            Track9FlagSummaries = rows.ToDictionary(r => r.RiskId, r =>
                string.Join(", ", r.Flags.Select(f => (string)Localizer[GUIClient.Tools.Track9.Track9RiskPresentation.EnumKey(f)]))
                + (r.GateA ? " · " + Localizer["Track9GateA"] : string.Empty));
            Track9FlagsLoaded = true;
        }
        catch (Exception ex)
        {
            if (generation != _track9FlagGeneration) return;
            Logger.Warning(ex, "Could not load the register flags");
            _track9FlagRows = null;
            Track9FlagSummaries = new Dictionary<int, string>();
            Track9FlagsLoaded = false;
            _track9FlagFilter = Track9FlagOptions.FirstOrDefault();
            this.RaisePropertyChanged(nameof(Track9FlagFilter));
        }
        if (_allRisks != null) ApplyFilter();
    }

    public RiskFlagsPanelViewModel Track9Flags { get; } = new();
    public RiskTargetViewModel Track9Target { get; } = new();
    public RiskTailPanelViewModel Track9Tail { get; } = new();
    public ReassessmentQueueViewModel Track9Reassessments { get; } = new();
    public ArchiveReviewViewModel Track9Archive { get; } = new();
    public RiskRequirementsBlockViewModel Track9Requirements { get; } = new();
    public RiskAiModelsBlockViewModel Track9AiModels { get; } = new();
    public string StrTrack9Workspace => Localizer["Track9Workspace"];

    private bool _isTrack9Expanded;
    public bool IsTrack9Expanded
    {
        get => _isTrack9Expanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isTrack9Expanded, value);
            _ = LoadTrack9RiskAsync(SelectedRisk?.Id);
        }
    }

    private async Task LoadTrack9RiskAsync(int? riskId)
    {
        if (!IsTrack9Expanded) riskId = null;
        if (riskId is null)
        {
            Track9Reassessments.Clear();
            Track9Archive.Clear();
        }
        try
        {
            await Task.WhenAll(Track9Flags.LoadRiskAsync(riskId), Track9Target.LoadRiskAsync(riskId),
                Track9Tail.LoadRiskAsync(riskId), Track9Monitoring.LoadRiskAsync(riskId), (riskId is null ? Task.CompletedTask : Track9Reassessments.LoadRiskAsync(riskId)),
                (riskId is null ? Task.CompletedTask : Track9Archive.LoadRiskAsync(riskId)), Track9Requirements.LoadRiskAsync(riskId),
                Track9AiModels.LoadRiskAsync(riskId));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Could not load the governance detail of risk {RiskId}", riskId);
        }
    }

    public string ScenarioCauseSummary => RiskScenarioSummary.Field(SelectedRisk?.ScenarioCause, StrChainNotInformed);
    public string ScenarioVulnerabilitySummary => RiskScenarioSummary.Field(SelectedRisk?.ScenarioVulnerability, StrChainNotInformed);
    public string ScenarioCentralEventSummary => RiskScenarioSummary.Field(SelectedRisk?.ScenarioCentralEvent, StrChainNotInformed);
    public string ScenarioConsequencesSummary => RiskScenarioSummary.Field(SelectedRisk?.ScenarioConsequences, StrChainNotInformed);
    public string EvidenceConfidenceSummary => Localizer[RiskScenarioSummary.ConfidenceKey(SelectedRisk?.EvidenceConfidence)];
    
    private float _totalRiskScore;
    
    public float TotalRiskScore
    {
        get => _totalRiskScore;
        set => this.RaiseAndSetIfChanged(ref _totalRiskScore, value);
    }

    private float? _residualRiskScore;

    /// <summary>
    /// The post-treatment score (Track 8 milestone 8.2.2). Null when the calculation job has not
    /// derived one — which is not the same as zero, and the view hides the row rather than showing a
    /// number nobody computed.
    /// </summary>
    public float? ResidualRiskScore
    {
        get => _residualRiskScore;
        set
        {
            this.RaiseAndSetIfChanged(ref _residualRiskScore, value);
            this.RaisePropertyChanged(nameof(HasResidual));
            this.RaisePropertyChanged(nameof(ResidualDelta));
        }
    }

    public bool HasResidual => ResidualRiskScore is not null;

    /// <summary>Inherent minus residual — how much the treatment is claimed to have bought.</summary>
    public float? ResidualDelta =>
        ResidualRiskScore is null || HdRisk?.Scoring is null
            ? null
            : HdRisk.Scoring.CalculatedRisk - ResidualRiskScore;

    /// <summary>True when a business review campaign has ranked this risk (8.6.5).</summary>
    public bool HasBusinessRank => SelectedRisk?.BusinessRank is not null;

    private RiskChainDto? _selectedRiskChain;

    /// <summary>
    /// The selected risk's linkage chain (Stage 9.1, S41 §7), or null when it could not be read — the
    /// block is then hidden rather than claiming every level is "not informed".
    /// </summary>
    public RiskChainDto? SelectedRiskChain
    {
        get => _selectedRiskChain;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRiskChain, value);
            this.RaisePropertyChanged(nameof(ChainObjectiveSummary));
            this.RaisePropertyChanged(nameof(ChainProcessSummary));
            this.RaisePropertyChanged(nameof(ChainItServiceSummary));
            this.RaisePropertyChanged(nameof(ChainDataSummary));
            this.RaisePropertyChanged(nameof(ChainAssetSummary));
        }
    }

    public string ChainObjectiveSummary => ChainSummary(RiskChainLevel.Objective);
    public string ChainProcessSummary => ChainSummary(RiskChainLevel.Process);
    public string ChainItServiceSummary => ChainSummary(RiskChainLevel.ItService);
    public string ChainDataSummary => ChainSummary(RiskChainLevel.Data);
    public string ChainAssetSummary => ChainSummary(RiskChainLevel.Asset);

    private string ChainSummary(RiskChainLevel level) =>
        RiskChainSummary.ForLevel(SelectedRiskChain, level, StrChainNotInformed, StrChainHostRedacted);

    /// <summary>
    /// A risk is selected and the user is in the audience of <c>RequireRiskmanagement</c> — the
    /// <c>riskmanagement</c> permission or the <c>Administrator</c> role — the policy every chain
    /// endpoint carries.
    /// </summary>
    public bool IsEditChainEnabled =>
        SelectedRisk is not null && RiskChainAccess.CanEditChain(AutenticationService.AuthenticatedUserInfo);

    /// <summary>
    /// The scenario's MITRE ATT&amp;CK techniques (Stage 9.4, T302, S45 §7.3): a self-contained block with its
    /// own view-model, loaded on selection and hidden for anyone outside <c>RequireRiskmanagement</c>.
    /// </summary>
    public AttackTechniquesPanelViewModel RiskTechniques { get; } = new(AttackTechniqueTarget.Risk);

    /// <summary>M86 (T547, S72 D7): the assessment runs citing the selected risk, read-only, opening the run.</summary>
    public RiskAssessmentCitationsPanelViewModel RiskAssessmentCitations { get; } = new();
    
    private IReadOnlyDictionary<int, RiskScorePair> _scoreSummaries =
        new Dictionary<int, RiskScorePair>();

    /// <summary>
    /// Inherent and residual scores for the whole register, keyed by risk id (Track 8 milestone
    /// 8.2.3). The list item template reads it through <c>RiskScoreSummaryConverter</c>.
    ///
    /// Loaded once per register refresh in a single call rather than per row: the risk list is
    /// virtualised and a per-row fetch would be one request per scroll.
    /// </summary>
    public IReadOnlyDictionary<int, RiskScorePair> ScoreSummaries
    {
        get => _scoreSummaries;
        private set { this.RaiseAndSetIfChanged(ref _scoreSummaries, value); RefreshSeverityView(); }
    }

    private ObservableCollection<Risk>? _allRisks;
    
    public ObservableCollection<Risk>? AllRisks
    {
        get => _allRisks;
        set
        {
            if (value == null) return;
            Risks = value;
            this.RaiseAndSetIfChanged(ref _allRisks, value);
            RefreshSeverityView();
        }
    }

    private ObservableCollection<Risk> _risks = new ();
    
    public ObservableCollection<Risk> Risks
    {
        get => _risks;
        set => this.RaiseAndSetIfChanged(ref _risks, value);
    }

    private ObservableCollection<Vulnerability>? _selectedVulnerabilities;

    public ObservableCollection<Vulnerability>? SelectedVulnerabilities
    {
        get => _selectedVulnerabilities;
        set => this.RaiseAndSetIfChanged(ref _selectedVulnerabilities, value);
    }
    
    private ObservableCollection<FileListing>? _selectedRiskFiles;
    
    public ObservableCollection<FileListing>? SelectedRiskFiles
    {
        get => _selectedRiskFiles;
        set => this.RaiseAndSetIfChanged(ref _selectedRiskFiles, value);
    }

    // The bar under the list writes the risk record, so each button follows the policy of the API action it
    // ends in, failing closed (T328, Tools/RiskRecordAccess.cs).

    private bool _canSubmitRisk;

    /// <summary>Add and Edit: <c>submit_risks</c>.</summary>
    public bool CanSubmitRisk
    {
        get => _canSubmitRisk;
        set => this.RaiseAndSetIfChanged(ref _canSubmitRisk, value);
    }

    private bool _canCloseRisk;

    /// <summary>Close and Reopen: the Admin role claim or <c>close_risks</c>.</summary>
    public bool CanCloseRisk
    {
        get => _canCloseRisk;
        set => this.RaiseAndSetIfChanged(ref _canCloseRisk, value);
    }

    private bool _hasDeleteRiskPermission;

    /// <summary>Delete: the Admin role claim or <c>delete_risk</c>.</summary>
    public bool CanDeleteRisk
    {
        get => _hasDeleteRiskPermission;
        set => this.RaiseAndSetIfChanged(ref _hasDeleteRiskPermission, value);
    }

    private IImmutableSolidColorBrush _newFilterColor = Brushes.DodgerBlue;
    public IImmutableSolidColorBrush NewFilterColor
    {
        get => _newFilterColor;
        set => this.RaiseAndSetIfChanged(ref _newFilterColor, value);
    }
    
    private IImmutableSolidColorBrush _mitigationFilterColor = Brushes.DodgerBlue;
    public IImmutableSolidColorBrush MitigationFilterColor
    {
        get => _mitigationFilterColor;
        set => this.RaiseAndSetIfChanged(ref _mitigationFilterColor, value);
    }
    
    private IImmutableSolidColorBrush _reviewFilterColor = Brushes.DodgerBlue;
    public IImmutableSolidColorBrush ReviewFilterColor
    {
        get => _reviewFilterColor;
        set => this.RaiseAndSetIfChanged(ref _reviewFilterColor, value);
    }
    
    private IImmutableSolidColorBrush _closedFilterColor = Brushes.White;
    public IImmutableSolidColorBrush ClosedFilterColor
    {
        get => _closedFilterColor;
        set => this.RaiseAndSetIfChanged(ref _closedFilterColor, value);
    }



    private bool _isMitigationVisible;
    public bool IsMitigationVisible
    {
        get => _isMitigationVisible;
        set => this.RaiseAndSetIfChanged(ref _isMitigationVisible, value);
    }
    
    private bool _hasReviews;
    public bool HasReviews
    {
        get => _hasReviews;
        set => this.RaiseAndSetIfChanged(ref _hasReviews, value);
    }

    #region LIFECYCLE TOOLBAR

    // IX-6: every stage action of the risk lifecycle is visible on the module view's toolbar and
    // enabled per the risk's current state, modelled on the vulnerability triage toolbar. These
    // used to be 22px icon buttons buried in the scrolling detail pane, with Reopen dead.

    private bool _btPlanMitigationEnabled;
    public bool BtPlanMitigationEnabled
    {
        get => _btPlanMitigationEnabled;
        set => this.RaiseAndSetIfChanged(ref _btPlanMitigationEnabled, value);
    }

    private bool _btReviseMitigationEnabled;
    public bool BtReviseMitigationEnabled
    {
        get => _btReviseMitigationEnabled;
        set => this.RaiseAndSetIfChanged(ref _btReviseMitigationEnabled, value);
    }

    private bool _btAddReviewEnabled;
    public bool BtAddReviewEnabled
    {
        get => _btAddReviewEnabled;
        set => this.RaiseAndSetIfChanged(ref _btAddReviewEnabled, value);
    }

    private bool _btEditReviewEnabled;
    public bool BtEditReviewEnabled
    {
        get => _btEditReviewEnabled;
        set => this.RaiseAndSetIfChanged(ref _btEditReviewEnabled, value);
    }

    private bool _btCloseRiskEnabled;
    public bool BtCloseRiskEnabled
    {
        get => _btCloseRiskEnabled;
        set => this.RaiseAndSetIfChanged(ref _btCloseRiskEnabled, value);
    }

    private bool _btReopenEnabled;
    public bool BtReopenEnabled
    {
        get => _btReopenEnabled;
        set => this.RaiseAndSetIfChanged(ref _btReopenEnabled, value);
    }

    /// <summary>
    /// Recomputes which lifecycle stage actions are available for the selected risk. Called
    /// whenever the selection, its mitigation or its review changes, so the toolbar always
    /// reflects the current state rather than the state at selection time.
    /// </summary>
    private void ProcessLifecycleButtons()
    {
        var risk = SelectedRisk;
        var status = risk == null ? null : RiskHelper.GetRiskStatusFromName(risk.Status);
        var isClosed = status == RiskStatus.Closed;

        // A closed risk has exactly one exit: reopen it — which deletes the closure, so it is the close permission.
        BtReopenEnabled = risk != null && isClosed && CanCloseRisk;

        if (risk == null || isClosed)
        {
            BtPlanMitigationEnabled = false;
            BtReviseMitigationEnabled = false;
            BtAddReviewEnabled = false;
            BtEditReviewEnabled = false;
            BtCloseRiskEnabled = false;
            return;
        }

        BtPlanMitigationEnabled = !IsMitigationVisible;
        BtReviseMitigationEnabled = IsMitigationVisible;
        BtAddReviewEnabled = !HasReviews;
        BtEditReviewEnabled = HasReviews;

        // Closing is a permissioned action, and only meaningful for an open risk.
        BtCloseRiskEnabled = CanCloseRisk;
    }

    #endregion
    
    private bool _userHasPermissionToAccessIncidentResponsePlans;
    
    public bool UserHasPermissionToAccessIncidentResponsePlans
    {
        get => _userHasPermissionToAccessIncidentResponsePlans;
        set => this.RaiseAndSetIfChanged(ref _userHasPermissionToAccessIncidentResponsePlans, value);
    }

    private bool _userHasPermissionToDeleteIncidentResponsePlans;
    
    public bool UserHasPermissionToDeleteIncidentResponsePlans
    {
        get => _userHasPermissionToDeleteIncidentResponsePlans;
        set => this.RaiseAndSetIfChanged(ref _userHasPermissionToDeleteIncidentResponsePlans, value);
    }
    
    private bool _filterVisible;
    
    public bool FilterVisible
    {
        get => _filterVisible;
        set => this.RaiseAndSetIfChanged(ref _filterVisible, value);
    }

    private List<PlanningStrategy>? Strategies { get; set; }

    private List<MitigationCost>? Costs { get; set; }

    private List<MitigationEffort>? Efforts { get; set; }

    #endregion
    
    #region BUTTONS
    public ReactiveCommand<RxVoid, RxVoid> BtAddMitigationClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEditMitigationClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddRiskClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEditRiskClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadRiskClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteRiskClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCloseRiskClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReopenRiskClicked { get; }

    /// <summary>Opens the Track 8 governance record for the selected risk.</summary>
    public ReactiveCommand<RxVoid, RxVoid> BtGovernanceClicked { get; }

    /// <summary>Opens the Stage 9.1 linkage-chain editor for the selected risk.</summary>
    public ReactiveCommand<RxVoid, RxVoid> BtEditChainClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtNewFilterClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtMitigationFilterClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReviewFilterClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtClosedFilterClicked { get; }
    public ReactiveCommand<FileListing, RxVoid> BtFileDownloadClicked { get; }
    public ReactiveCommand<FileListing, RxVoid> BtFileDeleteClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtFileAddClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddReviewClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEditReviewClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddIncidentResponsePlanClicked { get; } 
    public ReactiveCommand<RxVoid, RxVoid> BtViewIncidentResponsePlanClicked { get; } 
    public ReactiveCommand<RxVoid, RxVoid> BtEditIncidentResponsePlanClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteIncidentResponsePlanClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtLinkExistingPlanClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtUnlinkPlanClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtFilterViewClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> PrevPage { get; }
    public ReactiveCommand<RxVoid, RxVoid> NextPage { get; }
    
    
    #endregion

    #region PRIVATE FIELDS
    
    private bool _initialized;

    /// <summary>The first load, started as the module is built or the user signs in; a link's selection waits for it.</summary>
    private Task? _firstLoad;
    private List<RiskStatus> _filterStatuses;
    #endregion
    
    #region EVENT HANDLERS

    private void Risk_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (HdRisk == null)
        {
            Log.Error("HdRisk should not be null here: NR001");
            return;
        }
        
        if (e.PropertyName == nameof(Hydrated.Risk.Files))
        {
            SelectedRiskFiles = new ObservableCollection<FileListing>(HdRisk.Files);
        }
        
        if (e.PropertyName == nameof(Hydrated.Risk.Mitigation))
        {
            if (HdRisk == null) return;
            // Handle the property change here
            

            if (HdRisk is { Mitigation: not null })
            {
                IsMitigationVisible = true;
                SelectedMitigationStrategy = Strategies!.Where(s => s.Value == HdRisk.Mitigation.PlanningStrategy)
                    .Select(s => s.Name).FirstOrDefault()!;
                SelectedMitigationCost = Costs!.Where(c => c.Value == HdRisk.Mitigation.MitigationCost)
                    .Select(c => c.Name)
                    .FirstOrDefault()!;
                SelectedMitigationCostId = HdRisk.Mitigation.MitigationCost;
                if (Efforts != null)
                    SelectedMitigationEffort = Efforts!.Where(ef => ef.Value == HdRisk.Mitigation.MitigationEffort)
                        .Select(c => c.Name)
                        .FirstOrDefault()!;
                SelectedMitigationEffortId = HdRisk.Mitigation.MitigationEffort;
            }else IsMitigationVisible = false;

            ProcessLifecycleButtons();
        }

        if (e.PropertyName == nameof(Hydrated.Risk.LastReview))
        {
            if (HdRisk == null) return;
            HasReviews = HdRisk.LastReview != null;
            ProcessLifecycleButtons();
            LastReview = HdRisk.LastReview;
            if (LastReview != null)
            {
                SelectedReviewer = UsersService.GetUserName(LastReview.Reviewer);
            }
        }

        if (e.PropertyName == nameof(Hydrated.Risk.Scoring))
        {
            float contributingScore = 0;
            var scoring = HdRisk!.Scoring;
            if (scoring.ContributingScore != null)
                contributingScore = (float) scoring.ContributingScore!.Value;

            if (contributingScore < scoring.CalculatedRisk) contributingScore = scoring.CalculatedRisk;

            TotalRiskScore =
                RiskCalculationTool.CalculateTotalRiskScore(scoring.CalculatedRisk, contributingScore);

            // Track 8 milestone 8.2.2. Read straight off the scoring row rather than recomputed:
            // the residual formula is a server-side, configurable strategy, and a client that
            // re-derived it would disagree with the appetite gate the moment somebody changed it.
            ResidualRiskScore = scoring.ResidualRisk;
        }

    }

    #endregion
    
    #region SERVICES
    private IDialogService DialogService { get; } = GetService<IDialogService>();

    private IRiskGovernanceService RiskGovernanceService { get; } = GetService<IRiskGovernanceService>();

    private IRiskChainService RiskChainService { get; } = GetService<IRiskChainService>();

    private IIncidentResponsePlansService _incidentResponsePlansService = GetService<IIncidentResponsePlansService>();
    
    private IRisksService? _risksServiceStore;
    
    private IRisksService RisksService
    {
        get
        {
            if (_risksServiceStore == null) _risksServiceStore = GetService<IRisksService>();
            return _risksServiceStore;
        }
    }
    
    private IAuthenticationService? _autenticationServiceStore;
    
    private IAuthenticationService AutenticationService
    {
        get
        {
            if (_autenticationServiceStore == null) _autenticationServiceStore = GetService<IAuthenticationService>();
            return _autenticationServiceStore;
        }
    }
    
    private IMitigationService? _mitigationServiceStore;
    
    private IMitigationService MitigationService
    {
        get
        {
            if (_mitigationServiceStore == null) _mitigationServiceStore = GetService<IMitigationService>();
            return _mitigationServiceStore;
        }
    }
    
    private IFilesService? _filesServiceStore;
    
    private IFilesService FilesService
    {
        get
        {
            if (_filesServiceStore == null) _filesServiceStore = GetService<IFilesService>();
            return _filesServiceStore;
        }
    }
    
    
    private IUsersService? _usersServiceStore;
    
    private IUsersService UsersService
    {
        get
        {
            if (_usersServiceStore == null) _usersServiceStore = GetService<IUsersService>();
            return _usersServiceStore;
        }
    }
    
    #endregion
    
    #region CONSTRUCTOR
    /// <summary>
    /// A risk opened from another module (S40 §10.3, IX-7): from the loaded register, else from the service's list; a risk
    /// outside the user's scope or missing is refused with a toast and nothing selected.
    /// </summary>
    public async Task<bool> SelectRecordAsync(int id, string? subView)
    {
        var risk = await RecordNavigation.FindAfterLoadAsync(_firstLoad, () => AllRisks, r => r.Id == id, async () =>
        {
            var all = await RisksService.GetAllRisksAsync();
            AllRisks = new ObservableCollection<Risk>(all);
            return all;
        }, ex => Logger.Warning("Risk {Id} could not be opened: {Message}", id, ex.Message));
        if (risk is null)
        {
            Toasts.Warning(Localizer[RecordNavigation.OutOfScopeKey]);
            return false;
        }

        if (!Risks.Contains(risk)) RiskFilter = "";
        SelectedRisk = risk;
        return true;
    }

    public RiskViewModel()
    {
        RegisterSelectableModule(AvaliableViews.Risk, this);
        AgentWatch = new GUIClient.ViewModels.Agents.AgentItemWatcher(GUIClient.Agents.AgentItemKinds.Risk,
            () => SelectedRisk?.Id, RefreshRiskAfterAgentChangeAsync);
        StrRisk = Localizer["Risk"];
        StrDetails= Localizer["Details"];
        StrSubject = Localizer["Subject"] + ": ";
        StrCtrlNumber = Localizer["CtrlNumber"] + ": ";
        StrDate = Localizer["Date"] + ". ";
        StrStatus = Localizer["Status"] + ": ";
        StrSource = Localizer["Source"] + ": ";
        StrCategory = Localizer["Category"] + ": ";
        StrNotes = Localizer["Notes"] + ": ";
        StrOwner = Localizer["Owner"] + ":";
        StrManager = Localizer["Manager"] + ":";
        StrCreation = Localizer["Creation"] + ":";
        StrSubmittedBy = Localizer["SubmittedBy"] + ":";
        StrImpactTypes = Localizer["ImpactTypes"] ;
        StrStatusFilter = Localizer["StatusFilter"] ;
        StrValue = Localizer["Value"] + ":";
        StrScoring = Localizer["Scoring"] + ":";
        StrProbability = Localizer["Probability"] + ":";
        StrImpact = Localizer["Impact"] + ":";
        StrMitigationNotPlanned = Localizer["MitigationNotPlannedMSG"];
        StrMitigation = Localizer["Mitigation"];
        StrUpdate = Localizer["Update"];
        StrStrategy = Localizer["Strategy"];
        StrProjected = Localizer["Projected"];
        StrCost = Localizer["Cost"];
        StrEffort = Localizer["Effort"];
        StrClosed = Localizer["Closed"].ToString().ToUpper();
        StrReopen = Localizer["Reopen"];
        StrGovernance = Localizer["Governance"];
        InitializeSeverityView();
        Track9FlagOptions.Add(new Track9FlagFilterOption(null, Localizer["Track9AllFlags"]));
        foreach (var flag in Model.RiskFlags.RiskFlagCatalogue.Flags)
            Track9FlagOptions.Add(new Track9FlagFilterOption(flag.Code,
                Localizer[GUIClient.Tools.Track9.Track9RiskPresentation.EnumKey(flag.Code)]));
        _track9FlagFilter = Track9FlagOptions[0];
        StrResidual = Localizer["Residual"] + ":";
        StrResidualDelta = Localizer["ResidualDelta"] + ":";
        StrBusinessRank = Localizer["BusinessRank"] + ":";
        StrPlanMitigation = Localizer["PlanMitigation"];
        StrReviseMitigation = Localizer["ReviseMitigation"];
        StrAddReview = Localizer["AddReview"];
        StrLifecycle = Localizer["RiskLifecycle"];
        StrCloseRisk = Localizer["CloseRisk"];
        StrReason = Localizer["Reason"] + ":";
        StrFiles = Localizer["Files"] + ":";
        StrSaveDocumentMsg = Localizer["SaveDocumentMSG"];
        StrAddDocumentMsg = Localizer["AddDocumentMSG"];
        StrEntity = Localizer["Entity"] + ":";
        StrNew = Localizer["New"];
        StrMitigationPlanned = Localizer["MitigationPlanned"];
        StrManagerReviewed = Localizer["ManagerReviewed"];
        StrReviewNotDonne = Localizer["ReviewNotDone"];
        StrLastReview = Localizer["LastReview"] + ":";
        StrNext = Localizer["Next"] + ":";
        StrReviewDecision = Localizer["ReviewDecision"] + ":";
        StrNextStep = Localizer["NextStep"] + ":";
        
        
        BtAddMitigationClicked = ReactiveCommand.CreateFromTask(ExecuteAddMitigationAsync);
        BtEditMitigationClicked = ReactiveCommand.CreateFromTask(ExecuteEditMitigationAsync);
        BtAddRiskClicked = ReactiveCommand.CreateFromTask(ExecuteAddRiskAsync);
        BtEditRiskClicked = ReactiveCommand.CreateFromTask(ExecuteEditRiskAsync);
        BtDeleteRiskClicked = ReactiveCommand.CreateFromTask(ExecuteDeleteRisk);
        BtCloseRiskClicked = ReactiveCommand.CreateFromTask(ExecuteCloseRiskAsync);
        BtReopenRiskClicked = ReactiveCommand.CreateFromTask(ExecuteReopenRiskAsync);
        BtGovernanceClicked = ReactiveCommand.CreateFromTask(ShowGovernanceDialogAsync);
        BtEditChainClicked = ReactiveCommand.CreateFromTask(ShowEditChainDialogAsync);
        BtReloadRiskClicked = ReactiveCommand.CreateFromTask(ExecuteReloadRiskAsync);
        BtNewFilterClicked = ReactiveCommand.Create(ApplyNewFilter);
        BtMitigationFilterClicked = ReactiveCommand.Create(ApplyMitigationFilter);
        BtReviewFilterClicked = ReactiveCommand.Create(ApplyReviewFilter);
        BtClosedFilterClicked = ReactiveCommand.Create(ApplyClosedFilter);
        BtFileDownloadClicked = ReactiveCommand.CreateFromTask<FileListing>(ExecuteFileDownloadAsync);
        BtFileDeleteClicked = ReactiveCommand.CreateFromTask<FileListing>(ExecuteFileDeleteAsync);
        BtFileAddClicked = ReactiveCommand.CreateFromTask(ExecuteFileAddAsync);
        BtAddReviewClicked = ReactiveCommand.CreateFromTask(ExecuteAddReviewAsync);
        BtEditReviewClicked = ReactiveCommand.CreateFromTask(ExecuteEditReviewAsync);
        BtAddIncidentResponsePlanClicked = ReactiveCommand.CreateFromTask(ExecuteAddIncidentResponsePlanAsync);
        BtViewIncidentResponsePlanClicked = ReactiveCommand.CreateFromTask(ExecuteViewIncidentResponsePlanAsync);
        BtEditIncidentResponsePlanClicked = ReactiveCommand.CreateFromTask(ExecuteEditIncidentResponsePlanAsync);
        BtDeleteIncidentResponsePlanClicked = ReactiveCommand.CreateFromTask(ExecuteDeleteIncidentResponsePlanAsync);
        BtLinkExistingPlanClicked = ReactiveCommand.CreateFromTask(ExecuteLinkExistingPlanAsync,
            this.WhenAnyValue(x => x.CanLinkResponsePlan, x => x.SelectedLinkablePlan,
                (can, plan) => can && plan is not null));
        BtUnlinkPlanClicked = ReactiveCommand.CreateFromTask(ExecuteUnlinkPlanAsync,
            this.WhenAnyValue(x => x.CanLinkResponsePlan));
        BtFilterViewClicked = ReactiveCommand.Create(ExecuteShowFilter);
        PrevPage = ReactiveCommand.CreateFromTask(ExecutePrevPage);
        NextPage = ReactiveCommand.CreateFromTask(ExecuteNextPage);
            
        _filterStatuses = new List<RiskStatus>()
        {
            RiskStatus.New,
            RiskStatus.ManagementReview,
            RiskStatus.MitigationPlanned
        };

        AutenticationService.AuthenticationSucceeded += (_, _) =>
        {
            if(AutenticationService.AuthenticatedUserInfo == null) return;

            if(AutenticationService.AuthenticatedUserInfo.UserPermissions!.Contains("riskmanagement"))
                _firstLoad = InitializeAsync();
            
            CanSubmitRisk = RiskRecordAccess.CanSubmit(AutenticationService.AuthenticatedUserInfo);
            CanCloseRisk = RiskRecordAccess.CanClose(AutenticationService.AuthenticatedUserInfo);
            CanDeleteRisk = RiskRecordAccess.CanDelete(AutenticationService.AuthenticatedUserInfo);
            ProcessLifecycleButtons();

            UserHasPermissionToAccessIncidentResponsePlans = PermissionTool.VerifyPermission("incident-response-plans",
                AutenticationService.AuthenticatedUserInfo);
            
            UserHasPermissionToDeleteIncidentResponsePlans = PermissionTool.VerifyPermission("irp-delete", AutenticationService.AuthenticatedUserInfo);

            CanLinkResponsePlan = RiskRecordAccess.CanLinkResponsePlan(AutenticationService.AuthenticatedUserInfo);

        };
        
    }
    #endregion

    #region METHODS

    private async Task ExecutePrevPage()
    {
        if(SelectedRisk == null) return;

        if (SelectedVulnerabilityPage > 1)
        {
            var generation = _riskSelectionGeneration;
            var riskId = SelectedRisk.Id;
            SelectedVulnerabilityPage--;
            var page = SelectedVulnerabilityPage;
            var pageTuple = await RisksService.GetOpenVulnerabilitiesPageAsync(riskId, page, 10);
            if (!IsCurrentRiskSelection(generation, riskId) || SelectedVulnerabilityPage != page) return;
            SelectedVulnerabilities = new ObservableCollection<Vulnerability>(pageTuple.Item2);
            TotalSelectedVulnerabilities = pageTuple.Item1;
        }
    }

    private async Task ExecuteNextPage()
    {
        if(SelectedRisk == null) return;

        if (SelectedVulnerabilityPage * 10 <= TotalSelectedVulnerabilities)
        {
            var generation = _riskSelectionGeneration;
            var riskId = SelectedRisk.Id;
            SelectedVulnerabilityPage++;
            var page = SelectedVulnerabilityPage;
            var pageTuple = await RisksService.GetOpenVulnerabilitiesPageAsync(riskId, page, 10);
            if (!IsCurrentRiskSelection(generation, riskId) || SelectedVulnerabilityPage != page) return;
            SelectedVulnerabilities = new ObservableCollection<Vulnerability>(pageTuple.Item2);
            TotalSelectedVulnerabilities = pageTuple.Item1;
        }

    }
    private void ApplyNewFilter()
    {
        if (_filterStatuses.Any(s => s == RiskStatus.New))
        {
            NewFilterColor = Brushes.White;
            _filterStatuses.Remove(RiskStatus.New);
            ApplyFilter();
        }
        else
        {
            NewFilterColor = Brushes.DodgerBlue;
            _filterStatuses.Add(RiskStatus.New);
            ApplyFilter();
        }
    }
    
    private void ApplyMitigationFilter()
    {
        if (_filterStatuses.Any(s => s == RiskStatus.MitigationPlanned))
        {
            MitigationFilterColor = Brushes.White;
            _filterStatuses.Remove(RiskStatus.MitigationPlanned);
            ApplyFilter();
        }
        else
        {
            MitigationFilterColor = Brushes.DodgerBlue;
            _filterStatuses.Add(RiskStatus.MitigationPlanned);
            ApplyFilter();
        }
    }
    
    private void ApplyReviewFilter()
    {
        if (_filterStatuses.Any(s => s == RiskStatus.ManagementReview))
        {
            ReviewFilterColor = Brushes.White;
            _filterStatuses.Remove(RiskStatus.ManagementReview);
            ApplyFilter();
        }
        else
        {
            ReviewFilterColor = Brushes.DodgerBlue;
            _filterStatuses.Add(RiskStatus.ManagementReview);
            ApplyFilter();
        }
    }
    
    private void ApplyClosedFilter()
    {
        if (_filterStatuses.Any(s => s == RiskStatus.Closed))
        {
            ClosedFilterColor = Brushes.White;
            _filterStatuses.Remove(RiskStatus.Closed);
            _= LoadRisksAsync();
            ApplyFilter();
        }
        else
        {
            ClosedFilterColor = Brushes.DodgerBlue;
            _filterStatuses.Add(RiskStatus.Closed);
            _= LoadRisksAsync(true);
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        var regex = new Regex(@"\s*id\s*=\s*(?<id>\d*)\s*", RegexOptions.IgnoreCase);
        var match = regex.Match(_riskFilter);

        int? id = null;
        if (match.Success)
        {
            Log.Debug("regex filter found");
            
            var idStr = match.Groups["id"].Value;
            if (int.TryParse(idStr, out var idInt))
            {
                id = idInt;
            }
        }

        if (id != null)
        {
            var cleanFilter = Regex.Replace(_riskFilter, @"id\s*=\s*\d*", "", RegexOptions.IgnoreCase);
            Risks = new ObservableCollection<Risk>(_allRisks!.Where(r => r.Id == id.Value 
                                                                         && r.Subject.Contains(cleanFilter) && _filterStatuses.Any(s => r.Status == RiskHelper.GetRiskStatusName(s))));
        }
        else
        {
            Risks = new ObservableCollection<Risk>(_allRisks!.Where(r => r.Subject.ToLower().Contains(_riskFilter.ToLower()) 
                                                                         && _filterStatuses.Any(s => r.Status == RiskHelper.GetRiskStatusName(s))));
        }
        if (Track9FlagFilter?.Code is { } selectedFlag)
            Risks = new ObservableCollection<Risk>(Risks!.Where(r =>
                GUIClient.Tools.Track9.Track9RegisterFlags.Matches(r.Id, selectedFlag, _track9FlagRows)));

        // S83: the shell's severity filter, last so it narrows whatever the screen's own filters let through.
        if (_severityFilter.IsActive)
            Risks = new ObservableCollection<Risk>(Risks!.Where(r =>
                _severityFilter.Matches(RiskRegisterSeverity.Of(r.Id, ScoreSummaries))));
        RaiseSeverityViewChanged();
    }

    private void CleanFilters()
    {
        _filterStatuses = new List<RiskStatus>()
        {
            RiskStatus.New,
            RiskStatus.ManagementReview,
            RiskStatus.MitigationPlanned
        };
        ClosedFilterColor = Brushes.White;
        ReviewFilterColor = Brushes.DodgerBlue;
        MitigationFilterColor = Brushes.DodgerBlue;
        NewFilterColor = Brushes.DodgerBlue; 
        ApplyFilter();
        
    }

    private async Task ExecuteFileDeleteAsync(FileListing listing)
    {
        try
        {
            if (await ConfirmationDialog.ConfirmDeleteAsync(listing.Name))
            {
                FilesService.DeleteFile(listing.UniqueName);

                if (SelectedRiskFiles == null) throw new Exception("Unexpected error deleting file");

                SelectedRiskFiles.Remove(listing);

                HdRisk!.Files.Remove(listing);
            }



        }
        catch (Exception ex)
        {
            var msgSelect = MessageBoxManager
                .GetMessageBoxStandard(   new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["FileDeletionErrorMSG"] + " :" + ex.Message ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgSelect.ShowAsync();
        }
        
    }

    private async Task ExecuteFileAddAsync()
    {
        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;
        
        var file = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions()
        {
            Title = StrAddDocumentMsg,
        });

        if (file.Count == 0) return;

        if (SelectedRisk == null) return;

        try
        {
            var result = await FilesService.UploadFileAsync(file.First().Path, SelectedRisk.Id,
                AutenticationService.AuthenticatedUserInfo!.UserId!.Value, FileCollectionType.RiskFile);

            SelectedRiskFiles ??= new ObservableCollection<FileListing>();
            SelectedRiskFiles.Add(result);

            HdRisk!.Files.Add(result);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error uploading file to risk {Id}", SelectedRisk.Id);

            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorUploadingFileMSG"],
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }
    }

    /// <summary>
    /// Opens one risk's governance record (Track 8): the acceptance in force and its history, both
    /// scores, the counter-signature a threshold-crossing review is waiting for, the treatment tasks,
    /// quantitative scoring and the field-level change history.
    ///
    /// A dialog rather than more panels on the risk editor, which is already the largest view in the
    /// application — and these are read together, because "is this accepted, by whom, until when, and
    /// what is anybody doing about it" is one question.
    /// </summary>
    private async Task ShowGovernanceDialogAsync()
    {
        if (SelectedRisk == null) return;

        var result = await DialogService
            .ShowDialogAsync<RiskGovernanceDialogResult, RiskGovernanceDialogParameter>(
                nameof(RiskGovernanceViewModel),
                new RiskGovernanceDialogParameter
                {
                    RiskId = SelectedRisk.Id,
                    RiskSubject = SelectedRisk.Subject
                });

        // A new acceptance changes the risk's status and a quantitative run rewrites its score, so
        // the row is reloaded rather than left showing what it said before the dialog opened.
        if (result is null or { AcceptanceChanged: false, ScoresChanged: false }) return;

        await ExecuteReloadRiskAsync();
    }

    /// <summary>
    /// Reads the selected risk's chain (Stage 9.1). A failure — a user outside the
    /// <c>riskmanagement</c> audience gets 403 — hides the block instead of failing the whole detail.
    /// </summary>
    private async Task LoadSelectedRiskChainAsync(int riskId, int? expectedGeneration = null)
    {
        var generation = expectedGeneration ?? _riskSelectionGeneration;
        try
        {
            var chain = await RiskChainService.GetRiskChainAsync(riskId);

            // The user may have moved A -> B -> A while the chain was loading. The id alone cannot
            // distinguish that stale A response, so both the selection and its generation are checked.
            if (IsCurrentRiskSelection(generation, riskId)) SelectedRiskChain = chain;
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not load the linkage chain of risk {Id}: {Message}", riskId, ex.Message);
            if (IsCurrentRiskSelection(generation, riskId)) SelectedRiskChain = null;
        }
    }

    /// <summary>
    /// Opens the chain editor (Stage 9.1, S41 §7). Edits there are saved immediately, so the result
    /// only says whether the block has to be re-read.
    /// </summary>
    private async Task ShowEditChainDialogAsync()
    {
        if (SelectedRisk == null || !IsEditChainEnabled) return;

        var riskId = SelectedRisk.Id;

        var result = await DialogService
            .ShowDialogAsync<EditRiskChainDialogResult, EditRiskChainDialogParameter>(
                nameof(EditRiskChainDialogViewModel),
                new EditRiskChainDialogParameter { RiskId = riskId, RiskSubject = SelectedRisk.Subject });

        if (result is not { Changed: true }) return;

        await LoadSelectedRiskChainAsync(riskId);
    }

    private Task ExecuteAddReviewAsync() => ShowMgmtReviewDialogAsync(OperationType.Create);

    private Task ExecuteEditReviewAsync() => ShowMgmtReviewDialogAsync(OperationType.Edit);

    private async Task ShowMgmtReviewDialogAsync(OperationType operation)
    {
        if (SelectedRisk == null) return;

        var result = await DialogService
            .ShowDialogAsync<MgmtReviewDialogResult, MgmtReviewDialogParameter>(
                nameof(EditMgmtReviewViewModel),
                new MgmtReviewDialogParameter { Operation = operation, RiskId = SelectedRisk.Id });

        if (result?.Action != ResultActions.Ok || result.SavedReview == null) return;

        ApplyMgmtReviewSaved(result.SavedReview);

        await OfferNextStepAsync(result);
    }

    /// <summary>
    /// IX-2: the caller updates its own collection in place from the dialog's typed result,
    /// rather than the dialog reaching into the parent through an event.
    /// </summary>
    private void ApplyMgmtReviewSaved(MgmtReview review)
    {
        LastReview = review;

        if (SelectedRisk == null) return;

        var risk = SelectedRisk;
        risk.Status = RiskHelper.GetRiskStatusName(RiskStatus.ManagementReview);
        RisksService.SaveRisk(risk);

        var idx = Risks!.IndexOf(risk);
        if (idx >= 0) Risks[idx] = risk;
        SelectedRisk = risk;

        this.RaisePropertyChanged(nameof(SelectedRisk));
        this.RaisePropertyChanged(nameof(Risks));
    }

    /// <summary>
    /// IX-6 next-step affordance: the review's chosen next step used to be captured as data and
    /// then ignored. Now the stage that just committed offers the stage it points at.
    /// </summary>
    private async Task OfferNextStepAsync(MgmtReviewDialogResult result)
    {
        var nextStep = result.NextStep;
        if (nextStep == null || string.IsNullOrWhiteSpace(result.NextStepName)) return;

        var followUp = NextStepFollowUp(nextStep.Value);
        if (followUp == null) return;

        var accepted = await ConfirmationDialog.ConfirmAsync(
            Localizer["NextStep"],
            string.Format(Localizer["NextStepPromptMSG"], result.NextStepName));

        if (!accepted) return;

        await followUp();
    }

    /// <summary>
    /// Maps a review's next-step value to the stage that carries it out, or <c>null</c> when the
    /// next step needs no immediate action in the app.
    /// </summary>
    private Func<Task>? NextStepFollowUp(int nextStep) =>
        RiskHelper.GetNextStepAction(nextStep) switch
        {
            RiskNextStepAction.PlanMitigation => ExecuteAddMitigationAsync,
            RiskNextStepAction.ReviseMitigation => ExecuteEditMitigationAsync,
            RiskNextStepAction.CloseRisk => ExecuteCloseRiskAsync,
            _ => null
        };

    private async Task ExecuteFileDownloadAsync(FileListing listing)
    {

        var storageProvider = StorageProviderAccessor.Current;
        if (storageProvider == null) return;

        if (listing.Type == null)
        {
            Log.Error("File listing type is null: NR003");
            throw new NullReferenceException("File listing type is null");
        }
        
        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = StrSaveDocumentMsg,
            DefaultExtension = FilesService.ConvertTypeToExtension(listing.Type),
            SuggestedFileName = listing.Name + FilesService.ConvertTypeToExtension(listing.Type),
            
        });

        if (file == null) return;
            
        _= FilesService.DownloadFileAsync(listing.UniqueName, file.Path);
        
    }

    private Task ExecuteAddMitigationAsync() =>
        ShowMitigationDialogAsync(OperationType.Create);
    
    private Task ExecuteAddIncidentResponsePlanAsync() =>
        ShowIncidentResponsePlanDialogAsync(OperationType.Create);

    private Task ExecuteViewIncidentResponsePlanAsync() =>
        ShowIncidentResponsePlanDialogAsync(OperationType.View);

    private Task ExecuteEditIncidentResponsePlanAsync() =>
        ShowIncidentResponsePlanDialogAsync(OperationType.Edit);

    /// <summary>
    /// IX-1: the plan window is now a modal dialog opened through <see cref="IDialogService"/>,
    /// sized by its own XAML. It used to open modeless while its task children were modal.
    /// </summary>
    private async Task ShowIncidentResponsePlanDialogAsync(OperationType operation)
    {
        if (SelectedRisk == null) return;

        if (operation == OperationType.Create && SelectedRiskIncidentResponsePlan != null) return;

        if (operation != OperationType.Create && SelectedRiskIncidentResponsePlan == null)
        {
            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["OperationNotValidForThisRiskMSG"],
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
            return;
        }

        var result = await DialogService
            .ShowDialogAsync<IrpDialogResult, IrpDialogParameter>(
                nameof(IncidentResponsePlanViewModel),
                new IrpDialogParameter
                {
                    Operation = operation,
                    RelatedRisk = SelectedRisk,
                    Plan = operation == OperationType.Create ? null : SelectedRiskIncidentResponsePlan
                });

        if (result?.Action != ResultActions.Ok) return;

        _readablePlans = null;
        var selectedRiskId = SelectedRisk.Id;
        await ExecuteReloadRiskAsync();
        SelectedRisk = Risks!.FirstOrDefault(r => r.Id == selectedRiskId);
    }

    /// <summary>Shows <paramref name="plan"/> (or "no plan") in the plan block of the selected risk.</summary>
    private void ShowSelectedRiskPlan(IncidentResponsePlan? plan)
    {
        SelectedRiskIncidentResponsePlan = plan;
        IrpDate = plan?.LastUpdate;
        IrpIsApproved = plan?.HasBeenApproved ?? false;
        SelectedRiskHasIncidentResponsePlan = plan is not null;
    }

    // The plans the user can read, fetched once and dropped whenever a plan is created, deleted, linked or unlinked.
    private List<IncidentResponsePlan>? _readablePlans;

    /// <summary>
    /// Fills the "link an existing plan" choices — only for a user who may link (M72 D6), so a user without the plan
    /// permission never asks the plan list for anything.
    /// </summary>
    private async Task LoadLinkablePlansAsync()
    {
        SelectedLinkablePlan = null;
        if (!CanLinkResponsePlan)
        {
            LinkablePlans = [];
            return;
        }

        try
        {
            _readablePlans ??= await _incidentResponsePlansService.GetAllAsync() ?? [];
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not load the response plans to link: {Message}", ex.Message);
            _readablePlans = null;
        }

        LinkablePlans = RiskReviewChoices.LinkablePlans(_readablePlans);
    }

    /// <summary>Reads the selected risk's plan again after a link or an unlink, and refreshes the choices.</summary>
    private async Task RefreshSelectedRiskPlanAsync(int riskId)
    {
        _readablePlans = null;
        var plan = await RisksService.GetIncidentResponsePlanAsync(riskId);
        if (SelectedRisk?.Id != riskId) return;
        ShowSelectedRiskPlan(plan);
        if (plan is null) await LoadLinkablePlansAsync();
    }

    private async Task ExecuteLinkExistingPlanAsync()
    {
        if (SelectedRisk is null || SelectedLinkablePlan is null || !CanLinkResponsePlan) return;
        var riskId = SelectedRisk.Id;

        try
        {
            await RisksService.AssociateRiskToIncidentResponsePlanAsync(riskId, SelectedLinkablePlan.Id);
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not link a response plan to risk {RiskId}: {Message}", riskId, ex.Message);
            await ShowPlanLinkErrorAsync();
        }

        await RefreshSelectedRiskPlanAsync(riskId);
    }

    private async Task ExecuteUnlinkPlanAsync()
    {
        if (SelectedRisk is null || SelectedRiskIncidentResponsePlan is null || !CanLinkResponsePlan) return;
        var riskId = SelectedRisk.Id;

        var confirm = await MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Warning"],
                ContentMessage = string.Format(Localizer["UnlinkPlanConfirmMSG"], SelectedRiskIncidentResponsePlan.Name),
                Icon = Icon.Question,
                ButtonDefinitions = ButtonEnum.YesNo,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            })
            .ShowAsync();
        if (confirm != ButtonResult.Yes) return;

        try
        {
            await RisksService.UnlinkIncidentResponsePlanAsync(riskId);
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not unlink the response plan of risk {RiskId}: {Message}", riskId, ex.Message);
            await ShowPlanLinkErrorAsync();
        }

        await RefreshSelectedRiskPlanAsync(riskId);
    }

    private static Task ShowPlanLinkErrorAsync() => ShowPlanErrorAsync(Localizer["PlanLinkErrorMSG"]);

    private static Task ShowPlanErrorAsync(string message) => MessageBoxManager
        .GetMessageBoxStandard(new MessageBoxStandardParams
        {
            ContentTitle = Localizer["Error"],
            ContentMessage = message,
            Icon = Icon.Error,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        })
        .ShowAsync();

    private async Task ExecuteDeleteIncidentResponsePlanAsync()
    {
        if (SelectedRiskIncidentResponsePlan is not { } plan) return;

        if (await ConfirmationDialog.ConfirmDeleteAsync(plan.Name, Localizer["IRPDeleteConfirmationMSG"]))
        {
            try
            {
                // Awaited: the server refuses a plan a risk outside the user's scope uses, and the screen must keep it then.
                await _incidentResponsePlansService.DeleteAsync(plan.Id);
            }
            catch (Exception ex)
            {
                Log.Error("Error deleting IRP with id:{Id} details: {Details}", plan.Id, ex.Message);
                await ShowPlanErrorAsync(Localizer["PlanDeleteErrorMSG"]);
                return;
            }

            _readablePlans = null;
            if (SelectedRiskIncidentResponsePlan?.Id != plan.Id) return; // another risk was selected meanwhile
            SelectedRiskIncidentResponsePlan = null;
            SelectedRiskHasIncidentResponsePlan = false;
        }
    }

    private async Task ExecuteCloseRiskAsync()
    {
        if (SelectedRisk == null) return;

        var result = await DialogService
            .ShowDialogAsync<CloseRiskDialogResult, CloseRiskDialogParameter>(
                nameof(CloseRiskViewModel),
                new CloseRiskDialogParameter { Risk = SelectedRisk, Register = AllRisks?.ToList() });

        if (result?.Action != ResultActions.Ok) return;

        await ExecuteReloadRiskAsync();
        CleanFilters();
    }
    
    private Task ExecuteEditMitigationAsync() =>
        ShowMitigationDialogAsync(OperationType.Edit);

    private async Task ShowMitigationDialogAsync(OperationType operation)
    {
        if (SelectedRisk == null) return;

        var result = await DialogService
            .ShowDialogAsync<MitigationDialogResult, MitigationDialogParameter>(
                nameof(EditMitigationViewModel),
                new MitigationDialogParameter
                {
                    Operation = operation,
                    RiskId = SelectedRisk.Id,
                    Mitigation = operation == OperationType.Edit ? HdRisk?.Mitigation : null
                });

        if (result?.Action != ResultActions.Ok) return;

        var selectedRiskId = SelectedRisk.Id;
        await ExecuteReloadRiskAsync();
        CleanFilters();
        SelectedRisk = Risks!.FirstOrDefault(r => r.Id == selectedRiskId);
    }

    private async Task ExecuteReopenRiskAsync()
    {
        if (SelectedRisk == null) return;

        var confirm = await MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Warning"],
                ContentMessage = string.Format(Localizer["ReopenRiskConfirmMSG"], SelectedRisk.Subject),
                Icon = Icon.Question,
                ButtonDefinitions = ButtonEnum.YesNo,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            })
            .ShowAsync();

        if (confirm != ButtonResult.Yes) return;

        var reopenedId = SelectedRisk.Id;

        try
        {
            await RisksService.ReopenRiskAsync(reopenedId);
        }
        catch (Exception ex)
        {
            Logger.Error("Error reopening risk {Id}: {Message}", reopenedId, ex.Message);

            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorReopeningRiskMSG"] + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
            return;
        }

        await ExecuteReloadRiskAsync();
        CleanFilters();
        SelectedRisk = Risks!.FirstOrDefault(r => r.Id == reopenedId);
    }

    private Task ExecuteAddRiskAsync() => ShowRiskDialogAsync(OperationType.Create);
    private async Task ExecuteEditRiskAsync()
    {
        if (SelectedRisk == null)
        {
            var msgSelect = MessageBoxManager
                .GetMessageBoxStandard(   new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["SelectRiskMSG"] ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgSelect.ShowAsync();
            return;
        }
        
        await ShowRiskDialogAsync(OperationType.Edit, SelectedRisk);
    }

    private async Task ShowRiskDialogAsync(OperationType operation, Risk? risk = null)
    {
        var result = await DialogService
            .ShowDialogAsync<RiskDialogResult, RiskDialogParameter>(
                nameof(EditRiskViewModel),
                new RiskDialogParameter { Operation = operation, Risk = risk });

        if (result?.Action != ResultActions.Ok) return;

        AllRisks = new ObservableCollection<Risk>(await RisksService.GetAllRisksAsync());
        await LoadScoreSummariesAsync();

        // IX-6 next-step affordance: a freshly created risk's next stage is planning its mitigation.
        if (operation != OperationType.Create || result.SavedRisk == null) return;

        SelectedRisk = Risks?.FirstOrDefault(r => r.Id == result.SavedRisk.Id);
        if (SelectedRisk == null) return;

        if (await ConfirmationDialog.ConfirmAsync(
                Localizer["Mitigation"], Localizer["PlanMitigationNowMSG"]))
        {
            await ShowMitigationDialogAsync(OperationType.Create);
        }
    }
    private async Task ExecuteDeleteRisk()
    {
        if (SelectedRisk == null)
        {
            var msgSelect = MessageBoxManager
                .GetMessageBoxStandard(   new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["SelectRiskDeleteMSG"] ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgSelect.ShowAsync();
            return;
        }
        if (await ConfirmationDialog.ConfirmDeleteAsync(SelectedRisk.Subject,
                Localizer["RiskDeleteConfirmationMSG"]))
        {
            try
            {
                RisksService.DeleteRiskScoring(SelectedRisk.Id);
            }
            catch (Exception ex)
            {
                Log.Error("Error deleting risk score with id:{Id} details: {Details}", SelectedRisk.Id, ex.Message);
            }
            
            try
            {
                RisksService.DeleteRisk(SelectedRisk);
            }
            catch (Exception ex)
            {
                Log.Error("Error deleting risk  with id:{Id} details: {Details}", SelectedRisk.Id, ex.Message);
            }
            
            AllRisks = new ObservableCollection<Risk>(await RisksService.GetAllRisksAsync());
            await LoadScoreSummariesAsync();
        }
    }
    
    #region SEVERITY VIEW (S83)

    private readonly SeverityFilterState _severityFilter = GetService<SeverityFilterState>();

    private static readonly string ClosedStatusName = RiskHelper.GetRiskStatusName(RiskStatus.Closed);

    public string StrRiskRegisterEyebrow { get; } = Localizer["RiskRegisterEyebrow"];
    public string StrRiskRegisterKpiOpen { get; } = Localizer["RiskRegisterKpiOpen"];
    public string StrRiskRegisterKpiHighAbove { get; } = Localizer["RiskRegisterKpiHighAbove"];
    public string StrSeverityFilterActive { get; } = Localizer["SeverityFilterActive"];
    public string StrSeverityFilterReset { get; } = Localizer["SeverityFilterReset"];

    /// <summary>The headline of the summary card: what the register says now, as a sentence.</summary>
    public string RiskRegisterHeadline => string.Format(Localizer["RiskRegisterHeadline"], HighAndAboveRiskCount, OpenRiskCount);

    /// <summary>Open risks in the register, before the shell's severity filter (the filter narrows the list, not the count).</summary>
    public int OpenRiskCount => _allRisks?.Count(r => r.Status != ClosedStatusName) ?? 0;

    /// <summary>Open risks whose score puts them in High or above.</summary>
    public int HighAndAboveRiskCount => _allRisks is null
        ? 0
        : RiskRegisterSeverity.CountAtLeast(
            _allRisks.Where(r => r.Status != ClosedStatusName).Select(r => r.Id), ScoreSummaries, 3);

    /// <summary>True when any open risk is High or above, which tints the summary card.</summary>
    public bool HasHighAndAboveRisks => HighAndAboveRiskCount > 0;

    /// <summary>The style class of the "High and above" tile: it is the colour of the worst band it counts.</summary>
    public string HighAndAboveSeverityClass => SeverityScale.SeverityClass(HighAndAboveRiskCount > 0 ? 3 : 0);

    /// <summary>True while the shell's filter hides part of the list, so the list says why it is short.</summary>
    public bool SeverityFilterActive => _severityFilter.IsActive;

    /// <summary>"12 shown of 40": a header total never silently changes meaning.</summary>
    public string SeverityShownOf => string.Format(Localizer["SeverityFilterShownOf"], Risks.Count, _allRisks?.Count ?? 0);

    public void ResetSeverityFilter() => _severityFilter.Minimum = 0;

    private void InitializeSeverityView()
    {
        BtResetSeverityFilterClicked = ReactiveCommand.Create(ResetSeverityFilter);
        _severityFilter.Changed += (_, _) =>
        {
            // The list narrows or widens; the cards above it do not, so only the list is rebuilt.
            if (_allRisks != null) ApplyFilter();
            else RaiseSeverityViewChanged();
        };
    }

    public ReactiveCommand<RxVoid, RxVoid> BtResetSeverityFilterClicked { get; private set; } = null!;

    /// <summary>Called when the data a card reads changes: the register itself or the scores behind it.</summary>
    private void RefreshSeverityView()
    {
        if (_allRisks != null && _severityFilter.IsActive) ApplyFilter();
        else RaiseSeverityViewChanged();
    }

    private void RaiseSeverityViewChanged()
    {
        this.RaisePropertyChanged(nameof(OpenRiskCount));
        this.RaisePropertyChanged(nameof(HighAndAboveRiskCount));
        this.RaisePropertyChanged(nameof(HasHighAndAboveRisks));
        this.RaisePropertyChanged(nameof(HighAndAboveSeverityClass));
        this.RaisePropertyChanged(nameof(RiskRegisterHeadline));
        this.RaisePropertyChanged(nameof(SeverityFilterActive));
        this.RaisePropertyChanged(nameof(SeverityShownOf));
    }

    #endregion

    private async Task LoadRisksAsync(bool includeClosed = false)
    {
        AllRisks = new ObservableCollection<Risk>(await RisksService.GetAllRisksAsync(includeClosed));
        await LoadScoreSummariesAsync();
    }

    /// <summary>
    /// Refreshes the inherent/residual lookup behind the list (8.2.3).
    ///
    /// A failure here is logged and swallowed: the summary line is an enrichment, and a register that
    /// refuses to open because a score query failed is a worse outcome than a register whose second
    /// line is blank.
    /// </summary>
    private async Task LoadScoreSummariesAsync()
    {
        await LoadTrack9FlagSummariesAsync();
        try
        {
            var pairs = await RiskGovernanceService.GetScorePairsAsync();

            ScoreSummaries = pairs
                .GroupBy(p => p.RiskId)
                .ToDictionary(g => g.Key, g => g.First());
        }
        catch (Exception ex)
        {
            Log.Warning("Could not load the residual score summaries: {Message}", ex.Message);
            ScoreSummaries = new Dictionary<int, RiskScorePair>();
        }
    }
    
    private async Task ExecuteReloadRiskAsync()
    {
        if (_filterStatuses.Any(s => s == RiskStatus.Closed)) await LoadRisksAsync(true);
        else await LoadRisksAsync();
        RiskFilter = "";
    }

    private async Task InitializeAsync()
    {
        if (!_initialized)
        {
            AllRisks = new ObservableCollection<Risk>(await RisksService.GetAllRisksAsync());
            await LoadScoreSummariesAsync();
            
            Strategies = await MitigationService.GetStrategiesAsync();
            Costs = await MitigationService.GetCostsAsync();
            Efforts = await MitigationService.GetEffortsAsync();
            
            _initialized = true;
        }
    }

    private void ExecuteShowFilter()
    {
        FilterVisible = !FilterVisible;
    }
    #endregion
}
public sealed record Track9FlagFilterOption(DAL.Enums.RiskFlagCode? Code, string Label);
