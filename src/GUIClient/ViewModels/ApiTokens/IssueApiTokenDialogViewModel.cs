using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ClientServices.Interfaces;
using GUIClient.Interfaces;
using GUIClient.Tools.ApiTokens;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using Model.Exceptions;
using Model.Findings;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.ApiTokens;

/// <summary>
/// The issue dialog (T592, S77 "Issue dialog"): an editor whose three sections — token, access, and what it will be
/// able to do — resolve live from <see cref="ApiTokenIssueForm"/>. Issue is enabled only when the form is valid, the
/// handler re-checks, and a server refusal keeps the dialog open with the input intact and shows the server's sentence.
/// </summary>
public class IssueApiTokenDialogViewModel
    : ParameterizedDialogViewModelBaseAsync<IssueApiTokenDialogResult, IssueApiTokenDialogParameter>, ISaveableDialog
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer[ApiTokenText.IssueTitle];
    public string StrSectionToken { get; } = Localizer[ApiTokenText.SectionToken];
    public string StrSectionAccess { get; } = Localizer[ApiTokenText.SectionAccess];
    public string StrName { get; } = Localizer[ApiTokenText.Name];
    public string StrExpiresAt { get; } = Localizer[ApiTokenText.ExpiresAt];
    public string StrActsAs { get; } = Localizer[ApiTokenText.ActsAs];
    public string StrScopes { get; } = Localizer[ApiTokenText.Scopes];
    public string StrPermissions { get; } = Localizer[ApiTokenText.Permissions];
    public string StrGlobalScope { get; } = Localizer[ApiTokenText.GlobalScope];
    public string StrBinding { get; } = Localizer[ApiTokenText.Binding];
    public string StrNoBinding { get; } = Localizer[ApiTokenText.NoBinding];
    public string StrPreviewTitle { get; } = Localizer[ApiTokenText.PreviewTitle];
    public string StrIssue { get; } = Localizer[ApiTokenText.IssueToken];

    #endregion

    private IApiTokenService Tokens { get; } = GetService<IApiTokenService>();

    private IReadOnlyList<ApiTokenScopeDefinition> _catalog = [];
    private int _delegableRequest;

    public IssueApiTokenDialogViewModel()
    {
        _form = NewForm(ApiTokenListMode.Own, null);

        var canIssue = this.WhenAnyValue(x => x.Form.IsValid, x => x.IsBusy, (valid, busy) => valid && !busy);
        BtIssueClicked = ReactiveCommand.CreateFromTask(IssueAsync, canIssue);
        BtCancelClicked = ReactiveCommand.Create(() => Close(new IssueApiTokenDialogResult { Action = ResultActions.Cancel }));
    }

    #region PROPERTIES

    public ApiTokenListMode Mode { get; private set; } = ApiTokenListMode.Own;

    public bool IsAllMode => Mode == ApiTokenListMode.All;

    private ApiTokenIssueForm _form;

    public ApiTokenIssueForm Form
    {
        get => _form;
        private set => this.RaiseAndSetIfChanged(ref _form, value);
    }

    /// <summary>Own mode: the signed-in user, shown as "Acts as".</summary>
    public string OwnerName { get; private set; } = string.Empty;

    public ObservableCollection<ApiTokenOwnerChoice> Owners { get; } = new();

    public ObservableCollection<ApiTokenEntityChoice> Entities { get; } = new();

    private ApiTokenOwnerChoice? _selectedOwner;

    /// <summary>All mode: who the token acts as. Changing it reloads what may be delegated.</summary>
    public ApiTokenOwnerChoice? SelectedOwner
    {
        get => _selectedOwner;
        set
        {
            if (Equals(_selectedOwner, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedOwner, value);
            Form.SelectedOwner = value;
            _ = LoadDelegableAsync(value?.Id);
        }
    }

    /// <summary>The expiry as the date picker binds it; the form works in local dates.</summary>
    public DateTimeOffset? ExpiryDate
    {
        get => Form.ExpiryDate is { } date ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Unspecified)) : null;
        set
        {
            Form.ExpiryDate = value?.Date;
            this.RaisePropertyChanged();
        }
    }

    private string? _refusal;

    /// <summary>The server's sentence when it refused, or why the dialog could not load.</summary>
    public string? Refusal
    {
        get => _refusal;
        private set
        {
            this.RaiseAndSetIfChanged(ref _refusal, value);
            this.RaisePropertyChanged(nameof(HasRefusal));
        }
    }

    public bool HasRefusal => !string.IsNullOrWhiteSpace(_refusal);

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtIssueClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtCancelClicked { get; }

    /// <summary>Ctrl/Cmd+S issues, as Save does elsewhere (<see cref="ISaveableDialog"/>).</summary>
    public ICommand? SaveCommand => BtIssueClicked;

    #endregion

    public override async Task ActivateAsync(IssueApiTokenDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        Mode = parameter.Mode;
        OwnerName = parameter.OwnerName ??
                    (Mode == ApiTokenListMode.Own ? AuthenticationService.AuthenticatedUserInfo?.UserName : null) ??
                    string.Empty;
        Form = NewForm(Mode, OwnerName);
        this.RaisePropertyChanged(nameof(IsAllMode));
        this.RaisePropertyChanged(nameof(OwnerName));
        this.RaisePropertyChanged(nameof(ExpiryDate));

        await WithBusyAsync(async () =>
        {
            try
            {
                _catalog = await Tokens.GetScopeCatalogAsync(Mode);
                Form.Load(_catalog, Mode == ApiTokenListMode.Own
                    ? await Tokens.GetDelegableAsync(ApiTokenListMode.Own)
                    : new ApiTokenDelegable());
                this.RaisePropertyChanged(nameof(ExpiryDate));
                await LoadEntitiesAsync();
                if (Mode == ApiTokenListMode.All) await LoadOwnersAsync(parameter.OwnerId);
            }
            catch (Exception ex)
            {
                Logger.Warning("The API token issue dialog could not load: {Message}", ex.Message);
                Refusal = Explain(ex);
            }
        });
    }

    #region METHODS

    private ApiTokenIssueForm NewForm(ApiTokenListMode mode, string? ownerName)
    {
        var form = new ApiTokenIssueForm(mode, key => Localizer[key].Value, () => DateTime.Today) { OwnerName = ownerName };
        form.WhenAnyValue(f => f.ExpiryDate).Subscribe(_ => this.RaisePropertyChanged(nameof(ExpiryDate)));
        return form;
    }

    private async Task LoadEntitiesAsync()
    {
        // The issuer's view of the entities; the server checks that the owner reaches the one chosen (S77 D3).
        var entities = await GetService<IEntitiesService>().GetAllAsync(null, true);
        Entities.Clear();
        foreach (var entity in entities
                     .Select(e => new ApiTokenEntityChoice(e.Id,
                         e.EntitiesProperties.FirstOrDefault(p => p.Type == "name")?.Value ?? "#" + e.Id))
                     .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            Entities.Add(entity);
    }

    private async Task LoadOwnersAsync(int? preselect)
    {
        var users = await GetService<IUsersService>().GetAllAsync();
        Owners.Clear();
        foreach (var user in users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase))
            Owners.Add(new ApiTokenOwnerChoice(user.Id,
                string.IsNullOrWhiteSpace(user.Username) ? user.Name : $"{user.Name} ({user.Username})"));
        if (preselect is { } id) SelectedOwner = Owners.FirstOrDefault(o => o.Id == id);
    }

    private async Task LoadDelegableAsync(int? ownerId)
    {
        var request = Interlocked.Increment(ref _delegableRequest);
        try
        {
            var delegable = ownerId is { } id
                ? await Tokens.GetDelegableAsync(ApiTokenListMode.All, id)
                : new ApiTokenDelegable();
            if (request != _delegableRequest) return;

            Form.Load(_catalog, delegable);
            Refusal = null;
        }
        catch (Exception ex)
        {
            if (request != _delegableRequest) return;
            Logger.Warning("Reading what may be delegated to user {OwnerId} failed: {Message}", ownerId, ex.Message);
            Form.Load(_catalog, new ApiTokenDelegable());
            Refusal = Explain(ex);
        }
    }

    private async Task IssueAsync()
    {
        Refusal = null;

        ApiTokenIssueRequest request;
        try
        {
            request = Form.BuildRequest(DateTime.Now);
        }
        catch (InvalidOperationException)
        {
            Refusal = Form.ProblemsText;
            return;
        }

        IssuedApiToken? issued = null;
        try
        {
            await WithBusyAsync(async () => issued = await Tokens.IssueAsync(Mode, request));
        }
        catch (Exception ex)
        {
            // The input stays as typed; the server's sentence says what to change.
            Logger.Warning("Issuing an API token was refused: {Message}", ex.Message);
            Refusal = Explain(ex);
            return;
        }

        Close(new IssueApiTokenDialogResult { Action = ResultActions.Ok, Issued = issued });
    }

    private static string Explain(Exception ex) =>
        ex is DataNotFoundException ? Localizer["ItemNotFoundMSG"] : ex.Message;

    #endregion
}
