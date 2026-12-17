using GUIClient.Tools;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Models;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Assessments;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using Serilog;

namespace GUIClient.ViewModels.Assessments;

public class AssessmentsRunsListViewModel: ViewModelBase
{
    #region LANGUAGE
        public string StrDate => Localizer["Date"];
        public string StrAnalyst => Localizer["Analyst"];
        public string StrEntity => Localizer["Entity"];
        public string StrAnswer => Localizer["Answer"];
        public string StrQuestion => Localizer["Question"];
        public string StrStatus => Localizer["Status"];
        public string StrOpenViewer => Localizer["OpenViewer"];
    #endregion
    
    #region FIELDS
    #endregion

    #region PROPERTIES

    private Assessment? _assessment;
    public Assessment? Assessment
    {
        get => _assessment;
        set
        {
            if (value == null)
            {
                CanAdd = false;
                CanDelete = false;
            }
            else
            {
                CanAdd = true;
                CanDelete = true;
                
            }
            this.RaiseAndSetIfChanged(ref _assessment, value);  
        } 
    }
    
    private ObservableCollection<AssessmentRun> _assessmentRuns = new();
    public ObservableCollection<AssessmentRun> AssessmentRuns
    {
        get => _assessmentRuns;
        set => this.RaiseAndSetIfChanged(ref _assessmentRuns, value);
    }
    
    private AssessmentRun? _selectedAssessmentRun;
    public AssessmentRun? SelectedAssessmentRun
    {
        get => _selectedAssessmentRun;
        set
        {
            if(value == null)
            {
                CanEdit = false;
                CanView = false;
            }
            else
            {
                CanView = true;
                if (value.Status == (int) AssessmentStatus.Submitted)
                {
                    Submited = true;
                    CanEdit = false;
                    CanAdd = false;
                    CanDelete = false;
                }
                else
                {
                    Submited = false;
                    CanEdit = true;
                }

            }
            this.RaiseAndSetIfChanged(ref _selectedAssessmentRun, value);
            _ = LoadAssessmentRunsAnswersAsync();
        }
    }
    
    public bool _submited = false;
    public bool Submited
    {
        get => _submited;
        set => this.RaiseAndSetIfChanged(ref _submited, value);
    }
    
    public bool _canAdd = false;
    public bool CanAdd
    {
        get => _canAdd;
        set
        {
            if (value && Submited) return;
            this.RaiseAndSetIfChanged(ref _canAdd, value);
        }
    }

    public bool _canEdit = false;
    public bool CanEdit
    {
        get => _canEdit;
        set
        {
            if (value && Submited) return;
            this.RaiseAndSetIfChanged(ref _canEdit, value);
        }
    }

    public bool _canDelete = false;
    public bool CanDelete
    {
        get => _canDelete;
        set
        {
            if (value && Submited) return;
            this.RaiseAndSetIfChanged(ref _canDelete, value);
        }
    }

    public bool _canView = false;
    public bool CanView
    {
        get => _canView;
        set => this.RaiseAndSetIfChanged(ref _canView, value);
    }


    /// <summary>The selected run's answers as the run viewer wrote them, joined with the legacy choices.</summary>
    private ObservableCollection<AssessmentRunAnswerRow> _assessmentRunsAnswers = new();
    public ObservableCollection<AssessmentRunAnswerRow> AssessmentRunsAnswers
    {
        get => _assessmentRunsAnswers;
        set
        {
            this.RaiseAndSetIfChanged(ref _assessmentRunsAnswers, value);
        }
    }

    // Read-only grid: no command edits or deletes an answer from it, so a viewer row and a legacy row are selected alike.
    private AssessmentRunAnswerRow? _selectedAssessmentRunsAnswer;
    public AssessmentRunAnswerRow? SelectedAssessmentRunsAnswer
    {
        get => _selectedAssessmentRunsAnswer;
        set => this.RaiseAndSetIfChanged(ref _selectedAssessmentRunsAnswer, value);
    }
    
    #endregion
    
    #region SERVICES

    private IAssessmentsService AssessmentsService { get; } = GetService<IAssessmentsService>();
    private IAssessmentEvidenceService EvidenceService { get; } = GetService<IAssessmentEvidenceService>();
    private IDialogService DialogService { get; } = GetService<IDialogService>();
    
    #endregion
    
    #region CONSTRUCTORS

    public AssessmentsRunsListViewModel()
    {
        
    }
    
    public AssessmentsRunsListViewModel(Assessment assessment)
    {
        Assessment = assessment;
        
        LoadAssessmentRuns();
    }
    #endregion
    
    #region METHODS
    
    private void LoadAssessmentRuns()
    {
        if (Assessment is null) return;
        
        var runs = AssessmentsService.GetAssessmentRuns(Assessment.Id);
        if(runs != null) AssessmentRuns = new ObservableCollection<AssessmentRun>(runs);
    }
    
    // Each selection starts a read; only the latest one may fill the grid, so a slow read of a run left behind cannot overwrite it.
    private int _answersLoadVersion;

