using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T436, T437: an account's own keys (rename, remove; never the last confirmed key of a key account) and the
/// administrator's operations (revoke keeping the row, return to password). Each writes an event and tells the user;
/// remove, revoke and return-to-password end the account's sessions through last_password_change_date.
/// </summary>
[TestSubject(typeof(SecurityKeyAccountService))]
public class SecurityKeyManagementTest : SecurityKeyTestBase
{
    private static readonly SecurityKeyActor PatActor = new(Pat, "pat");
    private static readonly SecurityKeyActor AdaActor = new(Ada, "ada");

    // --- rename ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnOwnKeyIsRenamedWithAnEvent()
    {
        var (_, row) = await EnrolAsync(Pat);
        ClearEvents();

        var view = await Accounts().RenameOwnKeyAsync(Pat, row, "  blue\u0007 key  ", PatActor, Address);

        Assert.Equal("blue key", view.Name);
        Assert.Equal("blue key", Keys(Pat).Single().Name);
        var renamed = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.KeyRenamed, renamed.EventType);
        Assert.Equal("'test key' -> 'blue key'", renamed.Detail);
    }

    [Fact]
    public async Task AnotherAccountsKeyCannotBeRenamedOrRemovedAndANameIsRequired()
    {
        var (_, bobRow) = await EnrolAsync(Bob);
        var (_, patRow) = await EnrolAsync(Pat);

        await Assert.ThrowsAsync<DataNotFoundException>(() => Accounts().RenameOwnKeyAsync(Pat, bobRow, "mine", PatActor, Address));
        await Assert.ThrowsAsync<DataNotFoundException>(() => Accounts().RemoveOwnKeyAsync(Pat, bobRow, PatActor, Address));
        await Assert.ThrowsAsync<InvalidParameterException>(() => Accounts().RenameOwnKeyAsync(Pat, patRow, "  ", PatActor, Address));
        Assert.Null(Keys(Bob).Single().RevokedAt);
    }

    // --- remove ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheLastConfirmedKeyOfAKeyAccountCannotBeRemoved()
    {
        var (_, row) = await EnrolAsync(Pat);
        var changed = Stored(Pat).LastPasswordChangeDate;
        ClearEvents();

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => Accounts().RemoveOwnKeyAsync(Pat, row, PatActor, Address));

        Assert.Equal(ISecurityKeyAccountService.LastKeyRule, refused.RuleName);
        Assert.Null(Keys(Pat).Single().RevokedAt);
        Assert.Equal(changed, Stored(Pat).LastPasswordChangeDate);
        Assert.Empty(EventsOf(Pat));
    }

    [Fact]
    public async Task AKeyWithASiblingIsRemovedByRevocationAndEndsTheSessions()
    {
        var (_, first) = await EnrolAsync(Pat);
        await EnrolAsync(Pat);
        ClearEvents();
        Email.NotificationSends.Clear();
        Clock.Advance(TimeSpan.FromMinutes(3));

        await Accounts().RemoveOwnKeyAsync(Pat, first, PatActor, Address);

        var removed = Keys(Pat).Single(k => k.Id == first);
        Assert.NotNull(removed.RevokedAt);
        Assert.Equal(SessionCutoff.EndingEverySessionAt(Clock.GetUtcNow().UtcDateTime), Stored(Pat).LastPasswordChangeDate);
        var revoked = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.KeyRevoked, revoked.EventType);
        Assert.Equal(first, revoked.CredentialId);
        Assert.Contains(Email.NotificationSends, s => s.To == "pat@x.test" && s.Subject.Contains("removed"));
    }

    [Fact]
    public async Task APendingKeyIsDeletedNotRevoked()
    {
        await EnrolAsync(Pat);
        using var key = new SoftwareAuthenticator();
        var service = WebAuthn();
        var options = await service.BeginRegistrationAsync(Pat, PatActor);
        var pending = await service.CompleteRegistrationAsync(options.CeremonyId, key.Register(options.OptionsJson));
        ClearEvents();

        await Accounts().RemoveOwnKeyAsync(Pat, pending.Credential!.Id, PatActor, Address);

        Assert.DoesNotContain(Keys(Pat), k => k.Id == pending.Credential.Id);
        Assert.Equal(SecurityKeyEventType.KeyRevoked, Assert.Single(EventsOf(Pat)).EventType);
    }

    // --- revoke (administrator) --------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAdministratorRevokesAKeyKeepingTheRow()
    {
        var (key, row) = await EnrolAsync(Pat);
        ClearEvents();
        Email.NotificationSends.Clear();
        Clock.Advance(TimeSpan.FromMinutes(2));

        var view = await Accounts().RevokeKeyAsync(row, AdaActor, Address);

        Assert.NotNull(view.RevokedAt);
        Assert.NotNull(Keys(Pat).Single().RevokedAt);
        Assert.Equal(SessionCutoff.EndingEverySessionAt(Clock.GetUtcNow().UtcDateTime), Stored(Pat).LastPasswordChangeDate);
        var revoked = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.KeyRevoked, revoked.EventType);
        Assert.Equal(Ada, revoked.ActorUserId);
        Assert.Contains(Email.NotificationSends, s => s.To == "pat@x.test" && s.Subject.Contains("revoked"));

        // A revoked key signs in no more.
        var webAuthn = WebAuthn();
        var options = await webAuthn.BeginSignInAssertionAsync();
        Assert.False((await webAuthn.CompleteAssertionAsync(options.CeremonyId, key.Assert(options.OptionsJson, Pat))).Success);

        // Revoking again changes nothing and writes nothing.
        await Accounts().RevokeKeyAsync(row, AdaActor, Address);
        Assert.Single(EventsOf(Pat));
    }

    [Fact]
    public async Task RevokingAnUnknownKeyIsNotFound() =>
        await Assert.ThrowsAsync<DataNotFoundException>(() => Accounts().RevokeKeyAsync(404, AdaActor, Address));

    // --- return to password (administrator) --------------------------------------------------------------------------

    [Fact]
    public async Task ReturningToAPasswordRevokesEveryKeyAndSendsAResetLink()
    {
        await EnrolAsync(Pat);
        await EnrolAsync(Pat);
        Seed(ctx => ctx.Users.Find(Pat)!.SecurityKeyEnrolmentRequired = true);
        ClearEvents();
        Email.NotificationSends.Clear();
        Clock.Advance(TimeSpan.FromMinutes(2));

        var state = await Accounts().ReturnToPasswordAsync(Pat, AdaActor, Address);

        Assert.Equal(SignInMethod.Password, state.SignInMethod);
        var user = Stored(Pat);
        Assert.Equal(SignInMethod.Password, user.SignInMethod);
        Assert.False(user.SecurityKeyEnrolmentRequired);
        Assert.Equal(SessionCutoff.EndingEverySessionAt(Clock.GetUtcNow().UtcDateTime), user.LastPasswordChangeDate);
        Assert.All(Keys(Pat), k => Assert.NotNull(k.RevokedAt));
        Assert.Equal(
            [SecurityKeyEventType.KeyRevoked, SecurityKeyEventType.KeyRevoked, SecurityKeyEventType.MethodChanged],
            EventTypes(Pat));

        var notice = Assert.Single(Email.NotificationSends);
        Assert.Contains("password again", notice.Subject);
        using var db = OpenContext();
        Assert.Single(db.Links.Where(l => l.Type == "passwordReset").ToList());
        Assert.Contains("/password/ResetPassword?key=", notice.Html);
        Assert.Contains("/password/ResetPassword?key=", notice.Text);
        // The old (destroyed) password still verifies nothing: the user sets a new one through the link.
        Assert.False(GetService<IUsersService>().VerifyPassword(user, Password));
    }

    [Fact]
    public async Task AnAdministratorCannotReturnToAPasswordWhileTheHardwarePolicyIsOn()
    {
        await EnrolAsync(Ada);
        Settings[SignInGate.RequireHardwareFactorForAdminsKey] = "true";

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => Accounts().ReturnToPasswordAsync(Ada, PatActor, Address));

        Assert.Equal(ISecurityKeyAccountService.AdministratorPolicyRule, refused.RuleName);
        Assert.Equal(SignInMethod.SecurityKey, Stored(Ada).SignInMethod);

        Settings[SignInGate.RequireHardwareFactorForAdminsKey] = "false";
        Assert.Equal(SignInMethod.Password, (await Accounts().ReturnToPasswordAsync(Ada, PatActor, Address)).SignInMethod);
    }

    // --- federated accounts ------------------------------------------------------------------------------------------

    /// <summary>
    /// T495 narrows D9: a federated account's key is the second factor of its SAML sign-in, so what would replace or bypass
    /// its identity provider's credential stays refused (a return to a password, an enrolment code, which opens a session
    /// with no identity provider), and nothing is written for those.
    /// </summary>
    [Fact]
    public async Task WhatWouldReplaceAFederatedAccountsCredentialIsARuleRefusal()
    {
        foreach (var operation in new Func<Task>[]
                 {
                     () => Accounts().ReturnToPasswordAsync(Sam, AdaActor, Address),
                     () => Accounts().IssueEnrolmentCodeAsync(Sam, AdaActor, Address)
                 })
        {
            var refused = await Assert.ThrowsAsync<RuleBrokenException>(operation);
            Assert.Equal(ISecurityKeyAccountService.FederatedAccountRule, refused.RuleName);
        }

        Assert.Empty(EventsOf(Sam));
        Assert.False(Stored(Sam).SecurityKeyEnrolmentRequired);
    }

    /// <summary>T495: the flag, revoking and removing a key apply to a federated account; its last key only by an administrator.</summary>
    [Fact]
    public async Task AFederatedAccountsKeysAreManagedAsItsSecondFactor()
    {
        Seed(ctx => ctx.WebAuthnCredentials.AddRange(
            new DAL.Entities.WebAuthnCredential
            {
                Id = 77, UserId = Sam, CredentialId = "sam-1", PublicKey = "pk", Name = "first",
                CreatedAt = DateTime.UtcNow, ConfirmedAt = DateTime.UtcNow
            },
            new DAL.Entities.WebAuthnCredential
            {
                Id = 78, UserId = Sam, CredentialId = "sam-2", PublicKey = "pk", Name = "second",
                CreatedAt = DateTime.UtcNow, ConfirmedAt = DateTime.UtcNow
            }));

        Assert.True((await Accounts().SetEnrolmentRequiredAsync(Sam, true, AdaActor, Address)).Changed);
        await Accounts().RemoveOwnKeyAsync(Sam, 77, new SecurityKeyActor(Sam, "sam"), Address);
        var last = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Accounts().RemoveOwnKeyAsync(Sam, 78, new SecurityKeyActor(Sam, "sam"), Address));
        Assert.Equal(ISecurityKeyAccountService.LastKeyRule, last.RuleName);
        await Accounts().RevokeKeyAsync(78, AdaActor, Address);

        Assert.All(Keys(Sam), k => Assert.NotNull(k.RevokedAt));
        Assert.Equal(SignInMethod.Password, Stored(Sam).SignInMethod);
    }
}
