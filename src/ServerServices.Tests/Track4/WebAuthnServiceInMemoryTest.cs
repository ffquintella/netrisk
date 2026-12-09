using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Security;
using ServerServices.Tests.SecurityKeys;
using Xunit;

namespace ServerServices.Tests.Track4;

/// <summary>
/// The WebAuthn ceremonies as S60 reshaped them (T432, T434): registration requires user verification, a resident key
/// and a roaming authenticator, and stores a pending key; an assertion is usernameless for sign-in and purpose-bound
/// otherwise. Run end to end through fido2-net-lib with a software authenticator, which proves the server's side of
/// the protocol only: no real key or browser is involved.
/// </summary>
[TestSubject(typeof(WebAuthnService))]
public class WebAuthnServiceInMemoryTest : SecurityKeyTestBase
{
    private static SecurityKeyActor Actor(int id, string login) => new(id, login);

    private async Task<(SoftwareAuthenticator Key, WebAuthnRegistrationResult Result)> RegisterAsync(int userId,
        bool userVerified = true, bool backupEligible = false, int? by = null)
    {
        var service = WebAuthn();
        var key = new SoftwareAuthenticator();
        var options = await service.BeginRegistrationAsync(userId, Actor(by ?? userId, by == null ? "self" : "admin"));
        var result = await service.CompleteRegistrationAsync(options.CeremonyId,
            key.Register(options.OptionsJson, userVerified, backupEligible), Address);
        return (key, result);
    }

    // --- registration options ----------------------------------------------------------------------------------------

    [Fact]
    public async Task RegistrationRequiresUserVerificationAResidentKeyAndARoamingAuthenticator()
    {
        var options = await WebAuthn().BeginRegistrationAsync(Pat, Actor(Pat, "pat"));

        using var document = JsonDocument.Parse(options.OptionsJson);
        var selection = document.RootElement.GetProperty("authenticatorSelection");
        Assert.Equal("required", selection.GetProperty("userVerification").GetString());
        Assert.Equal("required", selection.GetProperty("residentKey").GetString());
        Assert.True(selection.GetProperty("requireResidentKey").GetBoolean());
        Assert.Equal("cross-platform", selection.GetProperty("authenticatorAttachment").GetString());
        Assert.False(string.IsNullOrEmpty(document.RootElement.GetProperty("challenge").GetString()));
    }

    [Fact]
    public async Task OnlyConfirmedKeysAreExcludedFromANewRegistration()
    {
        var (_, confirmedRow) = await EnrolAsync(Pat);
        var (_, pending) = await RegisterAsync(Pat);
        Assert.True(pending.Success);

        var options = await WebAuthn().BeginRegistrationAsync(Pat, Actor(Pat, "pat"));

        using var document = JsonDocument.Parse(options.OptionsJson);
        var excluded = document.RootElement.GetProperty("excludeCredentials").EnumerateArray()
            .Select(e => e.GetProperty("id").GetString()).ToList();
        var confirmed = Keys(Pat).Single(k => k.Id == confirmedRow);
        Assert.Equal([confirmed.CredentialId], excluded);
    }