    /// <summary>
    /// Lists the selected run's answers: the run viewer's (<c>assessment_run_answers</c>) over the legacy choices, read off the
    /// UI thread. A failed read is logged and leaves the grid as it was.
    /// </summary>
    private async Task LoadAssessmentRunsAnswersAsync()
    {
        var version = ++_answersLoadVersion;
        var assessment = Assessment;
        var run = SelectedAssessmentRun;
        if (assessment is null || run is null)
        {
            if (run is null) AssessmentRunsAnswers = new ObservableCollection<AssessmentRunAnswerRow>();
            return;
        }

        try
        {
            var questions = await Task.Run(() => AssessmentsService.GetAssessmentQuestions(assessment.Id));
            var options = await Task.Run(() => AssessmentsService.GetAssessmentAnswers(assessment.Id));
            var legacy = await Task.Run(() => AssessmentsService.GetAssessmentRunAnsers(assessment.Id, run.Id));
            var drafts = await AssessmentsService.GetDraftAnswersAsync(run.Id);
            var evidence = await ReadEvidenceAsync(run.Id);

            if (version != _answersLoadVersion) return;
            var rows = AssessmentRunAnswerRows.Build(questions, options, drafts, evidence, legacy,
                count => string.Format(CultureInfo.CurrentCulture, Localizer[AssessmentRunAnswerRows.FilesKey], count),
                Localizer["EntityAnswerRedactedMSG"], CultureInfo.CurrentCulture);
            AssessmentRunsAnswers = new ObservableCollection<AssessmentRunAnswerRow>(rows);
        }
        catch (Exception e)
        {
            Log.Error(e, "Error loading the answers of assessment run {RunId}", run.Id);
        }
    }

    /// <summary>The run's evidence files; unreadable leaves file questions without a row rather than emptying the grid.</summary>
    private async Task<List<AssessmentAnswerEvidence>?> ReadEvidenceAsync(int runId)
    {
        try
        {
            return await EvidenceService.GetRunEvidenceAsync(runId);
        }
        catch (Exception e)
        {
            Log.Error(e, "Error loading the evidence of assessment run {RunId}", runId);
            return null;
        }
    }

    public async void AddAssessmentRunCommand()
    {
        var parameter = new AssessmentRunDialogParameter()
        {
            Operation = OperationType.Create,
            Assessment = Assessment
        };
        
        var runResult = await DialogService.ShowDialogAsync<AssessmentRunDialogResult, AssessmentRunDialogParameter>(nameof(AssessmentRunDialogViewModel), parameter);
        if(runResult != null &&  runResult.Action == ResultActions.Ok && runResult.CreatedAssessmentRun != null)
        {
            AssessmentRuns.Add(runResult.CreatedAssessmentRun);

            // Metadata captured — now answer the questionnaire in the paged viewer.
            var viewerParameter = new AssessmentRunViewerParameter()
            {
                Assessment = Assessment,
                AssessmentRun = runResult.CreatedAssessmentRun
            };

            var viewerResult = await DialogService.ShowDialogAsync<AssessmentRunViewerResult, AssessmentRunViewerParameter>(
                nameof(AssessmentRunViewerViewModel), viewerParameter);

            if (viewerResult != null && viewerResult.RunChanged)
            {
                LoadAssessmentRuns();
                _ = LoadAssessmentRunsAnswersAsync();
            }
        }
    }

    public async void EditAssessmentRunCommand()
    {
        var parameter = new AssessmentRunDialogParameter()
        {
            Operation = OperationType.Edit,
            Assessment = Assessment,
            AssessmentRun = SelectedAssessmentRun
        };
        
        var runResult = await DialogService.ShowDialogAsync<AssessmentRunDialogResult, AssessmentRunDialogParameter>(nameof(AssessmentRunDialogViewModel), parameter);

        if(runResult != null && runResult.Action == ResultActions.Ok && SelectedAssessmentRun != null)
        {
            // Metadata updated — edit the answers in the paged viewer (same as the create flow).
            var viewerParameter = new AssessmentRunViewerParameter()
            {
                Assessment = Assessment,
                AssessmentRun = SelectedAssessmentRun
            };

            await DialogService.ShowDialogAsync<AssessmentRunViewerResult, AssessmentRunViewerParameter>(
                nameof(AssessmentRunViewerViewModel), viewerParameter);

            LoadAssessmentRuns();
            _ = LoadAssessmentRunsAnswersAsync();
        }
    }
    
    public async void OpenAssessmentRunViewerCommand()
    {
        if (Assessment is null || SelectedAssessmentRun is null) return;

        var parameter = new AssessmentRunViewerParameter()
        {
            Assessment = Assessment,
            AssessmentRun = SelectedAssessmentRun
        };

        var result = await DialogService.ShowDialogAsync<AssessmentRunViewerResult, AssessmentRunViewerParameter>(
            nameof(GUIClient.ViewModels.Assessments.AssessmentRunViewerViewModel), parameter);

        if (result != null && result.RunChanged)
        {
            LoadAssessmentRuns();
            _ = LoadAssessmentRunsAnswersAsync();
        }
    }

    public async void DeleteAssessmentRunCommand()
    {
        if(Assessment is null) return;
        if(SelectedAssessmentRun is null) return;
        try
        {
            var runLabel = $"#{SelectedAssessmentRun.Id} - {SelectedAssessmentRun.RunDate:d}";

            if (await ConfirmationDialog.ConfirmDeleteAsync(runLabel,
                    Localizer["RunDeleteConfirmationMSG"]))
            {
                AssessmentsService.DeleteRun(Assessment.Id, SelectedAssessmentRun.Id);
                AssessmentRuns.Remove(SelectedAssessmentRun);
            }
        }
        catch (Exception e)
        {
            Log.Error(e, "Error deleting assessment run");
        }
    }
    
    #endregion
}