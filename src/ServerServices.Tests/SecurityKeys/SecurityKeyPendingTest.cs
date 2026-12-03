using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.Authentication.WebAuthn;
using ServerServices.Auth;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T434: a key registered through a ticket stays pending until it answers one confirmation assertion inside the same
/// ticket. That assertion mints no code and no session. A ticket that fails or expires deletes its pending key, so the
/// same key can try again; a pending key never signs in.
/// </summary>
[TestSubject(typeof(EnrolmentTicketService))]
public class SecurityKeyPendingTest : SecurityKeyTestBase
{
    private async Task<string> TicketFor(int userId) =>
        (await Tickets().IssueAsync(Self(userId), new EnrolmentTicketRequest { CurrentPassword = Password }, Address))
        .Ticket;

    /// <summary>Drives a ticket up to the confirmation stage; the key is then pending.</summary>
    private async Task<(string Ticket, EnrolmentTicketStep Step)> RegisterOnlyAsync(SoftwareAuthenticator key, int userId)
    {
        var ticket = await TicketFor(userId);
        var tickets = Tickets();
        var options = await tickets.AdvanceAsync(ticket, null, "drawer key", Address);
        var step = await tickets.AdvanceAsync(ticket, key.Register(options.OptionsJson!), "drawer key", Address);
        return (ticket, step);
    }

    [Fact]
    public async Task TheRegisteredKeyIsPendingUntilItsConfirmationAndThePageNamesTheAccount()
    {
        using var key = new SoftwareAuthenticator();

        var (ticket, step) = await RegisterOnlyAsync(key, Pat);

        Assert.Equal(EnrolmentTicketStage.Confirm, step.Stage);
        Assert.Equal("pat name", step.AccountName);
        Assert.Equal("pat", step.AccountLogin);
        Assert.False(step.OnBehalf);
        var pending = Assert.Single(Keys(Pat));
        Assert.Null(pending.ConfirmedAt);
        Assert.Equal("drawer key", pending.Name);

        var done = await Tickets().AdvanceAsync(ticket, key.Assert(step.OptionsJson!, Pat), null, Address);

        Assert.Equal(EnrolmentTicketStage.Done, done.Stage);
        Assert.NotNull(Assert.Single(Keys(Pat)).ConfirmedAt);
        Assert.Equal(
            [SecurityKeyEventType.KeyRegistered, SecurityKeyEventType.KeyConfirmed, SecurityKeyEventType.MethodChanged],
            EventTypes(Pat));
    }

    [Fact]
    public async Task TheConfirmationAssertionMintsNothing()
    {
        using var key = new SoftwareAuthenticator();
        var (ticket, step) = await RegisterOnlyAsync(key, Pat);

        await Tickets().AdvanceAsync(ticket, key.Assert(step.OptionsJson!, Pat), null, Address);

        Assert.Empty(SignInStore.Codes);
        Assert.DoesNotContain(SecurityKeyEventType.SignInSucceeded, EventTypes());
        // The confirmation is not a use of the key.
        Assert.Null(Assert.Single(Keys(Pat)).LastUsedAt);
    }

    [Fact]
    public async Task APendingKeyCannotSignIn()
    {
        using var key = new SoftwareAuthenticator();
        await RegisterOnlyAsync(key, Pat);
        var service = WebAuthn();
        var options = await service.BeginSignInAssertionAsync();

        var result = await service.CompleteAssertionAsync(options.CeremonyId, key.Assert(options.OptionsJson, Pat));

        Assert.Equal(SecurityKeyAssertionFailure.PendingCredential, result.Failure);
    }

    [Fact]
    public async Task AFailedConfirmationDeletesThePendingKeyAndTheSameKeyCanRetry()
    {
        using var key = new SoftwareAuthenticator();
        var (ticket, step) = await RegisterOnlyAsync(key, Pat);

        var failed = await Tickets().AdvanceAsync(ticket, key.Assert(step.OptionsJson!, Pat, userVerified: false), null,
            Address);

        Assert.Equal(EnrolmentTicketStage.Failed, failed.Stage);
        Assert.Empty(Keys(Pat));
        Assert.Equal(SignInMethod.Password, Stored(Pat).SignInMethod);

        var retried = await DriveTicketAsync(await TicketFor(Pat), key, Pat);
        Assert.Equal(EnrolmentTicketStage.Done, retried.Stage);
    }

