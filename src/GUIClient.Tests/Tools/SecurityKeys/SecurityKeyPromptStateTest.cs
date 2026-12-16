using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using GUIClient.Tools.SecurityKeys;
using GUIClient.Tools.SecurityKeys.Ctap;
using JetBrains.Annotations;
using Xunit;
using Yubico.YubiKey.Fido2;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// T446: the in-app dialog's state. The ceremony thread asks for a PIN, a touch or a key swap and waits; the dialog
/// answers, or cancels from any state. The PIN is handed over once and the box is cleared.
/// </summary>
[TestSubject(typeof(SecurityKeyPromptState))]
public class SecurityKeyPromptStateTest
{
    private readonly SecurityKeyPromptState _state = new();

    [Fact]
    public async Task ASubmittedPinIsHandedOverOnceAndTheBoxIsCleared()
    {
        var waiting = _state.RequestPinAsync(new SecurityKeyPinRequest(8, false), CancellationToken.None);
        Assert.True(_state.IsPinRequested);
        Assert.Equal("SecurityKeyEnterPinMSG", _state.MessageKey);

        _state.Pin = "123456";
        _state.SubmitPin();

        Assert.Equal("123456", await waiting);
        Assert.Null(_state.Pin);
        Assert.False(_state.IsPinRequested);
    }

    [Fact]
    public void AnEmptyPinIsNotSubmitted()
    {
        var waiting = _state.RequestPinAsync(new SecurityKeyPinRequest(null, false), CancellationToken.None);

        _state.SubmitPin();

        Assert.False(waiting.IsCompleted);
        Assert.True(_state.IsPinRequested);
    }

    [Theory]
    [InlineData(5, "SecurityKeyWrongPinMSG")]
    [InlineData(null, "SecurityKeyPinInvalidMSG")]
    public void AWrongPinSaysSoWithTheRetriesWhenTheKeyReportsThem(int? retries, string key)
    {
        _ = _state.RequestPinAsync(new SecurityKeyPinRequest(retries, true), CancellationToken.None);

        Assert.Equal(key, _state.MessageKey);
        Assert.Equal(retries, _state.PinRetriesRemaining);
    }

    [Fact]
    public async Task CancelAnswersAWaitingPinWithNothingAndCancelsTheCeremony()
    {
        var waiting = _state.RequestPinAsync(new SecurityKeyPinRequest(8, false), CancellationToken.None);
        _state.Pin = "1234";

        _state.Cancel();

        Assert.Null(await waiting);
        Assert.Null(_state.Pin);
        Assert.True(_state.CancellationToken.IsCancellationRequested);
        Assert.Null(await _state.RequestPinAsync(new SecurityKeyPinRequest(8, false), CancellationToken.None));
    }

    [Fact]
    public async Task TheCeremonysOwnCancellationAnswersAWaitingPin()
    {
        using var cancel = new CancellationTokenSource();
        var waiting = _state.RequestPinAsync(new SecurityKeyPinRequest(8, false), cancel.Token);

        await cancel.CancelAsync();

        Assert.Null(await waiting);
    }

    [Fact]
    public async Task TheSwapWaitsForContinueAndCancelSaysNo()
    {
        var swap = _state.ConfirmKeySwapAsync(CancellationToken.None);
        Assert.Equal("SecurityKeySwapMSG", _state.MessageKey);
        _state.ContinueAfterSwap();
        Assert.True(await swap);
        Assert.False(_state.IsKeySwapRequested);

        var declined = _state.ConfirmKeySwapAsync(CancellationToken.None);
        _state.Cancel();
        Assert.False(await declined);
    }

    [Fact]
    public void TheMessageFollowsTheTouchAndTheStage()
    {
        _state.StageChanged(SecurityKeyCeremonyStage.Confirm);
        Assert.Equal("SecurityKeyConfirmStageMSG", _state.MessageKey);

        _state.TouchRequested();
        Assert.Equal("SecurityKeyTouchMSG", _state.MessageKey);

        _state.TouchCompleted();
        Assert.Equal("SecurityKeyConfirmStageMSG", _state.MessageKey);
    }
}

