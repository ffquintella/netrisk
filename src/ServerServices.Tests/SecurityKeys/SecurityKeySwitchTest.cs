using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T434, D6: confirming a Password account's first key switches it in one save. The method becomes SecurityKey, the
/// password is overwritten with 32 random bytes (no bcrypt hash: nothing verifies), the enrolment flag is cleared,
/// last_password_change_date is set, events are written, the user is e-mailed, and no hash reaches the audit trail.
/// An additional key only confirms.
/// </summary>
[TestSubject(typeof(SecurityKeyAccountService))]
public class SecurityKeySwitchTest : SecurityKeyTestBase
{
    [Fact]
    public async Task TheFirstKeySwitchesTheAccountAndDestroysThePassword()
    {
        var before = Stored(Pat).Password;
        Assert.True(BCrypt.Net.BCrypt.Verify(Password, Encoding.UTF8.GetString(before)));
        Seed(ctx => ctx.Users.Single(u => u.Value == Pat).SecurityKeyEnrolmentRequired = true);
        var pendingRow = await RegisterPendingAsync(Pat);
        var saves = SaveChangesCount;

        var outcome = await Accounts().ConfirmKeyAsync(pendingRow, new SecurityKeyActor(Pat, "pat"), null, Address);

        // One save: the key, the switch, the flag and their events commit together or not at all.
        Assert.Equal(saves + 1, SaveChangesCount);
        Assert.True(outcome.Switched);
        Assert.True(outcome.FlagCleared);

        var after = Stored(Pat);
        Assert.Equal(SignInMethod.SecurityKey, after.SignInMethod);
        Assert.False(after.SecurityKeyEnrolmentRequired);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, after.LastPasswordChangeDate);
        Assert.Equal(32, after.Password.Length);
        Assert.NotEqual(before, after.Password);
        Assert.False(GetService<IUsersService>().VerifyPassword(after, Password));

        Assert.Equal(
            [
                SecurityKeyEventType.KeyRegistered, SecurityKeyEventType.KeyConfirmed, SecurityKeyEventType.MethodChanged,
                SecurityKeyEventType.EnrolmentRequiredCleared
            ],
            EventTypes(Pat));
        Assert.Contains("password was destroyed", EventsOf(Pat).Single(e => e.EventType == SecurityKeyEventType.MethodChanged).Detail);
    }

    /// <summary>Registers a key and answers its confirmation assertion, leaving the account change to the caller.</summary>
    private async Task<int> RegisterPendingAsync(int userId)
    {
        using var key = new SoftwareAuthenticator();
        var service = WebAuthn();
        var options = await service.BeginRegistrationAsync(userId, new SecurityKeyActor(userId, "self"), "test key");
        var registered = await service.CompleteRegistrationAsync(options.CeremonyId, key.Register(options.OptionsJson));
        var confirm = await service.BeginConfirmationAssertionAsync(registered.Credential!.Id);
        Assert.True((await service.CompleteAssertionAsync(confirm.CeremonyId, key.Assert(confirm.OptionsJson, userId))).Success);
        return registered.Credential.Id;
    }

    [Fact]
    public async Task TheSwitchLeavesNoHashInTheAuditTrail()
    {
        var before = Stored(Pat).Password;

        await EnrolAsync(Pat);

        var after = Stored(Pat).Password;
        using var db = OpenContext();
        var audits = db.Audits.Where(a => a.TableName == nameof(User)).ToList();
        Assert.Contains(audits, a => a.Type == "Update" && a.AffectedColumns!.Contains(nameof(User.Password)));
        foreach (var values in audits.SelectMany(a => new[] { a.OldValues, a.NewValues }).Where(v => v != null))
        {
            Assert.DoesNotContain("\"Password\"", values);
            Assert.DoesNotContain(Convert.ToBase64String(before)[..24], values);
            Assert.DoesNotContain(Convert.ToBase64String(after)[..24], values);
            Assert.DoesNotContain("$2a$", values);
            Assert.DoesNotContain("$2b$", values);
        }
    }

    [Fact]
    public async Task TheUserIsToldOnceInTheirLanguage()
    {
        await EnrolAsync(Pat);
        await EnrolAsync(Bob);

        var pat = Assert.Single(Email.NotificationSends, s => s.To == "pat@x.test");
        Assert.Contains("now signs in with a security key", pat.Subject);
        Assert.Contains("test key", pat.Html);
        var bob = Assert.Single(Email.NotificationSends, s => s.To == "bob@x.test");
        Assert.Contains("chave de segurança", bob.Subject);
    }

    [Fact]
    public async Task AnAdditionalKeyOnlyConfirms()
    {
        await EnrolAsync(Pat);
        var first = Stored(Pat);
        ClearEvents();
        Email.NotificationSends.Clear();
        Clock.Advance(TimeSpan.FromMinutes(5));

        await EnrolAsync(Pat);

        var second = Stored(Pat);
        Assert.Equal(first.Password, second.Password);
        Assert.Equal(first.LastPasswordChangeDate, second.LastPasswordChangeDate);
        Assert.Equal([SecurityKeyEventType.KeyRegistered, SecurityKeyEventType.KeyConfirmed], EventTypes(Pat));
        Assert.Empty(Email.NotificationSends);
        Assert.Equal(2, Keys(Pat).Count(k => k.ConfirmedAt != null));
    }

    [Fact]
    public async Task AnOnBehalfConfirmationSwitchesTheAccountAndTellsItsOwner()
    {
        await EnrolAsync(Pat, requesterId: Ada);

        Assert.Equal(SignInMethod.SecurityKey, Stored(Pat).SignInMethod);
        var confirmed = EventsOf(Pat).Single(e => e.EventType == SecurityKeyEventType.KeyConfirmed);
        Assert.Equal(Ada, confirmed.ActorUserId);
        Assert.Equal(SecurityKeyEventType.KeyRegisteredOnBehalf, EventTypes(Pat)[0]);
        Assert.Contains(Email.NotificationSends, s => s.To == "pat@x.test" && s.Subject.Contains("registered for you"));
        Assert.Contains(Email.NotificationSends, s => s.To == "pat@x.test" && s.Subject.Contains("now signs in"));
    }

    [Fact]
    public async Task AFailedMailDoesNotUndoTheSwitch()
    {
        Email.FailSends = true;

        await EnrolAsync(Pat);

        Assert.Equal(SignInMethod.SecurityKey, Stored(Pat).SignInMethod);
    }

    [Fact]
    public async Task ConfirmingAKeyThatIsNotPendingIsNotFound()
    {
        var (_, row) = await EnrolAsync(Pat);

        await Assert.ThrowsAsync<Model.Exceptions.DataNotFoundException>(() =>
            Accounts().ConfirmKeyAsync(row, new SecurityKeyActor(Pat, "pat"), null, Address));
    }
}
