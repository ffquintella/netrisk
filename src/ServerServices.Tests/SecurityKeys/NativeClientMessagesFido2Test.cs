using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DAL.Enums;
using Fido2NetLib.Objects;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using ServerServices.Auth;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// T446, end to end without USB: the desktop's own message code (<see cref="WebAuthnMessages"/>,
/// <see cref="NativeClientOrigin"/>, compiled in from GUIClient) answers the native routes' real options, and Fido2NetLib
/// verifies the result. A raw software key stands in for CTAP2: it signs what it is handed, as a YubiKey would, but
/// nothing here touches a physical key or the Yubico SDK.
/// </summary>
[TestSubject(typeof(WebAuthnMessages))]
public class NativeClientMessagesFido2Test : SecurityKeyTestBase
{
    private const string Desktop = "desktop-1";
    private const string ServerUrl = "https://localhost/";
    private static readonly RequesterSession Session = new("jti-pat-1", new DateTime(2026, 12, 3, 13, 0, 0));

    /// <summary>What the CTAP2 layer hands back, made in software: raw authenticator data and a raw signature.</summary>
    private sealed class RawKey : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _credentialId = RandomNumberGenerator.GetBytes(16);
        private uint _counter;

        public SecurityKeyAttestation MakeCredential(string relyingPartyId)
        {
            var attested = new AttestedCredentialData(Guid.Empty, _credentialId,
                new CredentialPublicKey(_key, COSE.Algorithm.ES256));
            var authData = new AuthenticatorData(SHA256.HashData(Encoding.UTF8.GetBytes(relyingPartyId)),
                AuthenticatorFlags.UP | AuthenticatorFlags.UV | AuthenticatorFlags.AT, ++_counter, attested, null);
            return new SecurityKeyAttestation(_credentialId, "none", authData.ToByteArray(), [0xA0]);
        }

        public SecurityKeyAssertion GetAssertion(string relyingPartyId, byte[] clientDataHash, int userId)
        {
            var authData = new AuthenticatorData(SHA256.HashData(Encoding.UTF8.GetBytes(relyingPartyId)),
                AuthenticatorFlags.UP | AuthenticatorFlags.UV, ++_counter, null, null).ToByteArray();
            var signature = _key.SignData([.. authData, .. clientDataHash], HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
            return new SecurityKeyAssertion(_credentialId, authData, signature, Encoding.UTF8.GetBytes(userId.ToString()));
        }

        public void Dispose() => _key.Dispose();
    }

    /// <summary>What <c>NativeSecurityKeySignIn.AnswerAssertionAsync</c> does with the options, minus the device.</summary>
    private static string Answer(RawKey key, string optionsJson, int userId, string serverUrl = ServerUrl)
    {
        var options = WebAuthnMessages.ParseAssertionOptions(optionsJson);
        Assert.True(NativeClientOrigin.IsRelyingPartyIdAllowed(options.RelyingPartyId, serverUrl));
        var clientData = NativeClientOrigin.ClientData("webauthn.get", options.Challenge, NativeClientOrigin.For(serverUrl)!);
        return WebAuthnMessages.AssertionJson(
            key.GetAssertion(options.RelyingPartyId!, NativeClientOrigin.Hash(clientData), userId), clientData);
    }

    private async Task<RawKey> EnrolNativelyAsync()
    {
        var key = new RawKey();
        var (ticket, _) = await Tickets().IssueAsync(Self(Pat, session: Session),
            new EnrolmentTicketRequest { CurrentPassword = Password, Native = true }, Address);
        var presenter = new TicketPresenter(Pat, Session.Jti);

        var register = await Tickets().AdvanceNativeAsync(ticket, null, "desk key", presenter, Address);
        Assert.Equal(EnrolmentTicketStage.Register, register.Stage);

        var creation = WebAuthnMessages.ParseCreationOptions(register.OptionsJson!);
        Assert.True(NativeClientOrigin.IsRelyingPartyIdAllowed(creation.RelyingPartyId, ServerUrl));
        var clientData = NativeClientOrigin.ClientData("webauthn.create", creation.Challenge,
            NativeClientOrigin.For(ServerUrl)!);
        var confirm = await Tickets().AdvanceNativeAsync(ticket,
            WebAuthnMessages.AttestationJson(key.MakeCredential(creation.RelyingPartyId), clientData), "desk key",
            presenter, Address);
        Assert.Equal(EnrolmentTicketStage.Confirm, confirm.Stage);

        var done = await Tickets().AdvanceNativeAsync(ticket, Answer(key, confirm.OptionsJson!, Pat), null, presenter,
            Address);
        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        return key;
    }

    [Fact]
    public async Task TheDesktopsRegistrationAndConfirmationPassFido2AndSwitchTheAccount()
    {
        using var key = await EnrolNativelyAsync();

        var stored = Assert.Single(Keys(Pat));
        Assert.NotNull(stored.ConfirmedAt);
        Assert.Equal("desk key", stored.Name);
        Assert.Equal(SignInMethod.SecurityKey, Stored(Pat).SignInMethod);
    }

    [Fact]
    public async Task TheDesktopsSignInPassesFido2()
    {
        using var key = await EnrolNativelyAsync();
        var verifier = KeySignInPkce.CreateVerifier();
        var started = await SignIn().StartNativeAsync(KeySignInPkce.ChallengeFor(verifier), null, Desktop, Address);

        var grant = await SignIn().AssertNativeAsync(started!.RequestId, Answer(key, started.OptionsJson, Pat), verifier,
            Desktop, Address);

        Assert.Equal(Pat, grant!.User.Value);
        Assert.Contains(EventsOf(Pat), e => e.EventType == SecurityKeyEventType.SignInSucceeded);
    }

    /// <summary>
    /// [R] The desktop writes the origin of the address it connects to. When an operator has not listed that address in
    /// <c>authentication:webauthn:origins</c>, the server refuses the assertion (the operator guide says to list it).
    /// </summary>
    [Fact]
    public async Task AnOriginTheServerDoesNotListIsRefused()
    {
        using var key = await EnrolNativelyAsync();
        ClearEvents();
        var verifier = KeySignInPkce.CreateVerifier();
        var started = await SignIn().StartNativeAsync(KeySignInPkce.ChallengeFor(verifier), null, Desktop, Address);

        Assert.Null(await SignIn().AssertNativeAsync(started!.RequestId,
            Answer(key, started.OptionsJson, Pat, "https://localhost:5443/"), verifier, Desktop, Address));

        Assert.Contains("VerificationFailed", EventsOf(Pat).Single().Detail);
    }
}
