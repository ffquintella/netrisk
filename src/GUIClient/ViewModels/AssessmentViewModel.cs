using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using DAL.Entities;
using ClientServices.Interfaces;
using GUIClient.Agents;
using GUIClient.Models;
using GUIClient.Tools;
using GUIClient.Navigation;
using GUIClient.Tools.Navigation;
using GUIClient.ViewModels.Assessments;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Results;
using GUIClient.Views;
using MsBox.Avalonia.Enums;
using Model.Exceptions;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

public class AssessmentViewModel: ViewModelBase, ISelectableModule
{
    #region LANGUAGES
    public string StrAssessments { get; }
    private string _strAnswers;
    public string StrAnswers => _strAnswers;
    
    public string StrAnswer { get; } = Localizer["Answer"];
    public string StrRisk { get; }
    public string StrSubject { get; }
    public string StrQuestions { get; }
    
    public string StrAssessmentsRuns { get; } = Localizer["AssessmentsRuns"];
    public string StrActions { get; } = Localizer["Actions"];
    public string StrImportTemplate { get; } = Localizer["ImportAssessmentTemplate"];
    public string StrPage { get; } = Localizer["Page"];
    #endregion
    
    #region PROPERTIES

    private bool _isInitialized = false;

    // M87 (T554, review #3): when the assessment list was read, and the copy the rename bar holds of the name.
    private DateTimeOffset _listLoadedAt = DateTimeOffset.MinValue;
    private AssessmentBuilderCopy _renameCopy;

    /// <summary>The first load, started as the module is built or the user signs in; a link's selection waits for it.</summary>
    private Task? _firstLoad;

    private IAssessmentsService _assessmentsService;
    private readonly IDialogService _dialogService = GetService<IDialogService>();
    
    private ObservableCollection<Assessment> _assessments;
    
    public ObservableCollection<Assessment> Assessments
    {
        get => _assessments;
        set => this.RaiseAndSetIfChanged(ref _assessments, value);
    }
    private Assessment? _selectedAssessment;

    public Assessment? SelectedAssessment
    {
        get
        {
            return _selectedAssessment;
        }
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedAssessment, value);

