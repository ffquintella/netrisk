using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// T495: a SAML account's security key is a second factor after its identity provider's sign-in. The SAML sign-in answers
/// with a single-use ticket bound to the account and the client registration; the ticket starts a key ceremony that only
/// that account's keys answer; the code goes to that registration only. The key never signs a SAML account in alone.
/// </summary>
[TestSubject(typeof(KeySignInService))]
public class SamlSecondFactorTest : SecurityKeyTestBase
{
    private const string Redirect = "http://127.0.0.1:50124/callback";
    private const string Desktop = "desktop-1";

    private sealed record Attempt(string Verifier, KeySignInStep Step)
    {
        public string? Code => Step.RedirectTo == null
            ? null
            : Uri.UnescapeDataString(Step.RedirectTo[(Step.RedirectTo.IndexOf("code=", StringComparison.Ordinal) + 5)..]);
    }

    /// <summary>The SAML user's first key, registered by an administrator on their behalf, as the GUI does it.</summary>
    private Task<(SoftwareAuthenticator Key, int RowId)> EnrolSamAsync() => EnrolAsync(Sam, requesterId: Ada);

    private string Ticket() => SignIn().IssueSecondFactorTicket(Stored(Sam), Desktop).Ticket;

    /// <summary>The ceremony a ticket allows, answered by <paramref name="key"/> as <paramref name="userId"/>.</summary>
    private async Task<Attempt> SecondFactorAsync(string ticket, SoftwareAuthenticator key, int userId)
    {
        var service = SignIn();
        var verifier = KeySignInPkce.CreateVerifier();
        var started = service.StartSecondFactor(KeySignInPkce.ChallengeFor(verifier), Redirect, ticket, Address);
        var options = await service.GetOptionsAsync(started.RequestId, Address);
        Assert.True(options.Ok);

        var step = await service.AssertAsync(started.RequestId, key.Assert(options.OptionsJson!, userId), Address);
        return new Attempt(verifier, step);
    }

    // --- the gate ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnlyAFederatedAccountWithAConfirmedKeyRequiresTheSecondFactor()
    {
        Assert.False(await Gate().RequiresSecondFactorAsync(Stored(Sam)));

        var (_, row) = await EnrolSamAsync();
        Assert.True(await Gate().RequiresSecondFactorAsync(Stored(Sam)));

        await Accounts().RevokeKeyAsync(row, new SecurityKeyActor(Ada, "ada"), Address);
        Assert.False(await Gate().RequiresSecondFactorAsync(Stored(Sam)));

        // A local key account's key is its credential, not a second factor.
        await EnrolAsync(Pat);
        Assert.False(await Gate().RequiresSecondFactorAsync(Stored(Pat)));
    }

    /// <summary>
    /// [R] No bypass: a SAML account's key never signs in on its own, even when its row claims the key method. Before
    /// T495 the gate read only the method, so such a row was a key account whose identity provider was never asked.
    /// </summary>
    [Fact]
    public async Task AFederatedAccountIsRefusedTheUsernamelessKeyPathWhateverItsRowSays()
    {
        var (key, _) = await EnrolSamAsync();
        Seed(ctx => ctx.Users.Find(Sam)!.SignInMethod = SignInMethod.SecurityKey);

        Assert.Equal(SignInRefusal.WrongMethod, Gate().CheckAccount(Stored(Sam), SignInPath.SecurityKey));
        Assert.Equal(SignInRefusal.None, Gate().CheckAccount(Stored(Sam), SignInPath.FederatedSecondFactor));
        Assert.Equal(SignInRefusal.WrongMethod, Gate().CheckAccount(Stored(Pat), SignInPath.FederatedSecondFactor));

        var service = SignIn();
        var started = service.Start(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect);
        var options = await service.GetOptionsAsync(started.RequestId, Address);
        var step = await service.AssertAsync(started.RequestId, key.Assert(options.OptionsJson!, Sam), Address);

        Assert.Equal(KeySignInStep.Refused, step);
        Assert.Contains(EventsOf(Sam), e => e.EventType == SecurityKeyEventType.SignInRefused
                                            && e.Detail!.Contains("WrongMethod"));
    }