    [Fact]
    public async Task ARefusedRegistrationEndsTheTicketAndNamesTheCause()
    {
        using var key = new SoftwareAuthenticator();
        var ticket = await TicketFor(Pat);
        var tickets = Tickets();
        var options = await tickets.AdvanceAsync(ticket, null, null, Address);

        var refused = await tickets.AdvanceAsync(ticket, key.Register(options.OptionsJson!, backupEligible: true), null,
            Address);

        Assert.Equal(EnrolmentTicketStage.Failed, refused.Stage);
        Assert.Equal(SecurityKeyRegistrationFailure.BackupEligible, refused.Failure);
        Assert.Empty(Keys(Pat));
        // Single use: the ticket is gone.
        Assert.Equal(EnrolmentTicketStage.Failed, (await tickets.AdvanceAsync(ticket, null, null, Address)).Stage);
    }

    [Fact]
    public async Task AnExpiredTicketDeletesItsPendingKey()
    {
        using var key = new SoftwareAuthenticator();
        var (ticket, _) = await RegisterOnlyAsync(key, Pat);
        Assert.Single(Keys(Pat));

        Clock.Advance(EnrolmentTicketService.Lifetime + TimeSpan.FromSeconds(1));
        await Tickets().PruneAsync();

        Assert.Empty(Keys(Pat));
        Assert.Equal(EnrolmentTicketStage.Failed, (await Tickets().AdvanceAsync(ticket, null, null, Address)).Stage);
    }

    [Fact]
    public async Task AnOrphanedPendingKeyIsDeletedButALegacyRowIsLeftAlone()
    {
        Seed(ctx =>
        {
            ctx.WebAuthnCredentials.Add(new WebAuthnCredential
            {
                Id = 90, UserId = Pat, CredentialId = "orphan", PublicKey = "pk", Name = "orphan", RegisteredById = Pat,
                CreatedAt = DateTime.UtcNow.AddHours(-1)
            });
            ctx.WebAuthnCredentials.Add(new WebAuthnCredential
            {
                Id = 91, UserId = Pat, CredentialId = "legacy", PublicKey = "pk", Name = "legacy",
                CreatedAt = DateTime.UtcNow.AddYears(-1)
            });
        });

        await Tickets().PruneAsync();

        Assert.Equal([91], Keys(Pat).Select(k => k.Id));
    }

    [Fact]
    public async Task ACompletedTicketIsSingleUse()
    {
        using var key = new SoftwareAuthenticator();
        var ticket = await TicketFor(Pat);

        Assert.Equal(EnrolmentTicketStage.Done, (await DriveTicketAsync(ticket, key, Pat)).Stage);

        Assert.Equal(EnrolmentTicketStage.Failed, (await Tickets().AdvanceAsync(ticket, null, null, Address)).Stage);
        Assert.Empty(TicketStore.Tickets);
    }

    [Fact]
    public async Task ATicketIsHeldOnlyAsItsHash()
    {
        var ticket = await TicketFor(Pat);

        Assert.DoesNotContain(ticket, TicketStore.Tickets.Keys);
        Assert.Contains(Tools.Security.HashTool.CreateSha256(ticket), TicketStore.Tickets.Keys);
        Assert.True(ticket.Length >= 40, "a ticket carries 256 bits");
    }

    [Fact]
    public async Task AnUnknownTicketFails()
    {
        Assert.Equal(EnrolmentTicketStage.Failed, (await Tickets().AdvanceAsync("never-issued", null, null, Address)).Stage);
        Assert.Equal(EnrolmentTicketStage.Failed, (await Tickets().AdvanceAsync(null, null, null, Address)).Stage);
    }
}
