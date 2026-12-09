using GUIClient.Tools;
using GUIClient.Tools.Track9;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using AvaloniaExtraControls.Models;
using ClientServices.Interfaces;
using ClientServices.Services;
using DAL.Entities;
using GUIClient.ViewModels.Admin;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using GUIClient.Views;
using GUIClient.Views.Admin;
using Model.Authentication;
using Model.DTO;
using MsBox.Avalonia;
using MsBox.Avalonia.Dto;
using MsBox.Avalonia.Enums;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels;

public partial class UsersViewModel: ViewModelBase
{
    #region LANGUAGE
    public string StrUsers { get;  }
    public string StrTeamMembers { get;  }
    public string StrDetails { get;  }
    public string StrProfiles { get;  }
    public string StrName { get;  }
    public string StrUserName { get; }
    public string StrType { get; }
    public string StrEnabled { get; }
    public string StrLocked { get; }
    public string StrAdmin { get; }
    public string StrFlags { get; }
    public string StrEmail { get; }
    public string StrRole { get; }
    public string StrManager { get; }
    public string StrInformations { get; }
    public string StrLastLogin { get; }
    public string StrLastPasswordChange { get; }
    public string StrPermissions { get; }
    public new string StrSave { get; }
    public string StrSelectAll { get; }
    // Public: the "Clear all" button binds it. Private, the binding could not read it and the button rendered as a
    // bare icon (ViewStringBindingVisibilityTest).
    public string StrCleanAll { get; }
    public string StrAdd { get; } = Localizer["Add"];
    public string StrDelete { get; } = Localizer["Delete"];
    public string StrTeams { get; } 
    public string StrRolePermissions { get; }
    public string StrChangePassword { get; } = Localizer["ChangePassword"];
    public string StrAddUpdateFaceId { get; } = Localizer["AddUpdateFaceId"];
    public string StrThirdLineMarker { get; } = Localizer["ThirdLineMarkerGrant"];
    public string StrThirdLineMarkerHint { get; } = Localizer["ThirdLineMarkerGrantHint"];
    public string StrGlobalScopeGrant { get; } = Localizer["GlobalScopeGrant"];
    public string StrGlobalScopeGrantHint { get; } = Localizer["GlobalScopeGrantHint"];
    public string StrExceptionalPublishGrant { get; } = Localizer["ExceptionalPublishGrant"];
    public string StrExceptionalPublishGrantHint { get; } = Localizer["ExceptionalPublishGrantHint"];
    public string StrRiskAdministratorGrant { get; } = Localizer["RiskAdministratorGrant"];
    public string StrRiskAdministratorGrantHint { get; } = Localizer["RiskAdministratorGrantHint"];

    
    #endregion

    #region PROPERTIES

    private bool _faceIDAvailable = false;
    
    public bool FaceIDAvailable
    {
        get => _faceIDAvailable;
        set => this.RaiseAndSetIfChanged(ref _faceIDAvailable, value);
    }

    private ObservableCollection<UserListing>? _users;
    public ObservableCollection<UserListing>? Users
    {
        get => _users;
        set => this.RaiseAndSetIfChanged(ref _users, value);
    }
    
    private ObservableCollection<Role>? _profiles;
    public ObservableCollection<Role>? Profiles
    {
        get => _profiles;
        set => this.RaiseAndSetIfChanged(ref _profiles, value);
    }

    private bool _faceIdSetForSelectedUser = false;
    public bool FaceIdSetForSelectedUser
    {
        get => _faceIdSetForSelectedUser;
        set => this.RaiseAndSetIfChanged(ref _faceIdSetForSelectedUser, value);
    }
    
    private Role? _selectedProfile;
    public Role? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (value != null)
            {
                var selectedPermissionsKeys = _rolesService.GetRolePermissions(value.Value);

                // Permissions holds no third-line marker (Initialize), so neither transfer list does; its own box shows it.
                ProfileGrantsThirdLine = Track9ThirdLineMarker.IsGranted(selectedPermissionsKeys);
                // Nor global_scope (T410): its own box shows it.
                ProfileGrantsGlobalScope = GlobalScopeGrant.IsGranted(selectedPermissionsKeys);

                if (Permissions != null)
                {
                    AvailableProfilePermissions = new ObservableCollection<SelectEntity>(Permissions.Where(p => !selectedPermissionsKeys.Contains(p.Key)).Select(p => new SelectEntity(
                        p.Id.ToString(), p.Name)));
                    SelectedProfilePermissions = new ObservableCollection<SelectEntity>(Permissions.Where(p => selectedPermissionsKeys.Contains(p.Key)).Select(r => new SelectEntity(
                        r.Id.ToString(), r.Name)));
                }

            }
            