            LoadTabForSelectedAssessment();
        }
    }

    /// <summary>
    /// Builds the view-model for whichever tab is showing, for the currently selected assessment.
    /// Called both when the selection changes and when the tab changes, so the two stay in step.
    /// </summary>
    private void LoadTabForSelectedAssessment()
    {
        var assessment = _selectedAssessment;
        if (assessment == null) return;

        switch (SelectedTabIndex)
        {
            case 0:
                UpdateSelectedQuestions(assessment.Id);
                UpdateSelectedAnswers(assessment.Id);
                AssessmentBuilderViewModel = new AssessmentBuilderViewModel(assessment);
                break;
            case 1:
                AssessmentsRunsListViewModel = new AssessmentsRunsListViewModel(assessment);
                break;
        }
    }
    
    private ObservableCollection<AssessmentAnswer> _assessmentAnswers;

    public ObservableCollection<AssessmentAnswer> AssessmentAnswers
    {
        get => _assessmentAnswers;
        set => this.RaiseAndSetIfChanged(ref _assessmentAnswers, value);
    }
    
    private AssessmentsRunsListViewModel _assessmentsRunsListViewModel = new();

    public AssessmentsRunsListViewModel AssessmentsRunsListViewModel
    {
        get => _assessmentsRunsListViewModel;
        set => this.RaiseAndSetIfChanged(ref _assessmentsRunsListViewModel, value);
    }

    private AssessmentBuilderViewModel _assessmentBuilderViewModel = new();

    public AssessmentBuilderViewModel AssessmentBuilderViewModel
    {
        get => _assessmentBuilderViewModel;
        set
        {
            var old = _assessmentBuilderViewModel;
            this.RaiseAndSetIfChanged(ref _assessmentBuilderViewModel, value);
            // M87 (T554): the replaced builder stops following agent presence (and reloading on every agent change).
            if (!ReferenceEquals(old, value)) old.Dispose();
        }
    }

    private AssessmentQuestion? _selectedAssessmentQuestion;
    
    public AssessmentQuestion? SelectedAssessmentQuestion
    {
        get
        {
            return _selectedAssessmentQuestion;
        }
        set
        {
            if (value != null)
            {

                UpdateAssessmentQuestionAnswers( value.Id);
            
            }
            this.RaiseAndSetIfChanged(ref _selectedAssessmentQuestion, value);
        }
    }
    
    private int _selectedTabIndex = 0;

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTabIndex, value);

            // Rebuild the newly-shown tab for the assessment that is already selected, instead of
            // clearing the selection and making the user pick it again.
            LoadTabForSelectedAssessment();
        }
    } 

    private ObservableCollection<AssessmentQuestion> _assessmentQuestions;

    public ObservableCollection<AssessmentQuestion> AssessmentQuestions
    {
        get => _assessmentQuestions;
        set => this.RaiseAndSetIfChanged(ref _assessmentQuestions, value);
    }
    
    private string _txtAssessmentValue = "";
    public string TxtAssessmentValue
    {
        get => _txtAssessmentValue; 
        set => this.RaiseAndSetIfChanged(ref _txtAssessmentValue, value); 
    } 
    
    private bool _updateOperation = true;
    public bool UpdateOperation
    {
        get => _updateOperation; 
        set => this.RaiseAndSetIfChanged(ref _updateOperation, value); 
    }
    
    #endregion
    
    #region BUTTONS
    
    public ReactiveCommand<RxVoid, RxVoid> BtAddAssessmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtEditAssessmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelAddAssessmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteAssessmentClicked { get; }
    public ReactiveCommand<bool, RxVoid> BtSaveAssessmentClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteQuestionClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtImportTemplateClicked { get; }

    #endregion

    #region CONSTRUCTOR
    /// <summary>
    /// An assessment opened from another module (S40 §10.3, IX-7): from the loaded list, else the service's; one the user
    /// cannot see or that does not exist is refused with a toast and nothing selected.
    /// </summary>
    public async Task<bool> SelectRecordAsync(int id, string? subView)
    {
        var assessment = await RecordNavigation.FindAfterLoadAsync(_firstLoad, () => Assessments, a => a.Id == id, async () =>
        {
            var loadedAt = DateTimeOffset.UtcNow;
            var all = await _assessmentsService.GetAssessmentsAsync();
            if (all is null) return null;
            Assessments = new ObservableCollection<Assessment>(all);
            _listLoadedAt = loadedAt;
            _isInitialized = true;
            return all;
        }, ex => Logger.Warning("Assessment {Id} could not be opened: {Message}", id, ex.Message));
        if (assessment is null)
        {
            Toasts.Warning(Localizer[RecordNavigation.OutOfScopeKey]);
            return false;
        }

        SelectedAssessment = assessment;
        return true;
    }

    public AssessmentViewModel() : base()
    {
        RegisterSelectableModule(AvaliableViews.Assessment, this);
        
        _assessments = new ObservableCollection<Assessment>();
        _assessmentsService = GetService<IAssessmentsService>();
        _assessmentQuestions = new ObservableCollection<AssessmentQuestion>(); 
        _assessmentAnswers = new ObservableCollection<AssessmentAnswer>();
        _assessmentQuestionAnswers = new ObservableCollection<AssessmentAnswer>(); 
        
        StrAssessments = Localizer["Assessments"];
        _strAnswers = Localizer["Answers"];
        StrQuestions = Localizer["Questions"];
        StrRisk = Localizer["Risk"];
        StrSubject = Localizer["Subject"];
        
        BtAddAssessmentClicked = ReactiveCommand.Create(ExecuteAddAssessment);
        BtEditAssessmentClicked = ReactiveCommand.CreateFromTask(ExecuteEditAssessmentAsync);
        BtCancelAddAssessmentClicked = ReactiveCommand.Create(ExecuteCancelAddAssessment);
        BtSaveAssessmentClicked = ReactiveCommand.Create<bool>(ExecuteSaveAssessment);
        BtDeleteAssessmentClicked = ReactiveCommand.Create(ExecuteDeleteAssessment);
        BtDeleteQuestionClicked = ReactiveCommand.Create(ExecuteDeleteQuestion);
        BtImportTemplateClicked = ReactiveCommand.CreateFromTask(ExecuteImportTemplate);
        
        AuthenticationService.AuthenticationSucceeded += (obj, args) =>
        {
            if (AuthenticationService.AuthenticatedUserInfo == null) return;
            if (AuthenticationService.AuthenticatedUserInfo.UserPermissions!.Contains("assessments"))
                _firstLoad = InitializeAsync();
        };
    }
    #endregion

    #region METHODS

      
    private void UpdateSelectedQuestions(int assessmentId)
    {
        var questions = _assessmentsService.GetAssessmentQuestions(assessmentId);
        if (questions == null) return;
        AssessmentQuestions = new ObservableCollection<AssessmentQuestion>(
            questions.OrderBy(q => q.PageNumber).ThenBy(q => q.Order));
    }
    
    private void UpdateSelectedAnswers(int assessmentId)
    {
        var answers = _assessmentsService.GetAssessmentAnswers(assessmentId);
        if (answers == null) return;
        AssessmentAnswers = new ObservableCollection<AssessmentAnswer>(answers);
    }
    
    private ObservableCollection<AssessmentAnswer> _assessmentQuestionAnswers;
    public ObservableCollection<AssessmentAnswer> AssessmentQuestionAnswers
    {
        get => _assessmentQuestionAnswers;
        set => this.RaiseAndSetIfChanged(ref _assessmentQuestionAnswers, value);
    }

    private void UpdateAssessmentQuestionAnswers(int assessmentQuestionId)
    {
        AssessmentQuestionAnswers = 
            new ObservableCollection<AssessmentAnswer>(AssessmentAnswers
                .Where(answ => answ.QuestionId == assessmentQuestionId).ToList());
    }

    private bool _assessmentAddEditBarVisible = false;
    public bool AssessmentAddEditBarVisible
    {
        get => _assessmentAddEditBarVisible;
        set => this.RaiseAndSetIfChanged(ref _assessmentAddEditBarVisible, value);
    }

    
    private void ExecuteAddAssessment()
    {
        UpdateOperation = false; // add
        TxtAssessmentValue = "";
        AssessmentAddEditBarVisible = true;
    }
    
    /// <summary>
    /// Opens the rename bar on the name the server holds now. M87 (T554, review #3): an agent may rename the assessment
    /// (<c>update_assessment</c>), so the bar remembers when it read the name, and its save is refused when an agent's change
    /// to the assessment landed since (or one is being written). A name it could not re-read counts from the list's load.
    /// </summary>
    private async Task ExecuteEditAssessmentAsync()
    {
        if (SelectedAssessment is not { } assessment) return;
        var openedAt = DateTimeOffset.UtcNow;
        var name = assessment.Name;
        try
        {
            if ((await _assessmentsService.GetAssessmentsAsync())?.FirstOrDefault(a => a.Id == assessment.Id) is { } current)
                name = assessment.Name = current.Name;
            else
                openedAt = _listLoadedAt;
        }
        catch (Exception ex)
        {
            Logger.Warning("Assessment {Id} could not be read again before renaming: {Error}", assessment.Id, ex.GetType().Name);
            openedAt = _listLoadedAt;
        }

        _renameCopy = new AssessmentBuilderCopy(openedAt);
        UpdateOperation = true; // edit
        TxtAssessmentValue = name;
        AssessmentAddEditBarVisible = true;
    }
    
    
    private async void ExecuteDeleteQuestion()
    {
        if(SelectedAssessmentQuestion == null)
        {
            return;
        }
        
        if (await ConfirmationDialog.ConfirmDeleteAsync(SelectedAssessmentQuestion.Question))
        {
            var delResult = _assessmentsService.DeleteQuestion(SelectedAssessmentQuestion.AssessmentId, SelectedAssessmentQuestion.Id);
            if (delResult == -1)
            {
                var msgBox2 = MessageBoxManager
                    .GetMessageBoxStandard(   new MessageBoxStandardParams
                    {
                        ContentTitle = Localizer["Error"],
                        ContentMessage = Localizer["ErrorDeletingAssessmentQuestionMSG"],
                        Icon = Icon.Error,
                        WindowStartupLocation = WindowStartupLocation.CenterScreen
                    });
                            
                await msgBox2.ShowAsync();
                return;
            }
            AssessmentQuestions.Remove(SelectedAssessmentQuestion);
            SelectedAssessmentQuestion = null;
        }
        
    }
    
    private async void ExecuteDeleteAssessment()
    {
        if(SelectedAssessment == null)
        {
            return;
        }
        
        if (await ConfirmationDialog.ConfirmDeleteAsync(SelectedAssessment.Name,
                Localizer["DeleteAssessmentCascadeMSG"]))
        {
            var delResult = _assessmentsService.Delete(SelectedAssessment.Id);
            if (delResult == -1)
            {
                var msgBox2 = MessageBoxManager
                    .GetMessageBoxStandard(   new MessageBoxStandardParams
                    {
                        ContentTitle = Localizer["Error"],
                        ContentMessage = Localizer["ErrorDeletingAssessmentMSG"],
                        Icon = Icon.Error,
                        WindowStartupLocation = WindowStartupLocation.CenterScreen
                    });
                            
                await msgBox2.ShowAsync();
                return;
            }
            Assessments.Remove(SelectedAssessment);
            SelectedAssessment = null;
            AssessmentQuestions = new ObservableCollection<AssessmentQuestion>();
        }
        
    }
    
    // ExecuteAddQuestion/ExecuteEditQuestion and the modal AssessmentQuestionView they opened
    // were retired: questions are edited inline by AssessmentBuilderView, and IX-5 forbids two
    // coexisting editors for the same object. Nothing was bound to these commands.
    
    private void ExecuteCancelAddAssessment()
    {
        TxtAssessmentValue = "";
        AssessmentAddEditBarVisible = false;
    }

    private async void ExecuteSaveAssessment(bool update = false)
    {
        if (update && SelectedAssessment!.Name == TxtAssessmentValue)
        {
            AssessmentAddEditBarVisible = false;
            return;
        }

        if (TxtAssessmentValue.Trim() == "")
        {
            var msgBox1 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["AssessmentNameInvalidMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox1.ShowAsync();
            return;
        }


        if (Assessments.FirstOrDefault(ass => ass.Name == TxtAssessmentValue) != null)
        {
            var msgBox2 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["AssessmentNameExistsMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox2.ShowAsync();
            return;
        }


        if (!update)
        {
            var result = await _assessmentsService.CreateAsync(new Assessment
            {
                Name = TxtAssessmentValue,
            });

            if (result.Item1 == 0)
            {
                Assessments.Add(result.Item2!);
                TxtAssessmentValue = "";
                AssessmentAddEditBarVisible = false;
                return;
            }

            var msgBox3 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["ErrorCreatingAssessmentMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox3.ShowAsync();
        }
        else
        {
            var updatedAssessment = SelectedAssessment!.DeepCopy();
            updatedAssessment!.Name = TxtAssessmentValue;

            // T554 (review #3): never sent over an agent's change to the assessment made since the bar read the name.
            var cowork = new AssessmentBuilderCowork(AssessmentBuilderViewModel.AgentPresenceOrNull(), updatedAssessment.Id);
            var outcome = await cowork.SaveAsync(new[] { _renameCopy }, async () => await _assessmentsService.UpdateAsync(updatedAssessment) == 0);
            if (outcome.Status == AssessmentBuilderSaveStatus.Refused)
            {
                var conflict = outcome.Conflict!;
                await MessageBoxManager.GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = conflict.InFlight
                        ? string.Format(Localizer["AssessmentBuilderAgentWritingMSG"], conflict.Change.AgentName)
                        : string.Format(Localizer["AssessmentRenameAgentConflictMSG"], conflict.Change.AgentName,
                            AssessmentBuilderCowork.Summary(conflict.Change.Fields)),
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                }).ShowAsync();
                return;
            }

            if (outcome.Status == AssessmentBuilderSaveStatus.Saved)
            {
                SelectedAssessment!.Name = TxtAssessmentValue;
                
                Assessments.FirstOrDefault(a => a.Id == SelectedAssessment.Id)!.Name = TxtAssessmentValue;

                var tmAssList = Assessments;
                Assessments = new ObservableCollection<Assessment>();
                Assessments = tmAssList;
                
                TxtAssessmentValue = "";
                AssessmentAddEditBarVisible = false;
                return;
            }

            var msgBox3 = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["ErrorUpdatingAssessmentMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgBox3.ShowAsync();
        }
        
    }
    
    private async Task ExecuteImportTemplate()
    {
        var result = await _dialogService.ShowDialogAsync<AssessmentImportResult>(
            nameof(AssessmentImportDialogViewModel));

        if (result is { Action: ResultActions.Ok, ImportedAssessment: not null })
        {
            Assessments.Add(result.ImportedAssessment);
        }
    }

    private async Task InitializeAsync()
    {
        if (!_isInitialized)
        {
            _isInitialized = true;

            var loadedAt = DateTimeOffset.UtcNow;
            var assessments = await _assessmentsService.GetAssessmentsAsync();
            if (assessments == null)
            {
                Logger.Error("Assessments are null");
                throw new RestComunicationException("Error getting assessments");
            }
            Assessments = new ObservableCollection<Assessment>(assessments);
            _listLoadedAt = loadedAt;
        }
    }

    #endregion
    
}