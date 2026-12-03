using System;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T434, T437: which sessions end when a key is confirmed. A switch (or a flagged account's recovery) sets
/// last_password_change_date, which ends every session issued more than 30 seconds before; the requester's own session
/// closes that window by its jti, and so does any session an enrolment code opened. An administrator's session is
/// never revoked by a key confirmed on someone else's behalf, and an additional key revokes nothing.
/// </summary>
[TestSubject(typeof(SecurityKeyAccountService))]
public class SecurityKeySessionRevocationTest : SecurityKeyTestBase
{
    private static readonly DateTime SessionExpiry = new(2026, 12, 3, 13, 0, 0, DateTimeKind.Utc);

    private async Task<EnrolmentTicketStep> EnrolThroughTicketAsync(TicketRequester requester, int targetId,
        SoftwareAuthenticator? requesterKey = null, string? enrolmentCode = null)
    {
        using var key = new SoftwareAuthenticator();
        var (ticket, _) = await Tickets().IssueAsync(requester,
            new EnrolmentTicketRequest
            {
                UserId = targetId == requester.UserId ? null : targetId, CurrentPassword = Password,
                EnrolmentCode = enrolmentCode
            }, Address);
        return await DriveTicketAsync(ticket, key, targetId, requesterKey, requester.UserId);
    }

    [Fact]
    public async Task TheSwitchRevokesTheRequestersOwnSession()
    {
        var done = await EnrolThroughTicketAsync(Self(Pat, session: new RequesterSession("jti-pat", SessionExpiry)), Pat);

        Assert.True(done.Switched);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, Stored(Pat).LastPasswordChangeDate);
        await Revocations.Received(1).RevokeAsync("jti-pat", Pat, SessionExpiry, Arg.Any<string?>());
    }

    [Fact]
    public async Task AnAdditionalKeyRevokesNothing()
    {
        var (first, _) = await EnrolAsync(Pat);
        Revocations.ClearReceivedCalls();
        var changed = Stored(Pat).LastPasswordChangeDate;
        Clock.Advance(TimeSpan.FromMinutes(1));

        var done = await EnrolThroughTicketAsync(Self(Pat, session: new RequesterSession("jti-pat", SessionExpiry)), Pat,
            requesterKey: first);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.False(done.Switched);
        Assert.Equal(changed, Stored(Pat).LastPasswordChangeDate);
        await Revocations.DidNotReceiveWithAnyArgs().RevokeAsync(default!, default, default, default);
    }

    [Fact]
    public async Task AnAdministratorsSessionSurvivesAKeyConfirmedOnBehalf()
    {
        var adaChanged = Stored(Ada).LastPasswordChangeDate;

        var done = await EnrolThroughTicketAsync(
            Self(Ada, admin: true, session: new RequesterSession("jti-ada", SessionExpiry)), Pat);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.True(done.OnBehalf);
        Assert.Equal(SignInMethod.SecurityKey, Stored(Pat).SignInMethod);
        // Pat's older sessions still end, through the date; Ada's does not.
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, Stored(Pat).LastPasswordChangeDate);
        Assert.Equal(adaChanged, Stored(Ada).LastPasswordChangeDate);
        await Revocations.DidNotReceive().RevokeAsync("jti-ada", Arg.Any<int?>(), Arg.Any<DateTime>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task TheSessionAnEnrolmentCodeOpenedIsRevokedWhenTheKeyIsConfirmed()
    {
        var issued = await Accounts().IssueEnrolmentCodeAsync(Pat, new SecurityKeyActor(Ada, "ada"), Address);
        var grant = await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address);
        Assert.True(grant!.MustEnrol);
        var codeSession = new RequesterSession("jti-code", SessionExpiry);
        Accounts().RecordEnrolmentCodeSession(Pat, codeSession);
        var stale = new RequesterSession("jti-stale", Clock.GetUtcNow().UtcDateTime.AddSeconds(-1));
        Accounts().RecordEnrolmentCodeSession(Pat, stale);

        // The code session is enrolment-only: no proof, and with enrolmentProof=password no second code either.
        var done = await EnrolThroughTicketAsync(Self(Pat, enrolmentOnly: true, session: codeSession), Pat);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.False(Stored(Pat).SecurityKeyEnrolmentRequired);
        await Revocations.Received(1).RevokeAsync("jti-code", Pat, SessionExpiry, Arg.Any<string?>());
        await Revocations.DidNotReceive().RevokeAsync("jti-stale", Arg.Any<int?>(), Arg.Any<DateTime>(), Arg.Any<string?>());
        Assert.False(CodeSessions.Contains(Pat, "jti-code"));
    }

    [Fact]
    public async Task AFlaggedKeyAccountRecoveringWithANewKeyEndsItsOlderSessions()
    {
        await EnrolAsync(Pat);
        Seed(ctx => ctx.Users.Find(Pat)!.SecurityKeyEnrolmentRequired = true);
        // Review finding 2(b): a key account's enrolment-only session that no code opened must present one.
        var issued = await Accounts().IssueEnrolmentCodeAsync(Pat, new SecurityKeyActor(Ada, "ada"), Address);
        Clock.Advance(TimeSpan.FromMinutes(1));
        Revocations.ClearReceivedCalls();

        var done = await EnrolThroughTicketAsync(
            Self(Pat, enrolmentOnly: true, session: new RequesterSession("jti-pat", SessionExpiry)), Pat,
            enrolmentCode: issued.Code);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.False(done.Switched);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, Stored(Pat).LastPasswordChangeDate);
        await Revocations.Received(1).RevokeAsync("jti-pat", Pat, SessionExpiry, Arg.Any<string?>());
    }
}