            this.RaiseAndSetIfChanged(ref _selectedProfile, value);
        }
    }


    private IEnumerable<SelectEntity>? _availableProfilePermissions;
    public IEnumerable<SelectEntity>? AvailableProfilePermissions
    {
        get => _availableProfilePermissions;
        set => this.RaiseAndSetIfChanged(ref _availableProfilePermissions, value);
    }
    
    private IEnumerable<SelectEntity>? _selectedProfilePermissions;
    public IEnumerable<SelectEntity>? SelectedProfilePermissions
    {
        get => _selectedProfilePermissions;
        set => this.RaiseAndSetIfChanged(ref _selectedProfilePermissions, value);
    }
    
    private ObservableCollection<Team>? _teams;
    public ObservableCollection<Team>? Teams
    {
        get => _teams;
        set => this.RaiseAndSetIfChanged(ref _teams, value);
    }

    private Team? _selectedTeam;
    public Team? SelectedTeam
    {
        get => _selectedTeam;
        set
        {
            if (value != null)
            {
                var selectedUsersIds = TeamsService.GetUsersIds(value.Value);

                if (Users != null)
                {
                    AvailableTeamUsers = new ObservableCollection<SelectEntity>(Users.Where(u => !selectedUsersIds.Contains(u.Id)).Select(u => new SelectEntity(
                        u.Id.ToString(), u.Name)));
                    SelectedTeamUsers = new ObservableCollection<SelectEntity>(Users.Where(u => selectedUsersIds.Contains(u.Id)).Select(u => new SelectEntity(
                        u.Id.ToString(), u.Name)));
                }

            }

            
            this.RaiseAndSetIfChanged(ref _selectedTeam, value);
        }
    }
    
    private IEnumerable<SelectEntity>? _availableTeamUsers;
    public IEnumerable<SelectEntity>? AvailableTeamUsers
    {
        get => _availableTeamUsers;
        set => this.RaiseAndSetIfChanged(ref _availableTeamUsers, value);
    }
    
    private IEnumerable<SelectEntity>? _selectedTeamUsers;
    public IEnumerable<SelectEntity>? SelectedTeamUsers
    {
        get => _selectedTeamUsers;
        set => this.RaiseAndSetIfChanged(ref _selectedTeamUsers, value);
    }

    private bool _changePasswordEnabled;
    
    public bool ChangePasswordEnabled
    {
        get => _changePasswordEnabled;
        set => this.RaiseAndSetIfChanged(ref _changePasswordEnabled, value);
    }
    
    private UserListing? _selectedUser;
    public UserListing? SelectedUser
    {
        get => _selectedUser;
        set
        {
            var previous = _selectedUser;
            this.RaiseAndSetIfChanged(ref _selectedUser, value);

            // A "new user" placeholder (Id 0) lives in the list only while it is selected; leaving it unsaved drops it.
            if (previous is { Id: 0 } && !ReferenceEquals(previous, value))
                Users?.Remove(previous);

            if (value != null)
                _= GetUserDataAsync(value.Id);

        }
    }

    private bool _selectedUserHasFaceId;
    
    public bool SelectedUserHasFaceId
    {
        get => _selectedUserHasFaceId;
        set => this.RaiseAndSetIfChanged(ref _selectedUserHasFaceId, value);
    }
    
    private string? _selectedUsername = "";
    public string? SelectedUsername
    {
        get => _selectedUsername;
        set => this.RaiseAndSetIfChanged(ref _selectedUsername, value);
    }
    
    private UserDto? _user;
    public UserDto? User
    {
        get => _user;
        private set => this.RaiseAndSetIfChanged(ref _user, value);
    }

    private List<AuthenticationMethod>? _authenticationMethods;
    public List<AuthenticationMethod>? AuthenticationMethods
    {
        get => _authenticationMethods;
        set => this.RaiseAndSetIfChanged(ref _authenticationMethods, value);
    }

    private AuthenticationMethod? _selectedAuthenticationMethod;
    public AuthenticationMethod? SelectedAuthenticationMethod
    {
        get => _selectedAuthenticationMethod;
        set => this.RaiseAndSetIfChanged(ref _selectedAuthenticationMethod, value);
    }
    
    private List<Role>? _roles;
    public List<Role>? Roles
    {
        get => _roles;
        set => this.RaiseAndSetIfChanged(ref _roles, value);
    }

    private ObservableCollection<Permission>? _permissions;
    /// <summary>
    /// Every permission but the third-line marker and <c>global_scope</c>: what both editors list, and so what a bulk
    /// selection reaches. Each of the two has its own check box.
    /// </summary>
    public ObservableCollection<Permission>? Permissions
    {
        get => _permissions;
        set => this.RaiseAndSetIfChanged(ref _permissions, value);
    }

    // Stage 9.9 (S50 R10): the marker restricts rather than grants, so it is kept out of the lists, where "select all",
    // a range or a multi-item move would sweep it up, and is granted only through its own check box (Track9ThirdLineMarker).
    private Permission? _thirdLineMarker;
    public bool ThirdLineMarkerAvailable => _thirdLineMarker is not null;

    private bool _userGrantsThirdLine;
    public bool UserGrantsThirdLine
    {
        get => _userGrantsThirdLine;
        set => this.RaiseAndSetIfChanged(ref _userGrantsThirdLine, value);
    }

    private bool _profileGrantsThirdLine;
    public bool ProfileGrantsThirdLine
    {
        get => _profileGrantsThirdLine;
        set => this.RaiseAndSetIfChanged(ref _profileGrantsThirdLine, value);
    }

    // T410 (S58): global_scope widens a user to every entity, so it is kept out of the lists too — a bulk selection
    // must not grant it — and granted only through its own check box on each tab (GlobalScopeGrant).
    private Permission? _globalScopePermission;
    public bool GlobalScopeAvailable => _globalScopePermission is not null;

    private bool _userGrantsGlobalScope;
    public bool UserGrantsGlobalScope
    {
        get => _userGrantsGlobalScope;
        set => this.RaiseAndSetIfChanged(ref _userGrantsGlobalScope, value);
    }

    private bool _profileGrantsGlobalScope;
    public bool ProfileGrantsGlobalScope
    {
        get => _profileGrantsGlobalScope;
        set => this.RaiseAndSetIfChanged(ref _profileGrantsGlobalScope, value);
    }

    // T463 (S40 §11.4.1): risk_index_exceptional_publish approves the first risk-index profile without the rite. Kept out of
    // the lists like the two above, granted only to a user through its own switch (ExceptionalPublishGrant); never to a role.
    private Permission? _exceptionalPublishPermission;
    public bool ExceptionalPublishAvailable => _exceptionalPublishPermission is not null;

    private bool _userGrantsExceptionalPublish;
    public bool UserGrantsExceptionalPublish
    {
        get => _userGrantsExceptionalPublish;
        set => this.RaiseAndSetIfChanged(ref _userGrantsExceptionalPublish, value);
    }

    // T496 (S66): risk_administrator closes a risk past the governance rules. Kept out of the lists like the three above,
    // granted only to a user through its own switch (RiskAdministratorGrant); never to a role, whose grant would not count.
    private Permission? _riskAdministratorPermission;
    public bool RiskAdministratorAvailable => _riskAdministratorPermission is not null;

    private bool _userGrantsRiskAdministrator;
    public bool UserGrantsRiskAdministrator
    {
        get => _userGrantsRiskAdministrator;
        set => this.RaiseAndSetIfChanged(ref _userGrantsRiskAdministrator, value);
    }

    private string? _name;
    public string? Name
    {
        get => _name;
        set => this.RaiseAndSetIfChanged(ref _name, value);
    }

    private string? _originalUserName;
    private string? _username;
    public string? Username
    {
        get => _username;
        set => this.RaiseAndSetIfChanged(ref _username, value);
    }
    
    private string _email = "";
    public string Email
    {
        get => _email;
        set => this.RaiseAndSetIfChanged(ref _email, value);
    }
    
    private Role? _selectedRole;
    private bool _saveEnabled;

    /// <summary>
    /// Driven by the declared <c>ValidationRule</c>s (IX-4): the rules gate the Save button
    /// instead of only existing on paper, and <see cref="ExecuteSaveAsync"/> re-checks them.
    /// </summary>
    public bool SaveEnabled
    {
        get => _saveEnabled;
        set => this.RaiseAndSetIfChanged(ref _saveEnabled, value);
    }

    public Role? SelectedRole
    {
        get => _selectedRole;
        set => this.RaiseAndSetIfChanged(ref _selectedRole, value);
    }
    
    private UserListing? _selectedManager;
    public UserListing? SelectedManager
    {
        get => _selectedManager;
        set => this.RaiseAndSetIfChanged(ref _selectedManager, value);
    }
    
    //private List<Permission>? _selectedPermissions;

    private SelectionModel<Permission> _permissionSelection;
    public SelectionModel<Permission> PermissionSelection
    {
        get => _permissionSelection;
        set => this.RaiseAndSetIfChanged(ref _permissionSelection, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> BtSelectAllClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCleanAllClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddUserClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveTeamClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteTeamClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddTeamClicked { get; }
    public ReactiveCommand<Window, RxVoid> BtSaveClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddFaceClicked { get; }
    public ReactiveCommand<Window, RxVoid> BtDeleteClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtAddProfileClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDeleteProfileClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtSaveProfileClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtChangePasswordClicked { get; }
    
    
    #endregion

    #region SERVICES
        private readonly IUsersService _usersService = GetService<IUsersService>();
        private readonly IAuthenticationService _authenticationService = GetService<IAuthenticationService>();
        private readonly IRolesService _rolesService = GetService<IRolesService>();
        private readonly IDialogService _dialogService = GetService<IDialogService>();

        private IFaceIDService FaceIDService { get; } = GetService<IFaceIDService>();
        
        private ITeamsService TeamsService { get; }

    #endregion
    
    #region FIELDS
    
    private bool _initialized;
    
    #endregion
    
    #region CONSTRUCTOR
    public UsersViewModel()
    {
        StrUsers = Localizer["Users"];
        StrProfiles = Localizer["Profiles"];
        StrDetails = Localizer["Details"];
        StrName = Localizer["Name"];
        StrUserName = Localizer["Username"];
        StrType = Localizer["Type"];
        StrEnabled = Localizer["Enabled"];
        StrLocked = Localizer["Locked"];
        StrAdmin = Localizer["Admin"];
        StrFlags = Localizer["Flags"];
        StrEmail = Localizer["Email"];
        StrRole = Localizer["Role"];
        StrManager = Localizer["Manager"];
        StrInformations = Localizer["Informations"];
        StrLastLogin = Localizer["LastLogin"] + ":";
        StrLastPasswordChange = Localizer["LastPasswordChange"] + ":";
        StrSave = Localizer["Save"];
        StrPermissions = Localizer["Permissions"];
        StrSelectAll = Localizer["SelectAll"];
        StrCleanAll = Localizer["CleanAll"];
        StrTeams = Localizer["Teams"];
        StrTeamMembers = Localizer["TeamMembers"];
        StrRolePermissions = Localizer["RolePermissions"];
        

        //_selectedPermissions = new List<Permission>();
        _permissionSelection = new SelectionModel<Permission>
        {
            SingleSelect = false
        };

        TeamsService = GetService<ITeamsService>();

        _users = new ObservableCollection<UserListing>();
        _usersService.UserAdded += (_, user) => _users.Add(user.User!);        
        AuthenticationService.AuthenticationSucceeded += (_, _) =>
        {
            _= Initialize();
        };
        
        BtSelectAllClicked = ReactiveCommand.Create(() =>
        {
            // Stage 9.9 (S50 R10): "select all" never ticks the third-line marker. It restricts rather than grants, and
            // swept up with everything else it would make the user read-only. The list no longer holds it (Initialize);
            // the filter stays as a second guard should it ever be listed again.
            var source = ((IEnumerable<Permission>?)PermissionSelection.Source)?.ToList() ?? [];
            for (var i = 0; i < source.Count; i++)
                if (Model.DecisionCycle.ThirdLineAssurance.IsBulkGrantable(source[i].Key) &&
                    Model.Entities.GlobalScopePermission.IsBulkGrantable(source[i].Key) &&
                    Model.Entities.ExceptionalPublishPermission.IsBulkGrantable(source[i].Key) &&
                    Model.Entities.RiskAdministratorPermission.IsBulkGrantable(source[i].Key))
                    PermissionSelection.Select(i);
        });
        
        BtCleanAllClicked = ReactiveCommand.Create(() =>
        {
            PermissionSelection.DeselectRange(0, ((IEnumerable<Permission>)PermissionSelection.Source!).Count());
        });
        
        BtSaveClicked = ReactiveCommand.CreateFromTask<Window>(ExecuteSaveAsync);
        BtAddUserClicked = ReactiveCommand.Create(ExecuteAddUser);
        BtDeleteClicked = ReactiveCommand.Create<Window>(ExecuteDelete);
        BtSaveTeamClicked = ReactiveCommand.Create(ExecuteSaveTeam);
        BtDeleteTeamClicked = ReactiveCommand.Create(ExecuteDeleteTeam);
        BtAddTeamClicked = ReactiveCommand.Create(ExecuteAddTeam);
        BtAddProfileClicked = ReactiveCommand.Create(ExecuteAddProfile);
        BtDeleteProfileClicked = ReactiveCommand.Create(ExecuteDeleteProfile);
        BtSaveProfileClicked = ReactiveCommand.Create(ExecuteSaveProfile);
        BtChangePasswordClicked = ReactiveCommand.CreateFromTask(ExecuteChangePassword);
        BtAddFaceClicked = ReactiveCommand.CreateFromTask(ExecuteAddFaceAsync);
            
        this.ValidationRule(
            viewModel => viewModel.SelectedRole, 
            prob => prob != null,
            Localizer["PleaseSelectOneMSG"]);
        this.ValidationRule(
            viewModel => viewModel.SelectedAuthenticationMethod, 
            prob => prob != null,
            Localizer["PleaseSelectOneMSG"]);
        
        this.ValidationRule(
            viewModel => viewModel.Name, 
            name => !string.IsNullOrWhiteSpace(name),
            Localizer["PleaseEnterAValueMSG"]);
        
        this.ValidationRule(
            viewModel => viewModel.Email, 
            email => !string.IsNullOrWhiteSpace(email),
            Localizer["PleaseEnterAValueMSG"]);
        
        IObservable<bool> emailValid =
            this.WhenAnyValue(
                x => x.Email,
                (email) =>
                {
                    Regex regex = new Regex(@"^([\w\.\-]+)@([\w\-]+)((\.(\w){2,3})+)$");
                    Match match = regex.Match(email);
                    if (match.Success)
                        return true;
                    else
                        return false;

                });
        
        this.ValidationRule(
            viewModel => viewModel.Email,
            emailValid,
            Localizer["EnterAValidEmailMSG"]);
        
        this.ValidationRule(
            viewModel => viewModel.Username, 
            uname => !string.IsNullOrWhiteSpace(uname),
            Localizer["PleaseEnterAValueMSG"]);
        
        IObservable<bool> usernameUnique =
            this.WhenAnyValue(
                x => x.Username,
                (username) =>
                {
                    if ( _originalUserName == username) return true;
                    if(Users == null) return false;
                    var found = Users.ToList().Find(x => x.Username == username);
                    return found == null;
                });
        
        this.ValidationRule(
            viewModel => viewModel.Username,
            usernameUnique,
            Localizer["UsernameMustBeUniqueMSG"]);

        this.IsValid()
            .Subscribe(valid => SaveEnabled = valid);

    }
    
    #endregion

    #region METHODS

    // Incremented by every GetUserDataAsync call: a load that finds it moved on belongs to a user that is no longer selected.
    private int _userLoadVersion;

    private bool IsUserLoadStale(int loadVersion, int userId) =>
        loadVersion != _userLoadVersion || SelectedUser?.Id != userId;

    // Marks a task's failure as observed, so one that is abandoned (a stale load, or a sibling that threw first) never
    // surfaces as an unobserved exception.
    private static void ObserveFailure(Task task) =>
        task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    private async Task GetUserDataAsync(int userId)
    {
        var loadVersion = ++_userLoadVersion;
        ResetSecurityKeySection();
        try
            {
                if (userId > 0)
                {
                    // The three reads are independent, so they run together; each result is applied only if this
                    // load is still the current one, or a slow answer for one user would paint onto the next.
                    var userTask = _usersService.GetUserAsync(userId);
                    var permissionsTask = _usersService.GetUserPermissionsAsync(userId);
                    var faceIdTask = FaceIdEnrollmentLoader.LoadAsync(FaceIDService, FaceIDAvailable, userId);
                    ObserveFailure(userTask);
                    ObserveFailure(permissionsTask);
                    ObserveFailure(faceIdTask);

                    var loadedUser = await userTask;
                    if (IsUserLoadStale(loadVersion, userId)) return;
                    User = loadedUser;
                    
                    
                    if(AuthenticationMethods != null)
                        SelectedAuthenticationMethod = AuthenticationMethods.ToList()
                            .Find(x => x.Name!.ToLower() == User.Type.ToLower());
                    SelectedRole = Roles?.Find(x => x.Value == User.RoleId);
                    SelectedManager = Users?.ToList().Find(x => x.Id == User.Manager);
                    Name = User.Name;
                    _originalUserName = User.UserName;
                    Username = User.UserName;
                    Email = User.Email;
                    
                    var enrollment = await faceIdTask;
                    if (IsUserLoadStale(loadVersion, userId)) return;
                    SelectedUserHasFaceId = enrollment.Enabled;
                    FaceIdSetForSelectedUser = enrollment.FaceSet;
                    
                    // S60 T435: an account that signs in with a key has no password, and the server refuses to set one.
                    if(SelectedAuthenticationMethod != null && SelectedAuthenticationMethod.Name!.ToLower() == "local"
                       && User.SignInMethod != DAL.Enums.SignInMethod.SecurityKey)
                        ChangePasswordEnabled = true;
                    else
                        ChangePasswordEnabled = false;
                    _ = LoadSecurityKeysAsync(userId, loadVersion);
                    var userPermissions = await permissionsTask;
                    if (IsUserLoadStale(loadVersion, userId)) return;
                    if (PermissionSelection.Source != null)
                    {
                        var listed = ((IEnumerable<Permission>)PermissionSelection.Source!).ToList();
                        var indexById = new Dictionary<int, int>(listed.Count);
                        for (var i = 0; i < listed.Count; i++)
                            indexById.TryAdd(listed[i].Id, i);
                        PermissionSelection.DeselectRange(0, listed.Count);
                        foreach (var permission in userPermissions)
                        {
                            // The third-line marker is not listed (Initialize): its box below carries it.
                            if (indexById.TryGetValue(permission.Id, out var index)) PermissionSelection.Select(index);
                        }
                    }
                    UserGrantsThirdLine = Track9ThirdLineMarker.IsGranted(userPermissions.Select(p => p.Key));
                    UserGrantsGlobalScope = GlobalScopeGrant.IsGranted(userPermissions.Select(p => p.Key));
                    UserGrantsExceptionalPublish = ExceptionalPublishGrant.IsGranted(userPermissions.Select(p => p.Key));
                    UserGrantsRiskAdministrator = RiskAdministratorGrant.IsGranted(userPermissions.Select(p => p.Key));

                }
                else
                {
                    ChangePasswordEnabled = false;
                    User = new UserDto()
                    {
                        Id = 0,
                        Name = "",
                        UserName = "",
                        RoleId = 0,
                        Manager = 0,
                        Type = "",
                        Email = "",
                        Enabled = true,
                        ChangePassword = 0,
                        Lockout = false
                    };
                    _originalUserName = "";
                    Name = "";
                    Username = "";
                    Email = "";
                    SelectedManager = null;
                    SelectedRole = null;
                    SelectedAuthenticationMethod = null;
                    PermissionSelection.DeselectRange(0, ((IEnumerable<Permission>)PermissionSelection.Source!).Count());
                    UserGrantsThirdLine = false;
                    UserGrantsGlobalScope = false;
                    UserGrantsExceptionalPublish = false;
                    UserGrantsRiskAdministrator = false;

                }

                
            }catch(Exception e)
            {
                Console.WriteLine(e);
            }
    }
    
    
    private async Task ExecuteAddFaceAsync()
    {
        if (SelectedUser == null)
        {
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["FirstSelectAUserMSG"] ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
            return;
        }

        try
        {
            var result = await _dialogService
                .ShowDialogAsync<FaceImageDialogResult, FaceImageDialogParameter>(
                    nameof(AddFaceImageViewModel),
                    new FaceImageDialogParameter { UserId = SelectedUser.Id });

            if (result?.Action == ResultActions.Ok)
            {
                await GetSelectedUserFaceIdStatusAsync(SelectedUser.Id);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Error adding face image: " + ex.Message);
        }
        
    }
    private async Task GetSelectedUserFaceIdStatusAsync(int id)
    {
        var enrollment = await FaceIdEnrollmentLoader.LoadAsync(FaceIDService, FaceIDAvailable, id);
        SelectedUserHasFaceId = enrollment.Enabled;
        FaceIdSetForSelectedUser = enrollment.FaceSet;
    }

    private async Task ExecuteChangePassword()
    {
       
        var dialogPassword = await _dialogService.ShowDialogAsync<StringDialogResult>(nameof(ChangePasswordDialogViewModel));
        if (dialogPassword == null) return;
        if (dialogPassword.Action == ResultActions.Ok)
        {
            try
            {
                _usersService.ChangePassword(SelectedUser!.Id, dialogPassword.Result!);
            }
            catch (Exception ex)
            {
                var msgError = MessageBoxManager
                    .GetMessageBoxStandard(new MessageBoxStandardParams
                    {
                        ContentTitle = Localizer["Error"],
                        ContentMessage = Localizer["ErrorChangingPasswordMSG"] + " " + ex.Message,
                        Icon = Icon.Error,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner
                    });

                await msgError.ShowAsync();
            }
            
        }

    }
    
    private async void ExecuteDelete(Window baseWindow)
    {
        if (SelectedUser == null)
        {
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["FirstSelectAUserMSG"] ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
            return;
        }
        
        // GetAuthenticatedUserInfo returns an HTTP status code; the guard compares the signed-in account's id.
        if (UserDeletionGuard.IsSignedInUser(_authenticationService, SelectedUser.Id))
        {
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["YouCannotDeleteYourselfMSG"] ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
            return;
        }

        if (!await ConfirmationDialog.ConfirmDeleteAsync(SelectedUser.Name)) return;
        
        try
        {
            _usersService.DeleteUser(SelectedUser.Id);
            Users?.Remove(SelectedUser);
            SelectedUser = null;
        }
        catch (Exception ex)
        {
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["UnexpectedErrorMSG"] + "\n" + ex.Message ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }
    }

    private async void ExecuteSaveTeam()
    {
        try
        {
            
            var selectedUsersIds = SelectedTeamUsers?.Select(u => int.Parse(u.Key)).ToList();
            if (selectedUsersIds == null) return;
            if (SelectedTeam == null) return;
            TeamsService.UpdateUsers(SelectedTeam.Value, selectedUsersIds);
            
            Toasts.Success(Localizer["TeamSavedMSG"]);
            
        }catch(Exception e)
        {
            Console.WriteLine(e);
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["PleaseCorrectTheErrorsMSG"] + " " + e.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }

    }

    private async void ExecuteSaveProfile()
    {
        try
        {
            
            var selectedPermissionIds = SelectedProfilePermissions?.Select(s => Int32.Parse(s.Key)).ToList();
            if (selectedPermissionIds == null) return;
            if (SelectedProfile == null) return;
            
            var selectedPermissionKeys = Permissions?.Where(p => selectedPermissionIds.Contains(p.Id)).Select(p => p.Key).ToList();
            if(selectedPermissionKeys == null) return;
            
            _rolesService.UpdateRolePermissions(SelectedProfile.Value, RiskAdministratorGrant.ForRole(
                ExceptionalPublishGrant.ForRole(
                GlobalScopeGrant.Compose(
                    Track9ThirdLineMarker.Compose(selectedPermissionKeys, _thirdLineMarker, ProfileGrantsThirdLine),
                    _globalScopePermission, ProfileGrantsGlobalScope))));
            
            Toasts.Success(Localizer["ProfileSavedMSG"]);
            
        }catch(Exception e)
        {
            Console.WriteLine(e);
            // Stage 9.9 (S50 R10): the third line's 403, and the 422 for the marker on the role the caller holds.
            if (Track9UserAdministrationRefusal.MessageKey(e, _authenticationService.AuthenticatedUserInfo) is { } refusal)
            {
                await ShowSaveRefusalAsync(refusal);
                return;
            }
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["PleaseCorrectTheErrorsMSG"] + " " + e.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }
    }
    
    private async void ExecuteAddTeam()
    {
        
        var parameter = new StringDialogParameter()
        {
            Title = Localizer["EditTeam"],
            FieldName = Localizer["TeamName"]
        };
        
        var dialogEdit = await _dialogService.ShowDialogAsync<StringDialogResult, StringDialogParameter>(nameof(EditSingleStringDialogViewModel), parameter);
        
        if(dialogEdit == null) return;

        if (dialogEdit.Action != ResultActions.Ok) return;

        try
        {
            var newTeam = new Team()
            {
                Name = dialogEdit.Result!,
                Users = new List<User>(),
                Value = 0
            };


            var team = TeamsService.Create(newTeam);
            Teams?.Add(team);
            SelectedTeam = team;
        }
        catch (Exception ex)
        {
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErroAddingTeamMSG"] + " " + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }


    }

    private async void ExecuteDeleteTeam()
    {
        if (SelectedTeam == null) return;

        if (!await ConfirmationDialog.ConfirmDeleteAsync(SelectedTeam.Name)) return;
        
        
        try
        {
            if(SelectedTeam == null) return;
            TeamsService.Delete(SelectedTeam.Value);
            
            Toasts.Success(Localizer["TeamDeletedMSG"]);
            
            Teams?.Remove(SelectedTeam);
            
            SelectedTeam = null;
            
        }catch(Exception e)
        {
            Console.WriteLine(e);
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorDeletingMSG"] + " " + e.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }
    }

    private async void ExecuteAddProfile()
    {
        var parameter = new StringDialogParameter()
        {
            Title = Localizer["EditProfile"],
            FieldName = Localizer["ProfileName"]
        };
        
        var dialogEdit = await _dialogService.ShowDialogAsync<StringDialogResult, StringDialogParameter>(nameof(EditSingleStringDialogViewModel), parameter);
        
        if(dialogEdit == null) return;

        if (dialogEdit.Action != ResultActions.Ok) return;

        try
        {
            var newRole = new Role()
            {
                Name = dialogEdit.Result!,
                Users = new List<User>(),
                Permissions = new List<Permission>(),
                Admin = false,
                Default = null,
                Value = 0
            };


            var role = _rolesService.Create(newRole);
            Profiles?.Add(role);
            SelectedProfile = role;
        }
        catch (Exception ex)
        {
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorCreatingRoleMSG"] + " " + ex.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }
    }
    
    private async void ExecuteDeleteProfile()
    {
        if (SelectedProfile == null) return;

        if (!await ConfirmationDialog.ConfirmDeleteAsync(SelectedProfile.Name)) return;
        
        
        try
        {
            if(SelectedProfile == null) return;
            _rolesService.Delete(SelectedProfile.Value);
            
            Toasts.Success(Localizer["ProfileDeletedMSG"]);
            
            Profiles?.Remove(SelectedProfile);
            
            SelectedProfile = null;
            
        }catch(Exception e)
        {
            Console.WriteLine(e);
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["ErrorDeletingMSG"] + " " + e.Message,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
        }
    }
    
    private async Task ExecuteSaveAsync(Window baseWindow)
    {
        // A second click while the first save is still in flight would create the user twice.
        if (IsBusy) return;

        // IX-4: the rules are enforced here, not just reflected in the button state.
        // Without this, SelectedRole!/SelectedAuthenticationMethod! below can throw.
        if (!SaveEnabled)
        {
            await MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["PleaseFillRequiredFieldsMSG"],
                    Icon = Icon.Warning,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                })
                .ShowAsync();
            return;
        }

        User ??= new UserDto();
        User.UserName = Username!;
        User.Email = Email;
        User.RoleId = SelectedRole!.Value;
        if(SelectedManager != null) User.Manager = SelectedManager!.Id;
        User.Name = Name!;
        User.Type = SelectedAuthenticationMethod!.Name!.ToLower();
        
        _authenticationService.GetAuthenticatedUserInfo();
        var caller = _authenticationService.AuthenticatedUserInfo;
        var loggedUserId = caller!.UserId;

        // Stage 9.9 (S50 R10): the third line reads and never writes, administrators included, so the server refuses
        // every save of theirs (ThirdLineReadOnlyRequirement). Say so rather than send it and report a bare failure.
        if (Track9UserAdministrationRefusal.CallerIsReadOnly(caller))
        {
            await ShowSaveRefusalAsync(Track9UserAdministrationRefusal.ThirdLineReadOnlyKey);
            return;
        }

        // Nor may an administrator tick the marker on their own account: the account could not take it off again. The
        // server refuses it too (422); checked here first because the user is saved before its permissions.
        if (Track9UserAdministrationRefusal.AppointsSelf(User.Id, caller, UserGrantsThirdLine))
        {
            await ShowSaveRefusalAsync(Track9UserAdministrationRefusal.SelfAppointmentKey);
            return;
        }
        
        if(User.Id == loggedUserId  && !User.Enabled)
        {
            
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Error"],
                    ContentMessage = Localizer["YouCannotDisableYourselfMSG"] ,
                    Icon = Icon.Error,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            await msgError.ShowAsync();
            return;
        }
        if(User.Id == loggedUserId && !User.Admin)
        {
            
            var msgError = MessageBoxManager
                .GetMessageBoxStandard(new MessageBoxStandardParams
                {
                    ContentTitle = Localizer["Warning"],
                    ContentMessage = Localizer["RemovingYourAdminRightsMSG"] ,
                    Icon = Icon.Warning,
                    ButtonDefinitions = ButtonEnum.YesNo,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                });

            var result = await msgError.ShowAsync();
            if (result == ButtonResult.No) return;
        }
        
        try
        {
            // Inside the try: a refusal of the user itself (the 403 of the third line, the 422 of a move into a
            // third-line role) used to escape to the app-wide handler, which showed only "Error saving users".
            // The REST calls run on the thread pool so the window keeps painting, with IsBusy driving the progress bar.
            // An existing user and their permissions go in one request (UserSaveSequence); the FaceID flag only while
            // the plugin is active. A refusal still surfaces here as the same exception.
            var toSave = User;
            var permissionsToSave = RiskAdministratorGrant.Compose(ExceptionalPublishGrant.Compose(GlobalScopeGrant.Compose(
                Track9ThirdLineMarker.Compose(
                _permissionSelection.Source != null ? _permissionSelection.SelectedItems : new List<Permission?>(),
                _thirdLineMarker, UserGrantsThirdLine), _globalScopePermission, UserGrantsGlobalScope),
                _exceptionalPublishPermission, UserGrantsExceptionalPublish),
                _riskAdministratorPermission, UserGrantsRiskAdministrator);
            var enableFaceId = SelectedUserHasFaceId;
            var faceIdActive = FaceIDAvailable;

            await WithBusyAsync(async () =>
            {
                var saved = await Task.Run(() => UserSaveSequence.RunAsync(_usersService, FaceIDService, faceIdActive,
                    toSave, permissionsToSave, enableFaceId));
                User = saved;
            });

            // A freshly created user is not in the list yet: swap the placeholder for its real listing.
            if (Users != null && Users.All(u => u.Id != User.Id))
            {
                foreach (var stale in Users.Where(u => u.Id == 0).ToList()) Users.Remove(stale);
                Users.Add(new UserListing { Id = User.Id, Name = User.Name, Username = User.UserName });
            }
            SelectedUser = Users?.ToList().FirstOrDefault(u => u.Id == User.Id);
        
            Toasts.Success(Localizer["UserCreatedSuccessfully"]);
        }catch (Exception ex)
        {
            Logger.Error(ex, "Error saving user {UserId}", User.Id);
            // A refusal is explained in the session language; anything else keeps the generic message. The server's own
            // text is English and is already in the log, so it is not shown.
            await ShowSaveRefusalAsync(Track9UserAdministrationRefusal.MessageKey(ex, caller) ?? "ErrorSavingUserMSG");
        }

    }

    private Task ShowSaveRefusalAsync(string messageKey) =>
        MessageBoxManager
            .GetMessageBoxStandard(new MessageBoxStandardParams
            {
                ContentTitle = Localizer["Error"],
                ContentMessage = Localizer[messageKey],
                Icon = Icon.Error,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            })
            .ShowAsync();
    
    private void ExecuteAddUser()
    {
        // The placeholder must be an item of the list: a ListBox resets a SelectedItem that is not in its ItemsSource
        // to null, which hid the details pane and made the user click "+" twice.
        var placeholder = new UserListing()
        {
            Id = 0,
            Name = "",
            Username = "",
        };
        foreach (var stale in Users?.Where(u => u.Id == 0).ToList() ?? new List<UserListing>())
            Users!.Remove(stale);
        Users?.Add(placeholder);
        SelectedUser = placeholder;
    }
    
    public Task Initialize() => WithBusyAsync(async () =>
    {
        if (_initialized) return;

        // The reads do not depend on one another, so they go out together; the properties are assigned afterwards.
        var usersTask = _usersService.GetAllAsync();
        var rolesTask = _rolesService.GetAllRolesAsync();
        var permissionsTask = _usersService.GetAllPermissionsAsync();
        var teamsTask = TeamsService.GetAllAsync();
        var faceIDInfoTask = FaceIDService.GetInfo();
        await Task.WhenAll(usersTask, rolesTask, permissionsTask, teamsTask, faceIDInfoTask);

        Users = new ObservableCollection<UserListing>(usersTask.Result);
        AuthenticationMethods = AuthenticationService.GetAuthenticationMethods();
        var allRoles = rolesTask.Result;
        Roles = allRoles;
        var allPermissions = permissionsTask.Result;
        _thirdLineMarker = Track9ThirdLineMarker.Find(allPermissions);
        this.RaisePropertyChanged(nameof(ThirdLineMarkerAvailable));
        _globalScopePermission = GlobalScopeGrant.Find(allPermissions);
        this.RaisePropertyChanged(nameof(GlobalScopeAvailable));
        _exceptionalPublishPermission = ExceptionalPublishGrant.Find(allPermissions);
        this.RaisePropertyChanged(nameof(ExceptionalPublishAvailable));
        _riskAdministratorPermission = RiskAdministratorGrant.Find(allPermissions);
        this.RaisePropertyChanged(nameof(RiskAdministratorAvailable));
        Permissions = new ObservableCollection<Permission>(RiskAdministratorGrant.Selectable(ExceptionalPublishGrant.Selectable(
            GlobalScopeGrant.Selectable(Track9ThirdLineMarker.Selectable(allPermissions)))));
        Teams = new ObservableCollection<Team>(teamsTask.Result);
        // A copy, not the same list: Roles is a List<Role> the selection looks into, Profiles is an editable collection.
        Profiles = new ObservableCollection<Role>(allRoles);

        var faceIDInfo = faceIDInfoTask.Result;
        if (faceIDInfo != null)
        {
            FaceIDAvailable = faceIDInfo.IsServiceAvailable;
        }

        _initialized = true;
    });
    #endregion
    
}
