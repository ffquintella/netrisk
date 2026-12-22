using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using GUIClient.Tools;
using GUIClient.Tools.ApiTokens;
using GUIClient.ViewModels.Dialogs;
using GUIClient.ViewModels.Dialogs.Parameters;
using GUIClient.ViewModels.Dialogs.Results;
using ReactiveUI;
using ReactiveUI.Binding;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace GUIClient.ViewModels.ApiTokens;

/// <summary>
/// The one-time secret dialog (T592, S77 "Secret dialog"). The secret lives only in <see cref="ApiTokenSecretState"/>
/// while the window is open and is dropped when it closes; it is never logged and never put in a toast. Copy clears
/// the clipboard 60 seconds later if it still holds the token (<see cref="SecretClipboardGuard"/>).
/// </summary>
public class ApiTokenSecretDialogViewModel : ParameterizedDialogViewModelBaseAsync<DialogResultBase, ApiTokenSecretDialogParameter>
{
    #region LANGUAGE

    public string StrTitle { get; } = Localizer[ApiTokenText.SecretTitle];
    public string StrWarning { get; } = Localizer[ApiTokenText.SecretWarning];
    public string StrSecretLabel { get; } = Localizer[ApiTokenText.SecretLabel];
    public string StrCopy { get; } = Localizer[ApiTokenText.Copy];
    public string StrStoredAck { get; } = Localizer[ApiTokenText.StoredAck];
    public string StrDone { get; } = Localizer[ApiTokenText.Done];

    #endregion

    private ApiTokenSecretState? _state;
    private bool _asking;

    public ApiTokenSecretDialogViewModel()
    {
        BtCopyClicked = ReactiveCommand.CreateFromTask(CopyAsync);
        BtDoneClicked = ReactiveCommand.Create(Done, this.WhenAnyValue(x => x.IsDoneEnabled));
    }

    #region PROPERTIES

    /// <summary>The token, for the selectable box only. Empty once the dialog has closed.</summary>
    public string Secret => _state?.Secret ?? string.Empty;

    /// <summary>The token's name, for the header.</summary>
    public string TokenName => _state?.Name ?? string.Empty;

    public bool Acknowledged
    {
        get => _state?.Acknowledged ?? false;
        set
        {
            if (_state == null || _state.Acknowledged == value) return;
            _state.Acknowledged = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsDoneEnabled));
        }
    }

    public bool IsDoneEnabled => _state?.CanFinish ?? false;

    /// <summary>Whether closing now must ask first (S77: Esc or the window's close before the box is ticked).</summary>
    public bool NeedsCloseConfirmation => _state?.NeedsCloseConfirmation ?? false;

    private string? _copyStatus;

    /// <summary>"Copied. The clipboard is cleared in 60 seconds." — or why it could not be copied.</summary>
    public string? CopyStatus
    {
        get => _copyStatus;
        private set
        {
            this.RaiseAndSetIfChanged(ref _copyStatus, value);
            this.RaisePropertyChanged(nameof(HasCopyStatus));
        }
    }

    public bool HasCopyStatus => !string.IsNullOrEmpty(_copyStatus);

    #endregion

    #region COMMANDS

    public ReactiveCommand<RxVoid, RxVoid> BtCopyClicked { get; }
    public ReactiveCommand<RxVoid, RxVoid> BtDoneClicked { get; }

    #endregion

    public override Task ActivateAsync(ApiTokenSecretDialogParameter parameter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        _state = new ApiTokenSecretState(parameter.Issued);
        this.RaisePropertyChanged(nameof(Secret));
        this.RaisePropertyChanged(nameof(TokenName));
        this.RaisePropertyChanged(nameof(Acknowledged));
        this.RaisePropertyChanged(nameof(IsDoneEnabled));
        return Task.CompletedTask;
    }

    /// <summary>Esc or the window's close: asks first when the token has not been acknowledged, then closes.</summary>
    public async Task RequestCloseAsync()
    {
        if (_asking) return;
        if (NeedsCloseConfirmation)
        {
            _asking = true;
            try
            {
                if (!await ConfirmationDialog.ConfirmAsync(StrTitle, Localizer[ApiTokenText.CloseWithoutAck])) return;
            }
            finally
            {
                _asking = false;
            }
        }

        Finish(ResultActions.Cancel);
    }

    /// <summary>Drops the secret. The window calls it once it has closed, however it closed.</summary>
    public void Release()
    {
        _state?.Release();
        this.RaisePropertyChanged(nameof(Secret));
        this.RaisePropertyChanged(nameof(IsDoneEnabled));
    }

    private void Done()
    {
        if (_state is not { CanFinish: true }) return;
        Finish(ResultActions.Ok);
    }

    private void Finish(ResultActions action)
    {
        Release();
        Close(new DialogResultBase { Action = action });
    }

    private async Task CopyAsync()
    {
        var secret = _state?.Secret;
        if (string.IsNullOrEmpty(secret)) return;

        bool copied;
        try
        {
            copied = await ClipboardAccessor.SetTextAsync(secret);
        }
        catch (Exception ex)
        {
            // The exception names the clipboard, never the text; the text is not logged.
            Logger.Warning("Copying the API token to the clipboard failed: {Error}", ex.GetType().Name);
            copied = false;
        }

        if (!copied)
        {
            CopyStatus = Localizer[ApiTokenText.CopyFailed];
            return;
        }

        var guard = new SecretClipboardGuard();
        guard.Remember(secret);
        CopyStatus = Localizer[ApiTokenText.Copied];
        _ = ClearLaterAsync(guard);
    }

    // Outlives the dialog on purpose: the guard holds a keyed fingerprint, not the secret.
    private async Task ClearLaterAsync(SecretClipboardGuard guard)
    {
        try
        {
            await Task.Delay(SecretClipboardGuard.ClearAfter);
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (guard.StillHolds(await ClipboardAccessor.GetTextAsync())) await ClipboardAccessor.ClearAsync();
            });
        }
        catch (Exception ex)
        {
            Logger.Warning("Clearing the clipboard after an API token copy failed: {Error}", ex.GetType().Name);
        }
        finally
        {
            guard.Forget();
        }
    }
}
