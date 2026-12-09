using System;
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
/// S60 T436, the proof table ("Registering a key"): who may get an enrolment ticket for which account, and what each
/// must prove. One test per row, then the wrong-proof refusals: a wrong or missing password, a missing or wrong code
/// under enrolmentProof=code, another account's key at the proof step, a non-administrator acting for someone else.
/// </summary>
[TestSubject(typeof(EnrolmentTicketService))]
public class EnrolmentTicketProofTest : SecurityKeyTestBase
{
    private Task<(string Ticket, int ExpiresInSeconds)> IssueAsync(TicketRequester requester, int? userId = null,
        string? password = null, string? code = null) =>
        Tickets().IssueAsync(requester,
            new EnrolmentTicketRequest { UserId = userId, CurrentPassword = password, EnrolmentCode = code }, Address);

    private async Task<EnrolmentTicketStage> FirstStageAsync(string ticket) =>
        (await Tickets().AdvanceAsync(ticket, null, null, Address)).Stage;

    // --- the rows ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APasswordUserProvesTheirCurrentPasswordForTheirOwnAccount()
    {
        var (ticket, expires) = await IssueAsync(Self(Pat), password: Password);

        Assert.Equal(300, expires);
        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    [Fact]
    public async Task AKeyUserAddingASecondKeyProvesAnExistingKeyOnThePage()
    {
        var (key, _) = await EnrolAsync(Pat);

        var (ticket, _) = await IssueAsync(Self(Pat));
        using var second = new SoftwareAuthenticator();
        var done = await DriveTicketAsync(ticket, second, Pat, key, Pat);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.Equal(2, Keys(Pat).FindAll(k => k.ConfirmedAt != null).Count);
    }

    [Fact]
    public async Task APasswordAdministratorProvesTheirOwnPasswordForAnotherAccount()
    {
        var (ticket, _) = await IssueAsync(Self(Ada, admin: true), Pat, Password);

        var step = await Tickets().AdvanceAsync(ticket, null, null, Address);

        Assert.Equal(EnrolmentTicketStage.Register, step.Stage);
        Assert.True(step.OnBehalf);
        Assert.Equal("pat name", step.AccountName);
        Assert.Equal("ada", step.RequesterName);
    }

    [Fact]
    public async Task AKeyAdministratorProvesTheirOwnKeyOnThePageForAnotherAccount()
    {
        var (adminKey, _) = await EnrolAsync(Kim);

        var (ticket, _) = await IssueAsync(Self(Kim, admin: true), Pat);
        using var patKey = new SoftwareAuthenticator();
        var done = await DriveTicketAsync(ticket, patKey, Pat, adminKey, Kim);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        var row = Assert.Single(Keys(Pat));
        Assert.Equal(Kim, row.RegisteredById);
        Assert.Equal(SignInMethod.SecurityKey, Stored(Pat).SignInMethod);
    }

    [Fact]
    public async Task AnAccountThatMustEnrolNeedsNoProof()
    {
        Seed(ctx => ctx.Users.Find(Pat)!.SecurityKeyEnrolmentRequired = true);

        var (ticket, _) = await IssueAsync(Self(Pat, enrolmentOnly: true));

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    [Fact]
    public async Task UnderCodeProofAPasswordUserAlsoNeedsAnEnrolmentCode()
    {
        Settings[SecurityKeyPolicy.EnrolmentProofKey] = "code";
        var issued = await Accounts().IssueEnrolmentCodeAsync(Pat, new SecurityKeyActor(Ada, "ada"), Address);

        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() => IssueAsync(Self(Pat), password: Password));
        var (ticket, _) = await IssueAsync(Self(Pat), password: Password, code: issued.Code);

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
        Assert.Contains(SecurityKeyEventType.EnrolmentCodeRedeemed, EventTypes(Pat));
    }

    [Fact]
    public async Task UnderCodeProofAnEnrolmentOnlyPasswordAccountNeedsACodeUnlessACodeOpenedItsSession()
    {
        Settings[SecurityKeyPolicy.EnrolmentProofKey] = "code";
        Seed(ctx => ctx.Users.Find(Pat)!.SecurityKeyEnrolmentRequired = true);
        var flaggedSession = new RequesterSession("jti-flag", DateTime.UtcNow.AddHours(1));

        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() =>
            IssueAsync(Self(Pat, enrolmentOnly: true, session: flaggedSession)));

        var codeSession = new RequesterSession("jti-code", DateTime.UtcNow.AddHours(1));
        CodeSessions.Record(Pat, codeSession);
        var (ticket, _) = await IssueAsync(Self(Pat, enrolmentOnly: true, session: codeSession));

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    /// <summary>
    /// [R] Review finding 2: a key account that must enrol (its last key revoked) is enrolment-only, and whoever still
    /// holds one of its sessions must not register their own key with no proof at all. Unless the session itself was
    /// opened by an enrolment code, the ticket needs one, whatever enrolmentProof says.
    /// </summary>
    [Fact]
    public async Task AnEnrolmentOnlyKeyAccountNeedsACodeUnlessACodeOpenedItsSession()
    {
        var (_, row) = await EnrolAsync(Pat);
        await Accounts().RevokeKeyAsync(row, new SecurityKeyActor(Ada, "ada"), Address);
        var heldSession = new RequesterSession("jti-held", DateTime.UtcNow.AddHours(1));

        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() =>
            IssueAsync(Self(Pat, enrolmentOnly: true, session: heldSession)));
        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() => IssueAsync(Self(Pat, enrolmentOnly: true)));
        Assert.Empty(TicketStore.Tickets);

