using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.AssessmentRiskLinks;
using GUIClient.ViewModels.Assessments;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Assessments;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

/// <summary>
/// The risk screen's read-only "Assessments citing this risk" block (M86, T547, S72 D7): the runs that cite the selected
/// risk through the run or its answers, those the reader may see, newest first, with how many others do (a count, never
/// a name, D6). Opens a run in the run viewer. Hidden unless the user holds both <c>RequireRiskmanagement</c> and the
/// assessments permission (S72 D14); a run's entity outside the user's scope reads as "an entity outside your scope". The
/// pure half is <see cref="AssessmentRunCitationRows"/>.
/// </summary>
public class RiskAssessmentCitationsPanelViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrTitle => Localizer["RiskAssessmentCitationsTitle"];
    public string StrAssessment => Localizer["Assessment"];
    public string StrDate => Localizer["Date"];
    public string StrEntity => Localizer["Entity"];
    public string StrStatus => Localizer["Status"];
    public string StrCitedBy => Localizer["RiskAssessmentCitedByLabel"];
    public string StrNone => Localizer["RiskAssessmentCitationsNone"];
    public string StrOpenRun => Localizer["RiskAssessmentOpenRun"];
    private string StrLoadFailed => Localizer["RiskAssessmentCitationsLoadFailedMSG"];
    private string StrOpenFailed => Localizer["RiskAssessmentOpenRunFailedMSG"];

    private static AssessmentRunCitationStrings CitationStrings() => new()
    {
        StatusOpen = Localizer["AssessmentRunStatusOpen"],
        StatusSubmitted = Localizer["AssessmentRunStatusSubmitted"],
        StatusCancelled = Localizer["AssessmentRunStatusCancelled"],
        CitedByRun = Localizer["RiskAssessmentCitedByRun"],
        CitedByOneAnswer = Localizer["RiskAssessmentCitedByOneAnswer"],
        CitedByAnswersFormat = Localizer["RiskAssessmentCitedByAnswersMSG"],
        HiddenOne = Localizer["RiskAssessmentCitationsHiddenOneMSG"],
        HiddenManyFormat = Localizer["RiskAssessmentCitationsHiddenManyMSG"],
        EntityOutsideScope = Localizer["RiskAssessmentCitationEntityOutsideScope"]
    };

    #endregion

    // Resolved on use, not at construction: the risk screen builds this block whether or not the user may read it.
    private static IRisksService RisksService => GetService<IRisksService>();
    private static IAssessmentsService AssessmentsService => GetService<IAssessmentsService>();
    private static IDialogService DialogService => GetService<IDialogService>();

    public RiskAssessmentCitationsPanelViewModel()
    {
        BtOpenRunClicked = ReactiveCommand.CreateFromTask(OpenRunAsync);
    }

    #region PROPERTIES

    private int? _riskId;

    private bool _isVisible;
    public bool IsVisible { get => _isVisible; private set => this.RaiseAndSetIfChanged(ref _isVisible, value); }

    public ObservableCollection<AssessmentRunCitationRow> Items { get; } = [];

    private AssessmentRunCitationRow? _selectedItem;
    public AssessmentRunCitationRow? SelectedItem
    {
        get => _selectedItem;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedItem, value);
            this.RaisePropertyChanged(nameof(IsOpenRunEnabled));
        }
    }

    private bool _canOpenRun;

    /// <summary>A run is selected and the user may read assessments (what opening it reads).</summary>
    public bool IsOpenRunEnabled => _selectedItem is not null && _canOpenRun;

    private string _hiddenText = string.Empty;
    public string HiddenText
    {
        get => _hiddenText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _hiddenText, value);
            this.RaisePropertyChanged(nameof(HasHidden));
        }
    }

    public bool HasHidden => _hiddenText.Length > 0;

    private bool _isEmpty;
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

    private string? _errorText;
    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorText, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    public ReactiveCommand<RxVoid, RxVoid> BtOpenRunClicked { get; }

    #endregion

    /// <summary>Reads the runs citing the risk; a later selection wins over a slow earlier answer.</summary>
    public async Task LoadAsync(int? riskId)
    {
        _riskId = riskId;
        var user = AuthenticationService.AuthenticatedUserInfo;
        if (riskId is not { } id || !AssessmentRiskLinkAccess.CanReadCitations(user))
        {
            Clear();
            return;
        }

        _canOpenRun = AssessmentRiskLinkAccess.CanOpenRun(user);

        AssessmentRunCitationList? list = null;
        try
        {
            list = await RisksService.GetAssessmentRunsCitingRiskAsync(id);
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not read the assessment runs citing risk {RiskId}: {Error}", id, ex.GetType().Name);
        }

        if (_riskId != id) return;

        Items.Clear();
        SelectedItem = null;
        foreach (var row in AssessmentRunCitationRows.Build(list, CitationStrings(), CultureInfo.CurrentCulture))
            Items.Add(row);
        HiddenText = list is null ? string.Empty : CitationStrings().Hidden(list.HiddenCount);
        IsEmpty = list is not null && Items.Count == 0 && list.HiddenCount == 0;
        ErrorText = list is null ? StrLoadFailed : null;
        IsVisible = true;
    }

    private void Clear()
    {
        Items.Clear();
        SelectedItem = null;
        HiddenText = string.Empty;
        IsEmpty = false;
        ErrorText = null;
        IsVisible = false;
    }

    /// <summary>
    /// Opens the selected run in the run viewer — read-only when submitted, its links editable there (S72 D3) — and
    /// reads the list again afterwards, since the viewer may have changed the links.
    /// </summary>
    private async Task OpenRunAsync()
    {
        if (_selectedItem is not { } row || !IsOpenRunEnabled) return;

        try
        {
            var assessment = (await AssessmentsService.GetAssessmentsAsync())?.FirstOrDefault(a => a.Id == row.AssessmentId);
            var run = assessment is null
                ? null
                : (await Task.Run(() => AssessmentsService.GetAssessmentRuns(assessment.Id)))?.FirstOrDefault(r => r.Id == row.RunId);
            if (assessment is null || run is null)
            {
                ErrorText = StrOpenFailed;
                return;
            }

            ErrorText = null;
            await DialogService.ShowDialogAsync<AssessmentRunViewerResult, AssessmentRunViewerParameter>(
                nameof(AssessmentRunViewerViewModel), new AssessmentRunViewerParameter { Assessment = assessment, AssessmentRun = run });
        }
        catch (Exception ex)
        {
            Logger.Error("Could not open assessment run {RunId}: {Error}", row.RunId, ex.GetType().Name);
            ErrorText = StrOpenFailed;
            return;
        }

        await LoadAsync(_riskId);
    }
}
