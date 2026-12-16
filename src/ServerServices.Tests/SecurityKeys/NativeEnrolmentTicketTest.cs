using System;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using ServerServices.Auth;
using ServerServices.Interfaces;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// T446: a native enrolment ticket. The desktop runs the ceremonies itself and advances the ticket through an
/// authenticated route, so the ticket is bound to the account that asked for it and to the session that asked. The page
/// refuses it, the native route refuses a page ticket, and every misuse spends the ticket and deletes its pending key.
/// </summary>
[TestSubject(typeof(EnrolmentTicketService))]
public class NativeEnrolmentTicketTest : SecurityKeyTestBase
{
    private static readonly RequesterSession Session = new("jti-pat-1", new DateTime(2026, 12, 3, 13, 0, 0));

    private Task<(string Ticket, int ExpiresInSeconds)> IssueNativeAsync(RequesterSession? session = null,
        bool native = true) =>
        Tickets().IssueAsync(Self(Pat, session: session),
            new EnrolmentTicketRequest { CurrentPassword = Password, Native = native }, Address);

    private Task<EnrolmentTicketStep> AdvanceAsync(string ticket, string? response = null, int presenter = Pat,
        string? jti = "jti-pat-1") =>
        Tickets().AdvanceNativeAsync(ticket, response, "desk key", new TicketPresenter(presenter, jti), Address);

    [Fact]
    public async Task TheRequestersSessionRegistersAndConfirmsAKeyAndTheAccountSwitches()
    {
        var (ticket, _) = await IssueNativeAsync(Session);
        using var key = new SoftwareAuthenticator();

        var register = await AdvanceAsync(ticket);
        Assert.Equal(EnrolmentTicketStage.Register, register.Stage);
        var confirm = await AdvanceAsync(ticket, key.Register(register.OptionsJson!));
        Assert.Equal(EnrolmentTicketStage.Confirm, confirm.Stage);
        var done = await AdvanceAsync(ticket, key.Assert(confirm.OptionsJson!, Pat));

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.True(done.Switched);
        Assert.Equal(SignInMethod.SecurityKey, Stored(Pat).SignInMethod);
        Assert.Equal("desk key", Assert.Single(Keys(Pat)).Name);
    }

    /// <summary>[R] A native ticket that reaches a browser (a leaked log, a pasted link) is useless there and is spent.</summary>
    [Fact]
    public async Task ThePageRefusesANativeTicketAndSpendsIt()
    {
        var (ticket, _) = await IssueNativeAsync(Session);

        Assert.Equal(EnrolmentTicketStage.Failed, (await Tickets().AdvanceAsync(ticket, null, null, Address)).Stage);
        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(ticket)).Stage);
    }

    [Fact]
    public async Task TheNativeRouteRefusesAPageTicketAndSpendsIt()
    {
        var (ticket, _) = await IssueNativeAsync(Session, native: false);

        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(ticket)).Stage);
        Assert.Equal(EnrolmentTicketStage.Failed, (await Tickets().AdvanceAsync(ticket, null, null, Address)).Stage);
    }

    /// <summary>[R] Another signed-in account that obtained the ticket cannot run it, and the pending key is deleted.</summary>
    [Fact]
    public async Task AnotherAccountCannotAdvanceTheTicketAndThePendingKeyIsDeleted()
    {
        var (ticket, _) = await IssueNativeAsync(Session);
        using var key = new SoftwareAuthenticator();
        var register = await AdvanceAsync(ticket);
        Assert.Equal(EnrolmentTicketStage.Confirm, (await AdvanceAsync(ticket, key.Register(register.OptionsJson!))).Stage);
        Assert.Single(Keys(Pat));

        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(ticket, presenter: Bob)).Stage);

        Assert.Empty(Keys(Pat));
        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(ticket)).Stage);
    }

    [Fact]
    public async Task AnotherSessionOfTheSameAccountCannotAdvanceTheTicket()
    {
        var (ticket, _) = await IssueNativeAsync(Session);

        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(ticket, jti: "jti-pat-2")).Stage);
        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(ticket)).Stage);
    }

    [Fact]
    public async Task ATicketIssuedWithoutABearerSessionIsBoundToTheAccountOnly()
    {
        var (ticket, _) = await IssueNativeAsync(session: null);

        Assert.Equal(EnrolmentTicketStage.Register, (await AdvanceAsync(ticket, jti: null)).Stage);
    }

    [Fact]
    public async Task AnUnknownTicketFails()
    {
        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync("never-issued")).Stage);
        Assert.Equal(EnrolmentTicketStage.Failed, (await AdvanceAsync(new string('t', 500))).Stage);
    }
}