        var issued = await Accounts().IssueEnrolmentCodeAsync(Pat, new SecurityKeyActor(Ada, "ada"), Address);
        Assert.NotNull(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
        var codeSession = new RequesterSession("jti-code", DateTime.UtcNow.AddHours(1));
        CodeSessions.Record(Pat, codeSession);

        var (ticket, _) = await IssueAsync(Self(Pat, enrolmentOnly: true, session: codeSession));

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    /// <summary>The code itself, presented with the ticket request, is the proof for a session a code did not open.</summary>
    [Fact]
    public async Task AnEnrolmentOnlyKeyAccountMayPresentTheCodeWithTheTicketRequest()
    {
        var (_, row) = await EnrolAsync(Pat);
        await Accounts().RevokeKeyAsync(row, new SecurityKeyActor(Ada, "ada"), Address);
        var issued = await Accounts().IssueEnrolmentCodeAsync(Pat, new SecurityKeyActor(Ada, "ada"), Address);

        var (ticket, _) = await IssueAsync(Self(Pat, enrolmentOnly: true,
            session: new RequesterSession("jti-held", DateTime.UtcNow.AddHours(1))), code: issued.Code);

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
        Assert.Contains(SecurityKeyEventType.EnrolmentCodeRedeemed, EventTypes(Pat));
    }

    [Fact]
    public async Task UnderCodeProofAnAdministratorActingForAnotherNeedsOnlyTheirPassword()
    {
        Settings[SecurityKeyPolicy.EnrolmentProofKey] = "code";

        var (ticket, _) = await IssueAsync(Self(Ada, admin: true), Pat, Password);

        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(ticket));
    }

    // --- the refusals ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong")]
    public async Task AWrongOrMissingPasswordIsRefusedAndIssuesNothing(string? password)
    {
        var refused = await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() => IssueAsync(Self(Pat), password: password));

        Assert.Equal(SecurityKeyProofRefusedException.UniformMessage, refused.Message);
        Assert.Empty(TicketStore.Tickets);
    }

    [Fact]
    public async Task AnAdministratorsWrongPasswordIsRefusedForAnotherAccount()
    {
        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() => IssueAsync(Self(Ada, admin: true), Pat, "wrong"));

        Assert.Empty(TicketStore.Tickets);
    }

    [Fact]
    public async Task PasswordGuessingThroughTheTicketRouteIsThrottled()
    {
        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() => IssueAsync(Self(Pat), password: "wrong"));

        // Locked: even the right password is refused now.
        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() => IssueAsync(Self(Pat), password: Password));
        Assert.True(Attempts.Check("pat", Address).IsLockedOut);
    }

    [Fact]
    public async Task AWrongCodeIsRefusedUnderCodeProof()
    {
        Settings[SecurityKeyPolicy.EnrolmentProofKey] = "code";
        await Accounts().IssueEnrolmentCodeAsync(Pat, new SecurityKeyActor(Ada, "ada"), Address);

        await Assert.ThrowsAsync<SecurityKeyProofRefusedException>(() =>
            IssueAsync(Self(Pat), password: Password, code: Tools.RandomGenerator.RandomBase32(20)));

        Assert.Empty(TicketStore.Tickets);
    }

    [Fact]
    public async Task AnotherAccountsKeyAtTheProofStepEndsTheTicket()
    {
        await EnrolAsync(Pat);
        var (bobKey, _) = await EnrolAsync(Bob);
        var (ticket, _) = await IssueAsync(Self(Pat));
        var tickets = Tickets();
        var proof = await tickets.AdvanceAsync(ticket, null, null, Address);
        Assert.Equal(EnrolmentTicketStage.Proof, proof.Stage);

        var refused = await tickets.AdvanceAsync(ticket, bobKey.Assert(proof.OptionsJson!, Bob), null, Address);

        Assert.Equal(EnrolmentTicketStage.Failed, refused.Stage);
        Assert.Empty(TicketStore.Tickets);
        Assert.Single(Keys(Pat));
    }

    [Fact]
    public async Task ANonAdministratorCannotActForAnotherAccount()
    {
        await Assert.ThrowsAsync<PermissionInvalidException>(() => IssueAsync(Self(Pat), Bob, Password));
        Assert.Empty(TicketStore.Tickets);
    }

    [Fact]
    public async Task AnEnrolmentOnlyAdministratorCannotActForAnotherAccount()
    {
        await Assert.ThrowsAsync<PermissionInvalidException>(() =>
            IssueAsync(Self(Ada, admin: true, enrolmentOnly: true), Pat, Password));
    }

    /// <summary>
    /// T495 replaces D9's blanket refusal: a federated account without a key still gets no ticket of its own (it has no
    /// password to prove itself with), but an administrator may register its key, its second factor. The rest of the
    /// federated rows are in <c>SamlSecondFactorTest</c>.
    /// </summary>
    [Fact]
    public async Task AFederatedAccountWithoutAKeyGetsATicketOnlyThroughAnAdministrator()
    {
        var self = await Assert.ThrowsAsync<RuleBrokenException>(() => IssueAsync(Self(Sam), password: Password));
        Assert.Equal(ISecurityKeyAccountService.FederatedAccountRule, self.RuleName);

        var (onBehalf, _) = await IssueAsync(Self(Ada, admin: true), Sam, Password);
        Assert.Equal(EnrolmentTicketStage.Register, await FirstStageAsync(onBehalf));
    }

    [Fact]
    public async Task NoTicketIsIssuedWhileTheFeatureIsOff()
    {
        Settings[SecurityKeyPolicy.EnabledKey] = "false";

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => IssueAsync(Self(Pat), password: Password));

        Assert.Equal(EnrolmentTicketService.DisabledRule, refused.RuleName);
    }

    [Fact]
    public async Task AnUnknownTargetIsNotFound() =>
        await Assert.ThrowsAsync<DataNotFoundException>(() => IssueAsync(Self(Ada, admin: true), 404, Password));
}
