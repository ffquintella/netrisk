using System;
using System.Threading;
using System.Threading.Tasks;
using ReactiveUI;

namespace GUIClient.Tools.SecurityKeys;

/// <summary>
/// The security-key dialog's state (T446), Avalonia-free so <c>GUIClient.Tests</c> drives it: the ceremony thread asks for
/// a PIN, a touch or a key swap through <see cref="ISecurityKeyPrompts"/>, and the dialog answers through
/// <see cref="SubmitPin"/>, <see cref="ContinueAfterSwap"/> and <see cref="Cancel"/>. The PIN is handed over once and
/// cleared; it is never logged or kept here after the ceremony takes it.
/// </summary>
public sealed class SecurityKeyPromptState : ReactiveObject, ISecurityKeyPrompts, IDisposable
{
    private readonly Action<Action> _onUi;
    private readonly CancellationTokenSource _cancel = new();
    private TaskCompletionSource<string?>? _pin;
    private TaskCompletionSource<bool>? _swap;
    private SecurityKeyCeremonyStage _stage;
    private bool _isPinRequested, _isPinRetry, _isTouchRequested, _isKeySwapRequested;
    private int? _pinRetriesRemaining;
    private string? _pinText;

    /// <param name="onUi">Runs a state change on the UI thread; the view model passes the dispatcher. Inline by default.</param>
    public SecurityKeyPromptState(Action<Action>? onUi = null) => _onUi = onUi ?? (action => action());

    /// <summary>Cancelled by <see cref="Cancel"/>: the ceremony stops at its next await, the key's wait included.</summary>
    public CancellationToken CancellationToken => _cancel.Token;

    public SecurityKeyCeremonyStage Stage
    {
        get => _stage;
        private set => Set(ref _stage, value);
    }

    public bool IsPinRequested
    {
        get => _isPinRequested;
        private set => Set(ref _isPinRequested, value);
    }

    public bool IsPinRetry
    {
        get => _isPinRetry;
        private set => Set(ref _isPinRetry, value);
    }

    public int? PinRetriesRemaining
    {
        get => _pinRetriesRemaining;
        private set => Set(ref _pinRetriesRemaining, value);
    }

    public bool IsTouchRequested
    {
        get => _isTouchRequested;
        private set => Set(ref _isTouchRequested, value);
    }

    public bool IsKeySwapRequested
    {
        get => _isKeySwapRequested;
        private set => Set(ref _isKeySwapRequested, value);
    }

    /// <summary>What the PIN box holds while the user types. Cleared the moment it is submitted or cancelled.</summary>
    public string? Pin
    {
        get => _pinText;
        set => this.RaiseAndSetIfChanged(ref _pinText, value);
    }

    /// <summary>The resource key of what the dialog says now: the swap, the PIN, the touch, else the stage.</summary>
    public string MessageKey =>
        IsKeySwapRequested ? "SecurityKeySwapMSG"
        : IsPinRequested && IsPinRetry ? PinRetriesRemaining == null ? "SecurityKeyPinInvalidMSG" : "SecurityKeyWrongPinMSG"
        : IsPinRequested ? "SecurityKeyEnterPinMSG"
        : IsTouchRequested ? "SecurityKeyTouchMSG"
        : SecurityKeyMessages.ForStage(Stage);

    /// <summary>The dialog's submit: hands the typed PIN to the waiting ceremony and clears the box. Empty is ignored.</summary>
    public void SubmitPin()
    {
        var pin = Pin;
        if (string.IsNullOrEmpty(pin) || _pin == null) return;

        Pin = null;
        var waiting = _pin;
        _pin = null;
        IsPinRequested = false;
        waiting.TrySetResult(pin);
    }

    public void ContinueAfterSwap()
    {
        var waiting = _swap;
        _swap = null;
        IsKeySwapRequested = false;
        waiting?.TrySetResult(true);
    }

    /// <summary>Stops the ceremony from any state: a PIN or swap wait answers "cancel", a key wait is signalled.</summary>
    public void Cancel()
    {
        Pin = null;
        _cancel.Cancel();
        _pin?.TrySetResult(null);
        _swap?.TrySetResult(false);
    }

    // --- ISecurityKeyPrompts: the ceremony's thread ------------------------------------------------------------------

    public void StageChanged(SecurityKeyCeremonyStage stage) => _onUi(() => Stage = stage);

    public Task<string?> RequestPinAsync(SecurityKeyPinRequest request, CancellationToken cancellationToken)
    {
        if (_cancel.IsCancellationRequested || cancellationToken.IsCancellationRequested)
            return Task.FromResult<string?>(null);

        var waiting = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => waiting.TrySetResult(null));
        _cancel.Token.Register(() => waiting.TrySetResult(null));

        _onUi(() =>
        {
            _pin = waiting;
            IsTouchRequested = false;
            PinRetriesRemaining = request.RetriesRemaining;
            IsPinRetry = request.IsRetry;
            IsPinRequested = true;
        });
        return waiting.Task;
    }

    public void TouchRequested() => _onUi(() => IsTouchRequested = true);

    public void TouchCompleted() => _onUi(() => IsTouchRequested = false);

    public Task<bool> ConfirmKeySwapAsync(CancellationToken cancellationToken)
    {
        if (_cancel.IsCancellationRequested || cancellationToken.IsCancellationRequested) return Task.FromResult(false);

        var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => waiting.TrySetResult(false));
        _cancel.Token.Register(() => waiting.TrySetResult(false));

        _onUi(() =>
        {
            _swap = waiting;
            IsKeySwapRequested = true;
        });
        return waiting.Task;
    }

    public void Dispose() => _cancel.Dispose();

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        this.RaiseAndSetIfChanged(ref field, value, name);
        this.RaisePropertyChanged(nameof(MessageKey));
    }
}
