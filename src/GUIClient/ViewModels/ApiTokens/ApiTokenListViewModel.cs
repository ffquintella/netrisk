using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools;
using GUIClient.Tools.ApiTokens;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Exceptions;
using Model.Findings;
using ReactiveUI;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.ApiTokens;

/// <summary>One choice of the State filter; <see cref="State"/> null is every state.</summary>
public sealed record ApiTokenStateFilter(ApiTokenState? State, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The one token list (T592, S77 "List", IX-5 "one job, one UI"), hosted by the Account window's API tokens tab
/// (<see cref="ApiTokenListMode.Own"/>, <c>/ApiTokens/mine</c>) and by Administration → API tokens
/// (<see cref="ApiTokenListMode.All"/>, with the owner filter). Issue opens the editor dialog, then the secret dialog;
/// Rotate and Revoke confirm first (IX-4) and are disabled with the reason as their tooltip.
/// </summary>
public class ApiTokenListViewModel : ViewModelBase
{
    #region LANGUAGE

    public string StrApiTokens { get; } = Localizer[ApiTokenText.ApiTokens];
    public string StrName { get; } = Localizer[ApiTokenText.Name];
    public string StrOwner { get; } = Localizer[ApiTokenText.Owner];
    public string StrKeyId { get; } = Localizer[ApiTokenText.KeyId];
    public string StrScopes { get; } = Localizer[ApiTokenText.Scopes];
    public string StrEntity { get; } = Localizer[ApiTokenText.Entity];
    public string StrExpiresAt { get; } = Localizer[ApiTokenText.ExpiresAt];
    public string StrCreated { get; } = Localizer[ApiTokenText.Created];
    public string StrState { get; } = Localizer[ApiTokenText.State];
    public string StrPermissions { get; } = Localizer[ApiTokenText.Permissions];
    public string StrIssueToken { get; } = Localizer[ApiTokenText.IssueToken];
    public string StrRotate { get; } = Localizer[ApiTokenText.Rotate];
    public string StrRevoke { get; } = Localizer[ApiTokenText.Revoke];
    public string StrReload { get; } = Localizer[ApiTokenText.Reload];
    public string StrRetry { get; } = Localizer[ApiTokenText.Retry];
    public string StrShowRevoked { get; } = Localizer[ApiTokenText.ShowRevoked];

    #endregion

    private IApiTokenService Tokens { get; } = GetService<IApiTokenService>();
    private IDialogService Dialogs { get; } = GetService<IDialogService>();

    private readonly ApiTokenOwnerChoice AnyOwner = new(0, Localizer[ApiTokenText.AllOwners]);

    private bool _reloadOnFilter;

    public ApiTokenListViewModel(ApiTokenListMode mode)
    {
        Mode = mode;
        var user = AuthenticationService.AuthenticatedUserInfo;
        CanManage = mode == ApiTokenListMode.All
            ? AdminRoleClaim.IsHeldBy(user) && PermissionGate.Allows(user, ApiTokenPolicy.OwnTokensPermission)
            : PermissionGate.Allows(user, ApiTokenPolicy.OwnTokensPermission);

        StateFilters =
        [
            new ApiTokenStateFilter(null, Localizer[ApiTokenText.AllStates]),
            .. Enum.GetValues<ApiTokenState>().Select(s => new ApiTokenStateFilter(s, Localizer[StateKey(s)]))
        ];
        _selectedStateFilter = StateFilters[0];
        OwnerFilters.Add(AnyOwner);
        _selectedOwnerFilter = AnyOwner;

        BtIssueClicked = ReactiveCommand.CreateFromTask(IssueAsync);
        BtRotateClicked = ReactiveCommand.CreateFromTask(RotateAsync);
        BtRevokeClicked = ReactiveCommand.CreateFromTask(RevokeAsync);
        BtReloadClicked = ReactiveCommand.CreateFromTask(LoadAsync);
        UpdateActions();
    }

    #region PROPERTIES

    public ApiTokenListMode Mode { get; }

    public bool IsAllMode => Mode == ApiTokenListMode.All;

    /// <summary>Own: <c>api_tokens_own</c> or the administrator flag. All: the administrator flag.</summary>
    public bool CanManage { get; }

    public string IssueTip => CanManage ? StrIssueToken : Localizer[ApiTokenText.NoPermission];

    public ObservableCollection<ApiTokenRow> Rows { get; } = new();

    private ApiTokenRow? _selectedRow;

    public ApiTokenRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            Detail = value == null ? null : ApiTokenDetail.For(value.Token, Mode, Localize, DateTime.UtcNow);
            UpdateActions();
        }
    }

    private ApiTokenDetail? _detail;

    public ApiTokenDetail? Detail
    {
        get => _detail;
        private set
        {
            this.RaiseAndSetIfChanged(ref _detail, value);
            this.RaisePropertyChanged(nameof(HasDetail));
        }
    }

    public bool HasDetail => _detail != null;

    public ApiTokenStateFilter[] StateFilters { get; }

    private ApiTokenStateFilter _selectedStateFilter;

    public ApiTokenStateFilter SelectedStateFilter
    {
        get => _selectedStateFilter;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedStateFilter, value ?? StateFilters[0]);
            ReloadForFilter();
        }
    }

    public ObservableCollection<ApiTokenOwnerChoice> OwnerFilters { get; } = new();

    private ApiTokenOwnerChoice _selectedOwnerFilter;

    public ApiTokenOwnerChoice SelectedOwnerFilter
    {
        get => _selectedOwnerFilter;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedOwnerFilter, value ?? AnyOwner);
            ReloadForFilter();
        }
    }

    private bool _showRevoked;

    public bool ShowRevoked
    {
        get => _showRevoked;
        set
        {
            this.RaiseAndSetIfChanged(ref _showRevoked, value);
            ReloadForFilter();
        }
    }

    private bool _isRotateEnabled;
    public bool IsRotateEnabled { get => _isRotateEnabled; private set => this.RaiseAndSetIfChanged(ref _isRotateEnabled, value); }

    private string _rotateTip = string.Empty;
    public string RotateTip { get => _rotateTip; private set => this.RaiseAndSetIfChanged(ref _rotateTip, value); }

    private bool _isRevokeEnabled;
    public bool IsRevokeEnabled { get => _isRevokeEnabled; private set => this.RaiseAndSetIfChanged(ref _isRevokeEnabled, value); }

    private string _revokeTip = string.Empty;
    public string RevokeTip { get => _revokeTip; private set => this.RaiseAndSetIfChanged(ref _revokeTip, value); }

    private string? _notice;

    /// <summary>Why the list area shows a sentence instead of rows; never a blank grid (S77).</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            this.RaiseAndSetIfChanged(ref _notice, value);
            this.RaisePropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrWhiteSpace(_notice);

    private bool _isRetryVisible;
    public bool IsRetryVisible { get => _isRetryVisible; private set => this.RaiseAndSetIfChanged(ref _isRetryVisible, value); }

    private string _summary = string.Empty;
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtIssueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRotateClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtRevokeClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtReloadClicked { get; }

    #endregion

    public async Task InitializeAsync()
    {
        if (CanManage && IsAllMode)
        {
            try
            {
                var users = await GetService<IUsersService>().GetAllAsync();
                foreach (var user in users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase))
                    OwnerFilters.Add(new ApiTokenOwnerChoice(user.Id, string.IsNullOrWhiteSpace(user.Username)
                        ? user.Name
                        : $"{user.Name} ({user.Username})"));
            }
            catch (Exception ex)
            {
                // The list still loads; only the owner filter is short of names.
                Logger.Warning("The API token owner filter could not load the users: {Message}", ex.Message);
            }
        }

        _reloadOnFilter = true;
        await LoadAsync();
    }

    #region METHODS

    private static string Localize(string key) => Localizer[key].Value;

    private static string StateKey(ApiTokenState state) => state switch
    {
        ApiTokenState.Active => ApiTokenText.StateActive,
        ApiTokenState.ExpiringSoon => ApiTokenText.StateExpiringSoon,
        ApiTokenState.Expired => ApiTokenText.StateExpired,
        ApiTokenState.OwnerDisabled => ApiTokenText.StateOwnerDisabled,
        ApiTokenState.EntityDeleted => ApiTokenText.StateEntityDeleted,
        _ => ApiTokenText.StateRevoked
    };

    private bool IsFiltered => _selectedStateFilter.State != null || (IsAllMode && _selectedOwnerFilter.Id != 0);

    private void ReloadForFilter()
    {
        if (_reloadOnFilter) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (!CanManage)
        {
            ShowNotice(ApiTokenListRules.Notice(Mode, false, false, 0, IsFiltered), null);
            return;
        }

        var query = new ApiTokenListQuery
        {
            IncludeRevoked = _showRevoked || _selectedStateFilter.State == ApiTokenState.Revoked,
            State = _selectedStateFilter.State,
            OwnerId = IsAllMode && _selectedOwnerFilter.Id != 0 ? _selectedOwnerFilter.Id : null
        };

        try
        {
            var tokens = await Tokens.ListAsync(Mode, query);
            var selectedId = _selectedRow?.Id;
            var now = DateTime.UtcNow;

            Rows.Clear();
            foreach (var token in tokens) Rows.Add(new ApiTokenRow(token, Localize, now));
            SelectedRow = Rows.FirstOrDefault(r => r.Id == selectedId);
            Summary = ApiTokenListRules.Summary(tokens, Localize);
            ShowNotice(ApiTokenListRules.Notice(Mode, true, false, Rows.Count, IsFiltered), null);
        }
        catch (Exception ex)
        {
            // The service's sentence names the route, the status and who answered (S77 "Load failed").
            Logger.Warning("The API token list could not load: {Message}", ex.Message);
            Rows.Clear();
            SelectedRow = null;
            Summary = string.Empty;
            ShowNotice(ApiTokenListNotice.LoadFailed, ex is DataNotFoundException ? Localizer["ItemNotFoundMSG"] : ex.Message);
        }
    }

    private void ShowNotice(ApiTokenListNotice notice, string? failure)
    {
        Notice = notice == ApiTokenListNotice.LoadFailed
            ? failure
            : ApiTokenListRules.NoticeKey(notice) is { } key ? Localizer[key].Value : null;
        IsRetryVisible = notice == ApiTokenListNotice.LoadFailed;
    }

    private void UpdateActions()
    {
        var token = _selectedRow?.Token;
        var rotate = ApiTokenListRules.RotateBlock(token, CanManage);
        IsRotateEnabled = rotate == null;
        RotateTip = rotate == null ? StrRotate : Localizer[rotate];

        var revoke = ApiTokenListRules.RevokeBlock(token, CanManage);
        IsRevokeEnabled = revoke == null;
        RevokeTip = revoke == null ? StrRevoke : Localizer[revoke];
    }

    private async Task IssueAsync()
    {
        if (!CanManage) return;

        var user = AuthenticationService.AuthenticatedUserInfo;
        var result = await Dialogs.ShowDialogAsync<IssueApiTokenDialogResult, IssueApiTokenDialogParameter>(
            nameof(IssueApiTokenDialogViewModel), new IssueApiTokenDialogParameter
            {
                Mode = Mode,
                OwnerName = IsAllMode ? null : user?.UserName,
                OwnerId = IsAllMode && _selectedOwnerFilter.Id != 0 ? _selectedOwnerFilter.Id : null
            });
        if (result is not { Action: ResultActions.Ok, Issued: { } issued }) return;

        result.Issued = null;
        await ShowSecretAsync(issued);
        await LoadAsync();
    }

    private async Task RotateAsync()
    {
        var token = _selectedRow?.Token;
        if (token == null || ApiTokenListRules.RotateBlock(token, CanManage) != null) return;

        var until = ApiTokenListRules.RotationOverlapEnd(token, DateTime.UtcNow, await RotationOverlapHoursAsync(token))
            .ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        if (!await ConfirmationDialog.ConfirmAsync(StrRotate,
                string.Format(CultureInfo.CurrentCulture, Localizer[ApiTokenText.RotateConfirm], token.Name, until)))
            return;

        IssuedApiToken issued;
        try
        {
            issued = await Tokens.RotateAsync(Mode, token.Id);
        }
        catch (Exception ex)
        {
            Logger.Warning("Rotating API token {TokenId} was refused: {Message}", token.Id, ex.Message);
            Toasts.Error(ExplainError(ex));
            return;
        }

        await ShowSecretAsync(issued);
        await LoadAsync();
    }

    private async Task<int> RotationOverlapHoursAsync(ApiTokenSummary token)
    {
        try
        {
            var delegable = await Tokens.GetDelegableAsync(Mode, IsAllMode ? token.UserId : null);
            // An API before T592 sends 0: the documented default is then the best statement available.
            return delegable.RotationOverlapHours > 0 ? delegable.RotationOverlapHours : ApiTokenPolicy.Default.RotationOverlapHours;
        }
        catch (Exception ex)
        {
            Logger.Warning("Reading the rotation overlap failed: {Message}", ex.Message);
            return ApiTokenPolicy.Default.RotationOverlapHours;
        }
    }

    private async Task RevokeAsync()
    {
        var token = _selectedRow?.Token;
        if (token == null || ApiTokenListRules.RevokeBlock(token, CanManage) != null) return;

        var message = string.Format(CultureInfo.CurrentCulture, Localizer[ApiTokenText.RevokeConfirm], token.Name);
        if (ApiTokenStatePresentation.IsSystemToken(token)) message += "\n\n" + Localizer[ApiTokenText.SystemRevoked];
        if (!await ConfirmationDialog.ConfirmAsync(StrRevoke, message)) return;

        try
        {
            await Tokens.RevokeAsync(Mode, token.Id);
            Toasts.Success(string.Format(CultureInfo.CurrentCulture, Localizer[ApiTokenText.Revoked], token.Name));
        }
        catch (Exception ex)
        {
            Logger.Warning("Revoking API token {TokenId} was refused: {Message}", token.Id, ex.Message);
            Toasts.Error(ExplainError(ex));
            return;
        }

        await LoadAsync();
    }

    /// <summary>Shows the secret once; whatever happens, no reference to it survives here (S77).</summary>
    private async Task ShowSecretAsync(IssuedApiToken issued)
    {
        try
        {
            await Dialogs.ShowDialogAsync<DialogResultBase, ApiTokenSecretDialogParameter>(
                nameof(ApiTokenSecretDialogViewModel), new ApiTokenSecretDialogParameter { Issued = issued });
        }
        finally
        {
            issued.Secret = string.Empty;
        }

        Toasts.Success(string.Format(CultureInfo.CurrentCulture, Localizer[ApiTokenText.Issued], issued.Name));
    }

    #endregion
}