/// <summary>T446: every sentence the native ceremony can show exists in all three resource files.</summary>
[TestSubject(typeof(SecurityKeyMessages))]
public class SecurityKeyMessagesTest
{
    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void EveryKeyResolvesIn(string file)
    {
        var declared = XDocument.Load(ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(System.StringComparer.Ordinal);

        var missing = SecurityKeyMessages.AllKeys().Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
    }

    /// <summary>This file is one folder deeper than the shared helper assumes.</summary>
    private static string ResourcePath(string file, [System.Runtime.CompilerServices.CallerFilePath] string thisFile = "") =>
        System.IO.Path.Combine(new System.IO.FileInfo(thisFile).Directory!.Parent!.Parent!.Parent!.FullName, "GUIClient",
            "Resources", file);

    [Fact]
    public void EveryKeyFailureHasItsOwnSentenceExceptCancel()
    {
        var failures = System.Enum.GetValues<SecurityKeyFailure>().Where(f => f != SecurityKeyFailure.Cancelled).ToList();

        Assert.Equal(failures.Count, failures.Select(SecurityKeyMessages.ForKeyFailure).Distinct().Count());
    }

    [Fact]
    public void SuccessAndCancelSayNothing()
    {
        Assert.Null(SecurityKeyMessages.ForResult(NativeCeremonyResult.Of(NativeCeremonyOutcome.Succeeded)));
        Assert.Null(SecurityKeyMessages.ForResult(NativeCeremonyResult.Key(SecurityKeyFailure.Cancelled)));
    }

    [Fact]
    public void ASecondFactorKeepsItsOwnSentenceButAKeyFailureStillNamesTheCause()
    {
        Assert.Equal("SAMLSecondFactorFailedMSG",
            SecurityKeyMessages.ForResult(NativeCeremonyResult.Of(NativeCeremonyOutcome.Refused), secondFactor: true));
        Assert.Equal("SecurityKeyElevationRequiredMSG", SecurityKeyMessages.ForResult(
            NativeCeremonyResult.Key(SecurityKeyFailure.ElevationRequired), secondFactor: true));
    }
}

/// <summary>T446: what the Yubico SDK's exceptions mean to the user. The rest of the adapter needs a physical key.</summary>
[TestSubject(typeof(YubicoSecurityKeyAuthenticator))]
public class YubicoSecurityKeyAuthenticatorTest
{
    [Theory]
    [InlineData(CtapStatus.PinInvalid, SecurityKeyFailure.PinInvalid)]
    [InlineData(CtapStatus.PinAuthInvalid, SecurityKeyFailure.PinInvalid)]
    [InlineData(CtapStatus.PinBlocked, SecurityKeyFailure.PinBlocked)]
    [InlineData(CtapStatus.PowerCycleRequired, SecurityKeyFailure.PinAuthBlocked)]
    [InlineData(CtapStatus.PinNotSet, SecurityKeyFailure.PinNotSet)]
    [InlineData(CtapStatus.NoCredentials, SecurityKeyFailure.NoCredentials)]
    [InlineData(CtapStatus.CredentialExcluded, SecurityKeyFailure.AlreadyRegistered)]
    [InlineData(CtapStatus.UserActionTimeout, SecurityKeyFailure.Timeout)]
    [InlineData(CtapStatus.KeepAliveCancel, SecurityKeyFailure.Cancelled)]
    [InlineData(CtapStatus.UnsupportedAlgorithm, SecurityKeyFailure.Unsupported)]
    [InlineData(CtapStatus.ErrOther, SecurityKeyFailure.DeviceError)]
    public void ACtapStatusMapsToItsFailure(CtapStatus status, SecurityKeyFailure failure) =>
        Assert.Equal(failure, YubicoSecurityKeyAuthenticator.Classify(new Fido2Exception(status)));

    [Fact]
    public void TheSdksOwnExceptionsMapToTheirFailures()
    {
        Assert.Equal(SecurityKeyFailure.Cancelled,
            YubicoSecurityKeyAuthenticator.Classify(new System.OperationCanceledException()));
        Assert.Equal(SecurityKeyFailure.Timeout, YubicoSecurityKeyAuthenticator.Classify(new System.TimeoutException()));
        Assert.Equal(SecurityKeyFailure.PinInvalid,
            YubicoSecurityKeyAuthenticator.Classify(new System.Security.SecurityException()));
        Assert.Equal(SecurityKeyFailure.Unsupported,
            YubicoSecurityKeyAuthenticator.Classify(new System.NotSupportedException()));
        Assert.Equal(SecurityKeyFailure.NoKey,
            YubicoSecurityKeyAuthenticator.Classify(new SecurityKeyException(SecurityKeyFailure.NoKey)));
        Assert.Equal(SecurityKeyFailure.DeviceError,
            YubicoSecurityKeyAuthenticator.Classify(new System.InvalidOperationException()));
    }
}
