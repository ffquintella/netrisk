using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Tools;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using ReactiveUI;
using ReactiveUI.Binding;

namespace GUIClient.ViewModels;

public class FixRequestDialogViewModel: ParameterizedDialogViewModelBaseAsync<FixRequestDialogResult, FixRequestDialogParameter>
{
    
    #region LANGUAGES
    public string StrWindowTitle => Localizer["SendEmail"];

    public string StrVulnerabilitiesFixRequest { get;  } = Localizer["Vulnerability Fix Request"];
    public string StrCommunicationType { get;  } = Localizer["Communication Type"];
    public string StrAutomatic { get;  } = Localizer["Automatic"];
    public string StrManual { get;  } = Localizer["Manual"];
    public string StrExternal { get;  } = Localizer["External"];
    public string StrExternalHint { get;  } = Localizer["ExternalFixRequestHint"];
    public string StrVulnerability { get;  } = Localizer["Vulnerability"];
    public string StrTitle { get;  } = Localizer["Title"];
    public string StrScore { get;  } = Localizer["Score"];
    public string StrSolution { get;  } = Localizer["Solution"];
    public string StrComments { get;  } = Localizer["Comments"];
    public string StrFixTeam { get;  } = Localizer["FixTeam"];
    public string StrDestination { get;  } = Localizer["Destination"];
    public string StrSend { get;  } = Localizer["Send"];
    public new string StrCancel { get;  } = Localizer["Cancel"];
    #endregion
    
    #region PROPERTIES

    private bool _isAutomatic = true;
    public bool IsAutomatic
    {
        get => _isAutomatic;
        set => this.RaiseAndSetIfChanged(ref _isAutomatic, value);
    }
    private bool _isManual;
    public bool IsManual
    {
        get => _isManual;
        set => this.RaiseAndSetIfChanged(ref _isManual, value);
    }
    private bool _isExternal;
    /// <summary>The fix was requested outside the system: record it, send nothing.</summary>
    public bool IsExternal
    {
        get => _isExternal;
        set => this.RaiseAndSetIfChanged(ref _isExternal, value);
    }
    private string _vulnerability = String.Empty;
    public string Vulnerability
    {
        get => _vulnerability;
        set => this.RaiseAndSetIfChanged(ref _vulnerability, value);
    }
    private float _score;
    public float Score
    {
        get => _score;
        set => this.RaiseAndSetIfChanged(ref _score, value);
    }
    private string _solution = String.Empty;
    public string Solution
    {
        get => _solution;
        set => this.RaiseAndSetIfChanged(ref _solution, value);
    }
    private string _comments = String.Empty;
    public string Comments
    {
        get => _comments;
        set => this.RaiseAndSetIfChanged(ref _comments, value);
    }
    
    private ObservableCollection<Team> _teams = new();
    public ObservableCollection<Team> Teams
    {
        get => _teams;
        set => this.RaiseAndSetIfChanged(ref _teams, value);
    }
    
    private Team? _selectedTeam;
    public Team? SelectedTeam
    {
        get => _selectedTeam;
        set => this.RaiseAndSetIfChanged(ref _selectedTeam, value);
    }
    private string _destination = String.Empty;
    public string Destination
    {
        get => _destination;
        set => this.RaiseAndSetIfChanged(ref _destination, value);
    }
    
    #endregion
    
    #region SERVICES

    private ITeamsService TeamsService { get; } = GetService<ITeamsService>();
    
    #endregion
    
    #region CONSTRUCTOR

    public FixRequestDialogViewModel()
    {
        IObservable<bool> destinationAcceptable =
            this.WhenAnyValue(
                x => x.Destination,
                x => x.IsManual,
                (destination, manual) => FixRequestPlan.IsDestinationAcceptable(manual, destination));

        this.ValidationRule(
            viewModel => viewModel.Destination,
            destinationAcceptable,
            Localizer["EnterAValidEmailMSG"]);
    }
    
    #endregion
    
    #region METHODS
    public override Task ActivateAsync(FixRequestDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        return Task.Run( async () =>
        {
            if(parameter.Vulnerability == null)
                throw new ArgumentNullException(nameof(parameter.Vulnerability));
            Vulnerability = parameter.Vulnerability;
            Score = parameter.Score;
            if(parameter.Solution != null)
                Solution = parameter.Solution;
            if(parameter.Comments != null)
                Comments = parameter.Comments;
            
            Teams = new ObservableCollection<Team>(await TeamsService.GetAllAsync());
            
            SelectedTeam = Teams.FirstOrDefault(t => t.Value == parameter.FixTeamId);
            
        }, cancellationToken);
        
    }
    public void Send()
    {
        var result = new FixRequestDialogResult()
        {
            Action = ResultActions.Send,
            Comments = Comments,
            FixTeamId = SelectedTeam?.Value,
            IsExternal = IsExternal,
            SendToAll = !IsExternal && !IsManual,
            SendTo = IsManual && !IsExternal ? Destination : null,
        };
        
        Close(result);
    }
    public void Cancel()
    {
        Close(new FixRequestDialogResult()
        {
            Action = ResultActions.Cancel
        });
    }
    
    #endregion
}