    [Fact]
    public async Task OnlyTheExplicitRequirementMakesAFederatedAccountEnrol()
    {
        Settings[SignInGate.RequireHardwareFactorForAdminsKey] = "true";
        Seed(ctx => ctx.Users.Find(Sam)!.Admin = true);
        Assert.False(await Gate().MustEnrolAsync(Stored(Sam)));

        await Accounts().SetEnrolmentRequiredAsync(Sam, true, new SecurityKeyActor(Ada, "ada"), Address);

        Assert.True(Stored(Sam).SecurityKeyEnrolmentRequired);
        Assert.True(await Gate().MustEnrolAsync(Stored(Sam)));
    }

    // --- the flow ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheAccountsOwnKeyAnswersAndTheCodeGivesTheBoundClientTheSession()
    {
        var (key, row) = await EnrolSamAsync();
        ClearEvents();

        var attempt = await SecondFactorAsync(Ticket(), key, Sam);

        Assert.True(attempt.Step.Ok);
        var grant = await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address, Desktop);

        Assert.NotNull(grant);
        Assert.Equal(Sam, grant!.User.Value);
        Assert.False(grant.MustEnrol);
        var succeeded = Assert.Single(EventsOf(Sam), e => e.EventType == SecurityKeyEventType.SignInSucceeded);
        Assert.Equal(row, succeeded.CredentialId);
        Assert.Equal(KeySignInService.SecondFactorDetail, succeeded.Detail);
    }

    /// <summary>The options name only the SAML-authenticated account's keys: the ceremony is bound before any key answers.</summary>
    [Fact]
    public async Task TheCeremonyOffersOnlyTheBoundAccountsKeys()
    {
        var (samKey, _) = await EnrolSamAsync();
        var (patKey, _) = await EnrolAsync(Pat);
        var service = SignIn();

        var started = service.StartSecondFactor(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect,
            Ticket(), Address);
        var options = await service.GetOptionsAsync(started.RequestId, Address);

        using var json = JsonDocument.Parse(options.OptionsJson!);
        var allowed = json.RootElement.GetProperty("allowCredentials").EnumerateArray()
            .Select(c => c.GetProperty("id").GetString()).ToList();
        Assert.Equal(new[] { samKey.CredentialIdBase64Url }, allowed);
        Assert.DoesNotContain(patKey.CredentialIdBase64Url, allowed);
    }

    /// <summary>[R] Another account's valid key is refused, and the refusal is counted against the bound account.</summary>
    [Fact]
    public async Task AKeyOfAnotherAccountIsRefused()
    {
        await EnrolSamAsync();
        var (patKey, _) = await EnrolAsync(Pat);
        ClearEvents();

        var attempt = await SecondFactorAsync(Ticket(), patKey, Pat);

        Assert.Equal(KeySignInStep.Refused, attempt.Step);
        Assert.Null(attempt.Code);
        Assert.Contains(EventsOf(Sam), e => e.EventType == SecurityKeyEventType.SignInRefused
                                            && e.Detail!.Contains("another account"));
        Assert.DoesNotContain(EventsOf(), e => e.EventType == SecurityKeyEventType.SignInSucceeded);
    }

    /// <summary>[R] A wrong assertion (no user verification) is refused; nothing reaches the client.</summary>
    [Fact]
    public async Task AnUnverifiedAssertionIsRefused()
    {
        var (key, _) = await EnrolSamAsync();
        var service = SignIn();
        var started = service.StartSecondFactor(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect,
            Ticket(), Address);
        var options = await service.GetOptionsAsync(started.RequestId, Address);

        var step = await service.AssertAsync(started.RequestId, key.Assert(options.OptionsJson!, Sam, userVerified: false),
            Address);

        Assert.Equal(KeySignInStep.Refused, step);
    }

    /// <summary>[R] A replayed assertion finds no ceremony: the request ended with the first success.</summary>
    [Fact]
    public async Task AReplayedAssertionIsRefused()
    {
        var (key, _) = await EnrolSamAsync();
        var service = SignIn();
        var started = service.StartSecondFactor(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect,
            Ticket(), Address);
        var options = await service.GetOptionsAsync(started.RequestId, Address);
        var assertion = key.Assert(options.OptionsJson!, Sam);

        Assert.True((await service.AssertAsync(started.RequestId, assertion, Address)).Ok);
        Assert.Equal(KeySignInStep.Refused, await service.AssertAsync(started.RequestId, assertion, Address));
    }

    // --- the ticket --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheTicketIsSingleUse()
    {
        await EnrolSamAsync();
        var ticket = Ticket();
        var challenge = KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier());

        SignIn().StartSecondFactor(challenge, Redirect, ticket, Address);

        var replay = Assert.Throws<InvalidParameterException>(() =>
            SignIn().StartSecondFactor(challenge, Redirect, ticket, Address));
        Assert.Equal("secondFactorTicket", replay.ParameterName);
    }

    [Fact]
    public async Task TheTicketIsShortLived()
    {
        await EnrolSamAsync();
        var ticket = Ticket();

        Clock.Advance(KeySignInService.SecondFactorTicketLifetime + TimeSpan.FromSeconds(1));

        Assert.Throws<InvalidParameterException>(() => SignIn().StartSecondFactor(
            KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect, ticket, Address));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("never-issued-but-long-enough-to-look-like-a-ticket")]
    public void AnUnknownTicketStartsNothing(string? ticket)
    {
        Assert.Throws<InvalidParameterException>(() => SignIn().StartSecondFactor(
            KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect, ticket, Address));
        Assert.Empty(SignInStore.Requests);
    }

    /// <summary>A bad redirect still spends the ticket: any presentation is its one use.</summary>
    [Fact]
    public async Task ABadRedirectSpendsTheTicket()
    {
        await EnrolSamAsync();
        var ticket = Ticket();
        var challenge = KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier());

        Assert.Throws<InvalidParameterException>(() => SignIn().StartSecondFactor(challenge, "http://evil.test/", ticket));
        var spent = Assert.Throws<InvalidParameterException>(() => SignIn().StartSecondFactor(challenge, Redirect, ticket));
        Assert.Equal("secondFactorTicket", spent.ParameterName);
    }

    [Fact]
    public void NoTicketIsIssuedForALocalAccountOrWithoutAClient()
    {
        Assert.Throws<ArgumentException>(() => SignIn().IssueSecondFactorTicket(Stored(Pat), Desktop));
        Assert.Throws<ArgumentException>(() => SignIn().IssueSecondFactorTicket(Stored(Sam), " "));
    }

    [Fact]
    public async Task NoTicketIsHeldInTheClear()
    {
        await EnrolSamAsync();
        var ticket = Ticket();

        Assert.DoesNotContain(ticket, SignInStore.SecondFactorTickets.Keys);
        Assert.True(ticket.Length >= 40, "the ticket carries 256 bits");
    }

    // --- the code ----------------------------------------------------------------------------------------------------

    /// <summary>[R] The session goes to the client registration that started the SAML sign-in, and the code is spent.</summary>
    [Theory]
    [InlineData("desktop-2")]
    [InlineData(null)]
    public async Task AnotherClientCannotExchangeTheCode(string? clientId)
    {
        var (key, _) = await EnrolSamAsync();
        var attempt = await SecondFactorAsync(Ticket(), key, Sam);

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address, clientId));
        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address, Desktop));
        Assert.Contains(EventsOf(Sam), e => e.Detail == "code exchange: another client registration");
    }

    [Fact]
    public async Task AKeyRevokedBeforeTheExchangeBuysNothing()
    {
        var (key, row) = await EnrolSamAsync();
        var attempt = await SecondFactorAsync(Ticket(), key, Sam);

        await Accounts().RevokeKeyAsync(row, new SecurityKeyActor(Ada, "ada"), Address);

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address, Desktop));
    }

    [Fact]
    public async Task AKeyRevokedBeforeTheOptionsLeavesNothingToAnswer()
    {
        var (_, row) = await EnrolSamAsync();
        var service = SignIn();
        var started = service.StartSecondFactor(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect,
            Ticket(), Address);

        await Accounts().RevokeKeyAsync(row, new SecurityKeyActor(Ada, "ada"), Address);

        Assert.Equal(KeySignInStep.Refused, await service.GetOptionsAsync(started.RequestId, Address));
    }

    [Fact]
    public async Task ADisabledAccountIsRefusedAtTheExchange()
    {
        var (key, _) = await EnrolSamAsync();
        var attempt = await SecondFactorAsync(Ticket(), key, Sam);

        Seed(ctx => ctx.Users.Find(Sam)!.Enabled = false);

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address, Desktop));
    }

    /// <summary>Re-asking for options on a bound request is counted: a proof ceremony is not one an anonymous id cancels.</summary>
    [Fact]
    public async Task RepeatedOptionsEndTheRequest()
    {
        await EnrolSamAsync();
        var service = SignIn();
        var started = service.StartSecondFactor(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect,
            Ticket(), Address);

        for (var i = 0; i <= KeySignInService.MaxAttemptsPerRequest; i++)
            Assert.True((await service.GetOptionsAsync(started.RequestId, Address)).Ok);

        Assert.Equal(KeySignInStep.Refused, await service.GetOptionsAsync(started.RequestId, Address));
        Assert.Empty(SignInStore.Requests);
    }

    // --- the account -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The first key of a SAML account does not switch it: the identity provider keeps the credential. Every session ends,
    /// because each was opened without the key the account now requires.
    /// </summary>
    [Fact]
    public async Task ConfirmingAFederatedAccountsFirstKeyEndsItsSessionsAndSwitchesNothing()
    {
        var password = Stored(Sam).Password;

        await EnrolSamAsync();

        var sam = Stored(Sam);
        Assert.Equal(SignInMethod.Password, sam.SignInMethod);
        Assert.Equal(password, sam.Password);
        Assert.True(sam.LastPasswordChangeDate >= Clock.GetUtcNow().UtcDateTime);
        Assert.DoesNotContain(EventsOf(Sam), e => e.EventType == SecurityKeyEventType.MethodChanged);
        Assert.Contains(EventsOf(Sam), e => e.EventType == SecurityKeyEventType.KeyConfirmed
                                            && e.Detail == SecurityKeyAccountService.SecondFactorAddedDetail);
    }

    [Fact]
    public async Task TheLastKeyOfAFederatedAccountIsOnlyAnAdministratorsToRevoke()
    {
        var (_, first) = await EnrolSamAsync();
        var self = new SecurityKeyActor(Sam, "sam");

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Accounts().RemoveOwnKeyAsync(Sam, first, self, Address));
        Assert.Equal(ISecurityKeyAccountService.LastKeyRule, refused.RuleName);

        var (_, second) = await EnrolSamAsync();
        await Accounts().RemoveOwnKeyAsync(Sam, first, self, Address);
        await Accounts().RevokeKeyAsync(second, new SecurityKeyActor(Ada, "ada"), Address);

        Assert.All(Keys(Sam), k => Assert.NotNull(k.RevokedAt));
    }

    // --- the ticket's proof table --------------------------------------------------------------------------------------

    private Task<(string Ticket, int ExpiresInSeconds)> IssueEnrolmentTicketAsync(TicketRequester requester,
        int? userId = null, string? password = null) =>
        Tickets().IssueAsync(requester, new EnrolmentTicketRequest { UserId = userId, CurrentPassword = password },
            Address);

    private async Task<EnrolmentTicketStage> FirstStageAsync(string ticket) =>
        (await Tickets().AdvanceAsync(ticket, null, null, Address)).Stage;

    [Fact]
    public async Task AnAdministratorRegistersAFederatedAccountsKeyWithTheirOwnProof()
    {
        var (ticket, _) = await IssueEnrolmentTicketAsync(Self(Ada, admin: true), Sam, Password);

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    /// <summary>The identity provider's sign-in alone is what a phished credential gives: it registers no first key.</summary>
    [Fact]
    public async Task AFederatedAccountWithoutAKeyCannotRegisterItsFirstOneAlone()
    {
        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => IssueEnrolmentTicketAsync(Self(Sam)));

        Assert.Equal(ISecurityKeyAccountService.FederatedAccountRule, refused.RuleName);
    }

    [Fact]
    public async Task AFederatedAccountThatMustEnrolRegistersInItsEnrolmentOnlySession()
    {
        var (ticket, _) = await IssueEnrolmentTicketAsync(Self(Sam, enrolmentOnly: true));

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    /// <summary>With enrolmentProof = code a federated account needs a code, and none can be issued for it.</summary>
    [Fact]
    public async Task InCodeModeAFederatedAccountsFirstKeyIsAnAdministratorsToRegister()
    {
        Settings[SecurityKeyPolicy.EnrolmentProofKey] = "code";

        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() =>
            IssueEnrolmentTicketAsync(Self(Sam, enrolmentOnly: true)));
        var noCode = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Accounts().IssueEnrolmentCodeAsync(Sam, new SecurityKeyActor(Ada, "ada"), Address));
        Assert.Equal(ISecurityKeyAccountService.FederatedAccountRule, noCode.RuleName);
    }

    [Fact]
    public async Task AFederatedAccountWithAKeyProvesItselfWithThatKey()
    {
        await EnrolSamAsync();

        var (ticket, _) = await IssueEnrolmentTicketAsync(Self(Sam));

        Assert.Equal(EnrolmentTicketStage.Proof, await FirstStageAsync(ticket));
    }
}