    [Fact]
    public async Task AnUnknownAccountCannotRegisterAndAFederatedOneCan()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => WebAuthn().BeginRegistrationAsync(404, Actor(1, "x")));

        // T495: a federated account's key is its second factor; who may register it is the enrolment ticket's proof table
        // (SamlSecondFactorTest), and the key path never signs it in alone (SignInGate).
        var federated = await WebAuthn().BeginRegistrationAsync(Sam, Actor(2, "ada"));
        Assert.False(string.IsNullOrEmpty(federated.OptionsJson));
    }

    // --- registration completion -------------------------------------------------------------------------------------

    [Fact]
    public async Task ACompletedRegistrationIsPendingAndRecordsWhoRegisteredIt()
    {
        var (_, result) = await RegisterAsync(Pat);

        Assert.True(result.Success, result.Error);
        var row = Assert.Single(Keys(Pat));
        Assert.Null(row.ConfirmedAt);
        Assert.Equal(Pat, row.RegisteredById);
        Assert.Equal("usb", row.Transports);
        Assert.False(row.IsBackupEligible);
        Assert.True(result.Credential!.IsPending);

        var registered = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.KeyRegistered, registered.EventType);
        Assert.Equal(row.Id, registered.CredentialId);
        Assert.Equal(Address, registered.ClientAddress);
    }

    [Fact]
    public async Task ARegistrationByAnAdministratorIsRecordedAsOnBehalf()
    {
        var (_, result) = await RegisterAsync(Pat, by: Ada);

        Assert.True(result.Success, result.Error);
        Assert.Equal(Ada, Assert.Single(Keys(Pat)).RegisteredById);
        var registered = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.KeyRegisteredOnBehalf, registered.EventType);
        Assert.Equal(Ada, registered.ActorUserId);
    }

    [Fact]
    public async Task AKeyThatDidNotVerifyItsUserIsRefused()
    {
        var (_, result) = await RegisterAsync(Pat, userVerified: false);

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyRegistrationFailure.UserNotVerified, result.Failure);
        Assert.Empty(Keys(Pat));
        Assert.Empty(EventsOf(Pat));
    }

    [Fact]
    public async Task ABackupEligibleCredentialIsRefusedWhileDeviceBoundOnlyIsOn()
    {
        // The default: deviceBoundOnly is true unless configured otherwise.
        var (_, result) = await RegisterAsync(Pat, backupEligible: true);

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyRegistrationFailure.BackupEligible, result.Failure);
        Assert.Empty(Keys(Pat));
    }

    [Fact]
    public async Task ABackupEligibleCredentialIsAcceptedWhenDeviceBoundOnlyIsOff()
    {
        Settings[SecurityKeyPolicy.DeviceBoundOnlyKey] = "false";

        var (_, result) = await RegisterAsync(Pat, backupEligible: true);

        Assert.True(result.Success, result.Error);
        Assert.True(Assert.Single(Keys(Pat)).IsBackupEligible);
    }

    [Fact]
    public async Task ARegistrationFromAnotherOriginIsRefused()
    {
        var service = WebAuthn();
        using var key = new SoftwareAuthenticator();
        var options = await service.BeginRegistrationAsync(Pat, Actor(Pat, "pat"));

        var result = await service.CompleteRegistrationAsync(options.CeremonyId,
            key.Register(options.OptionsJson, origin: "https://evil.example"));

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyRegistrationFailure.VerificationFailed, result.Failure);
        Assert.Empty(Keys(Pat));
    }

    [Fact]
    public async Task ARegistrationCeremonyIsSingleUse()
    {
        var service = WebAuthn();
        using var key = new SoftwareAuthenticator();
        var options = await service.BeginRegistrationAsync(Pat, Actor(Pat, "pat"));
        var response = key.Register(options.OptionsJson);

        Assert.True((await service.CompleteRegistrationAsync(options.CeremonyId, response)).Success);
        var replay = await service.CompleteRegistrationAsync(options.CeremonyId, response);

        Assert.False(replay.Success);
        Assert.Equal(SecurityKeyRegistrationFailure.Expired, replay.Failure);
        Assert.Single(Keys(Pat));
    }

    [Fact]
    public async Task AnUnparseableResponseIsMalformedAndAnUnknownCeremonyExpired()
    {
        var service = WebAuthn();
        var options = await service.BeginRegistrationAsync(Pat, Actor(Pat, "pat"));

        Assert.Equal(SecurityKeyRegistrationFailure.Malformed,
            (await service.CompleteRegistrationAsync(options.CeremonyId, "not json")).Failure);
        Assert.Equal(SecurityKeyRegistrationFailure.Expired,
            (await service.CompleteRegistrationAsync("never-issued", "{}")).Failure);
    }

    [Fact]
    public async Task WithAnAllowListANoneAttestationIsNotAnAllowedModel()
    {
        // T442: a listed AAGUID binds only a verified attestation; a "none" one says nothing about the model.
        Settings[SecurityKeyPolicy.AllowedAaguidsKey] = Guid.NewGuid().ToString();
        Settings[SecurityKeyPolicy.AttestationKey] = "direct";
        Settings[SecurityKeyPolicy.MetadataPathKey] = "/nonexistent/blob.jwt";

        var (_, result) = await RegisterAsync(Pat);

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyRegistrationFailure.AuthenticatorNotAllowed, result.Failure);
        Assert.Empty(Keys(Pat));
    }

    // --- assertions --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheSignInAssertionIsUsernamelessAndRequiresUserVerification()
    {
        var options = await WebAuthn().BeginSignInAssertionAsync();

        using var document = JsonDocument.Parse(options.OptionsJson);
        Assert.Equal("required", document.RootElement.GetProperty("userVerification").GetString());
        if (document.RootElement.TryGetProperty("allowCredentials", out var allowed))
            Assert.Equal(0, allowed.GetArrayLength());
    }

    [Fact]
    public async Task AConfirmedKeySignsInAndItsCounterAndLastUseAreKept()
    {
        var (key, row) = await EnrolAsync(Pat);
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId, key.Assert(options.OptionsJson, Pat));

        Assert.True(result.Success, result.Error);
        Assert.Equal(Pat, result.UserId);
        Assert.Equal(row, result.CredentialRowId);
        var stored = Keys(Pat).Single();
        Assert.Equal(key.SignCount, (uint)stored.SignCount);
        Assert.NotNull(stored.LastUsedAt);
    }

    [Fact]
    public async Task APendingKeyNeverSignsIn()
    {
        var (key, registered) = await RegisterAsync(Pat);
        Assert.True(registered.Success);
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId, key.Assert(options.OptionsJson, Pat));

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyAssertionFailure.PendingCredential, result.Failure);
    }

    [Fact]
    public async Task ALegacyCredentialNeverSignsIn()
    {
        // A pre-v121 row: no confirmed_at, no registered_by. It reads as pending and is refused like one.
        using var key = new SoftwareAuthenticator();
        var (enrolled, row) = await EnrolAsync(Pat);
        Seed(ctx =>
        {
            var stored = ctx.WebAuthnCredentials.Single(c => c.Id == row);
            stored.ConfirmedAt = null;
            stored.RegisteredById = null;
        });
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId, enrolled.Assert(options.OptionsJson, Pat));

        Assert.Equal(SecurityKeyAssertionFailure.PendingCredential, result.Failure);
    }

    [Fact]
    public async Task ARevokedOrUnknownKeyIsRefused()
    {
        var (key, row) = await EnrolAsync(Pat);
        Seed(ctx => ctx.WebAuthnCredentials.Single(c => c.Id == row).RevokedAt = DateTime.UtcNow);
        var service = WebAuthn();

        var revokedOptions = await service.BeginSignInAssertionAsync();
        var revoked = await service.CompleteAssertionAsync(revokedOptions.CeremonyId, key.Assert(revokedOptions.OptionsJson, Pat));
        using var stranger = new SoftwareAuthenticator();
        var unknownOptions = await service.BeginSignInAssertionAsync();
        var unknown = await service.CompleteAssertionAsync(unknownOptions.CeremonyId,
            stranger.Assert(unknownOptions.OptionsJson, Pat));

        Assert.Equal(SecurityKeyAssertionFailure.RevokedCredential, revoked.Failure);
        Assert.Equal(SecurityKeyAssertionFailure.UnknownCredential, unknown.Failure);
        Assert.Null(unknown.UserId);
    }

    [Fact]
    public async Task AnAssertionWithoutUserVerificationIsRefused()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId,
            key.Assert(options.OptionsJson, Pat, userVerified: false));

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyAssertionFailure.UserNotVerified, result.Failure);
    }

    [Fact]
    public async Task AnAssertionFromAnotherOriginIsRefused()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId,
            key.Assert(options.OptionsJson, Pat, origin: "https://evil.example"));

        Assert.Equal(SecurityKeyAssertionFailure.VerificationFailed, result.Failure);
    }

    [Fact]
    public async Task ACounterThatDoesNotAdvanceIsAPossibleCloneAndIsRecorded()
    {
        var (key, row) = await EnrolAsync(Pat);
        var stored = (uint)Keys(Pat).Single().SignCount;
        ClearEvents();
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId,
            key.Assert(options.OptionsJson, Pat, signCount: stored), Address);

        Assert.False(result.Success);
        Assert.Equal(SecurityKeyAssertionFailure.PossibleClone, result.Failure);
        Assert.True(result.CounterRegression);
        var clone = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.PossibleClone, clone.EventType);
        Assert.Equal(row, clone.CredentialId);
        Assert.Equal(stored, (uint)Keys(Pat).Single().SignCount);
    }

    [Fact]
    public async Task AConfirmationAcceptsOnlyThePendingKeyItWasIssuedFor()
    {
        var (other, _) = await EnrolAsync(Bob);
        var (_, pending) = await RegisterAsync(Pat);
        var service = WebAuthn();
        var options = await service.BeginConfirmationAssertionAsync(pending.Credential!.Id);

        var result = await service.CompleteAssertionAsync(options.CeremonyId, other.Assert(options.OptionsJson, Bob));

        Assert.Equal(SecurityKeyAssertionFailure.WrongAccount, result.Failure);
        Assert.Null(Keys(Pat).Single().ConfirmedAt);
    }

    [Fact]
    public async Task AProofAcceptsOnlyTheRequestersOwnConfirmedKey()
    {
        await EnrolAsync(Pat);
        var (bobKey, _) = await EnrolAsync(Bob);
        var service = WebAuthn();
        var options = await service.BeginProofAssertionAsync(Pat);

        var result = await service.CompleteAssertionAsync(options.CeremonyId, bobKey.Assert(options.OptionsJson, Bob));

        Assert.Equal(SecurityKeyAssertionFailure.WrongAccount, result.Failure);
        await Assert.ThrowsAsync<InvalidParameterException>(() => service.BeginProofAssertionAsync(Ada));
    }

    [Fact]
    public async Task DeletingAPendingKeyLeavesConfirmedOnesAlone()
    {
        var (_, confirmedRow) = await EnrolAsync(Pat);
        var (_, pending) = await RegisterAsync(Pat);
        var service = WebAuthn();

        Assert.False(await service.DeletePendingAsync(confirmedRow));
        Assert.True(await service.DeletePendingAsync(pending.Credential!.Id));

        Assert.Equal([confirmedRow], Keys(Pat).Select(k => k.Id));
    }

    // --- status ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheStatusCountsConfirmedAndPendingKeysAndFollowsTheGate()
    {
        var before = await WebAuthn().GetHardwareFactorStatusAsync(Pat);
        Assert.False(before.Required);
        Assert.True(before.Satisfied);

        await EnrolAsync(Pat);
        await RegisterAsync(Pat);
        var status = await WebAuthn().GetHardwareFactorStatusAsync(Pat);

        Assert.Equal(1, status.RegisteredAuthenticators);
        Assert.Equal(1, status.PendingAuthenticators);
        Assert.False(status.Required);
        Assert.Contains("second", status.Guidance!);

        Settings[SignInGate.RequireHardwareFactorForAdminsKey] = "true";
        var admin = await WebAuthn().GetHardwareFactorStatusAsync(Ada);
        Assert.True(admin.Required);
        Assert.False(admin.Satisfied);

        await Assert.ThrowsAsync<DataNotFoundException>(() => WebAuthn().GetHardwareFactorStatusAsync(404));
    }

    [Fact]
    public async Task TheCredentialViewListsPendingKeysWithWhoRegisteredThem()
    {
        await RegisterAsync(Pat, by: Ada);

        var view = Assert.Single(await WebAuthn().GetCredentialsAsync(Pat));

        Assert.True(view.IsPending);
        Assert.Equal(Ada, view.RegisteredById);
        Assert.Equal("ada name", view.RegisteredByName);
    }

    private static IEnumerable<string> Ids(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetProperty("id").GetString()!);
}
