using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Model.Exceptions;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// S60 part 1 on the real services over an in-memory store: the sign-in gate's must-enrol rule (T432, T438), the
/// administrator's enrolment flag and the <c>security_key_events</c> row it writes (T438), the event writer part 2 reuses,
/// and the decoy comparison a refused key-account password still pays (T435).
/// </summary>
[TestSubject(typeof(SignInGate))]
public class SecurityKeySignInStateTest : InMemoryServiceTestBase
{
    private const int AdminRole = 20, PlainRole = 21;

    public SecurityKeySignInStateTest()
    {
        Seed(ctx =>
        {
            ctx.Roles.Add(new Role { Value = AdminRole, Name = "administrators", Admin = true });
            ctx.Roles.Add(new Role { Value = PlainRole, Name = "analysts" });
            ctx.Users.AddRange(
                NewUser(1, "pat"),
                NewUser(2, "adm", u => u.Admin = true),
                NewUser(3, "rad", u => u.RoleId = AdminRole),
                NewUser(4, "kay", u => u.SignInMethod = SignInMethod.SecurityKey),
                NewUser(5, "pen", u => u.SignInMethod = SignInMethod.SecurityKey),
                NewUser(6, "fla", u => u.SecurityKeyEnrolmentRequired = true),
                NewUser(7, "sam", u => { u.Type = "SAML"; u.SecurityKeyEnrolmentRequired = true; }),
                NewUser(8, "nok", u => u.SignInMethod = SignInMethod.SecurityKey),
                NewUser(9, "sad", u => { u.Type = "saml"; u.Admin = true; }));
            ctx.WebAuthnCredentials.AddRange(
                Key(1, 4, confirmed: true, revoked: false),
                Key(2, 5, confirmed: false, revoked: false),
                Key(3, 5, confirmed: true, revoked: true));
        });
    }

    private static User NewUser(int id, string login, Action<User>? shape = null)
    {
        var user = new User
        {
            Value = id, Login = login, Name = login, Email = $"{login}@x.test", Type = "local", Enabled = true,
            RoleId = PlainRole, Lang = "en", Password = Encoding.UTF8.GetBytes("hash")
        };
        shape?.Invoke(user);
        return user;
    }

    private static WebAuthnCredential Key(int id, int userId, bool confirmed, bool revoked) => new()
    {
        Id = id, UserId = userId, CredentialId = $"cred-{id}", PublicKey = "pk", Name = $"key {id}",
        CreatedAt = DateTime.UtcNow, ConfirmedAt = confirmed ? DateTime.UtcNow : null,
        RevokedAt = revoked ? DateTime.UtcNow : null
    };

    private User Stored(int id)
    {
        using var db = OpenContext();
        return db.Users.Single(u => u.Value == id);
    }

    private SignInGate Gate(string? policy) =>
        new(GetService<IDalService>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { [SignInGate.RequireHardwareFactorForAdminsKey] = policy }).Build(),
            Substitute.For<ILoginAttemptTracker>());

    // --- must enrol (S60 "Account states") --------------------------------------------------------------------------

    [Theory]
    [InlineData(1, null, false)] // a Password account
    [InlineData(2, null, false)] // an administrator while the policy is off
    [InlineData(2, "true", true)] // ... and while it is on
    [InlineData(2, " True ", true)]
    [InlineData(2, "yes", false)] // not a boolean: off, as WebAuthnService reads it
    [InlineData(3, "true", true)] // an administrator through the role
    [InlineData(1, "true", false)] // the policy reaches administrators only
    [InlineData(4, "true", false)] // a key account with a confirmed key
    [InlineData(5, null, true)] // only a pending key and a revoked one
    [InlineData(8, null, true)] // no key at all
    [InlineData(6, null, true)] // the stored flag
    [InlineData(7, "true", true)] // federated: its own flag makes it enrol, as its second factor (T495)
    [InlineData(9, "true", false)] // federated: the administrators' policy is about replacing a password (T495)
    public async Task MustEnrolFollowsTheAccountStateTable(int userId, string? policy, bool expected)
    {
        Assert.Equal(expected, await Gate(policy).MustEnrolAsync(Stored(userId)));
    }

    [Fact]
    public async Task ARefusedAccountIsNeverAlsoMarked()
    {
        var gate = Gate("true");
        var disabled = Stored(2);
        disabled.Enabled = false;

        var decision = await gate.EvaluateAsync(disabled, SignInPath.Session);

        Assert.Equal(SignInRefusal.Disabled, decision.Refusal);
        Assert.False(decision.MustEnrol);
        Assert.False(decision.Allowed);
    }

    [Fact]
    public void TheThrottleIsTheTrackersThroughTheGate()
    {
        var tracker = Substitute.For<ILoginAttemptTracker>();
        tracker.Check("pat", "10.0.0.1").Returns(new LoginAttemptState(true, TimeSpan.FromMinutes(1), 3));
        var gate = new SignInGate(GetService<IDalService>(), new ConfigurationBuilder().Build(), tracker);

        Assert.True(gate.CheckAttempt("pat", "10.0.0.1").IsLockedOut);
        gate.RecordFailure("pat", "10.0.0.1");
        gate.RecordSuccess("pat", "10.0.0.1");

        tracker.Received(1).RegisterFailure("pat", "10.0.0.1");
        tracker.Received(1).RegisterSuccess("pat", "10.0.0.1");
    }

    // --- the administrator's enrolment flag (T438) ---------------------------------------------------------------

    private ISecurityKeyAccountService Accounts() => GetService<ISecurityKeyAccountService>();

    private List<SecurityKeyEvent> Events()
    {
        using var db = OpenContext();
        return db.SecurityKeyEvents.OrderBy(e => e.Id).ToList();
    }

    [Fact]
    public async Task SettingAndClearingTheFlagWritesAnEventNamingTheActor()
    {
        var actor = SecurityKeyActor.ForUser(Stored(2));

        var set = await Accounts().SetEnrolmentRequiredAsync(1, true, actor, "10.0.0.9");
        Assert.True(set.Changed);
        Assert.True(set.EnrolmentRequired);
        Assert.True(Stored(1).SecurityKeyEnrolmentRequired);

        var cleared = await Accounts().SetEnrolmentRequiredAsync(1, false, actor, "10.0.0.9");
        Assert.True(cleared.Changed);
        Assert.False(Stored(1).SecurityKeyEnrolmentRequired);

        var events = Events();
        Assert.Equal([SecurityKeyEventType.EnrolmentRequiredSet, SecurityKeyEventType.EnrolmentRequiredCleared],
            events.Select(e => e.EventType));
        Assert.All(events, e =>
        {
            Assert.Equal(1, e.UserId);
            Assert.Equal(2, e.ActorUserId);
            Assert.Equal("adm", e.Actor);
            Assert.Equal("10.0.0.9", e.ClientAddress);
            Assert.Null(e.CredentialId);
        });
    }

    [Fact]
    public async Task AnUnchangedFlagWritesNothing()
    {
        var state = await Accounts().SetEnrolmentRequiredAsync(6, true, SecurityKeyActor.ForUser(Stored(2)), null);

        Assert.False(state.Changed);
        Assert.True(state.EnrolmentRequired);
        Assert.Empty(Events());
    }

    /// <summary>
    /// T495 replaces D9's refusal: a federated account's key is the second factor of its SAML sign-in, so an administrator
    /// may require one and lift the requirement, recorded like any other account's.
    /// </summary>
    [Fact]
    public async Task AFederatedAccountsRequirementIsClearedAndRecordedLikeAnyOther()
    {
        var state = await Accounts().SetEnrolmentRequiredAsync(7, false, SecurityKeyActor.ForUser(Stored(2)), null);

        Assert.True(state.Changed);
        Assert.False(Stored(7).SecurityKeyEnrolmentRequired);
        Assert.Equal(SecurityKeyEventType.EnrolmentRequiredCleared, Assert.Single(Events()).EventType);
    }

    [Fact]
    public async Task AnAdministratorCannotRequireItOfTheirOwnAccountButMayClearIt()
    {
        var self = SecurityKeyActor.ForUser(Stored(6));

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Accounts().SetEnrolmentRequiredAsync(2, true, SecurityKeyActor.ForUser(Stored(2)), null));
        Assert.Equal(ISecurityKeyAccountService.OwnAccountRule, refused.RuleName);
        Assert.False(Stored(2).SecurityKeyEnrolmentRequired);

        Assert.True((await Accounts().SetEnrolmentRequiredAsync(6, false, self, null)).Changed);
    }

    [Fact]
    public async Task AnUnknownUserIsNotFound()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Accounts().SetEnrolmentRequiredAsync(404, true, SecurityKeyActor.Console, null));
        Assert.Empty(Events());
    }

    // --- the event writer part 2 reuses --------------------------------------------------------------------------

    [Fact]
    public async Task TheWriterPersistsOneRowAndBoundsItsText()
    {
        var writer = GetService<ISecurityKeyEventWriter>();

        var row = await writer.WriteAsync(SecurityKeyEventType.SignInRefused, 4, new SecurityKeyActor(null, new string('a', 90)),
            credentialId: 1, clientAddress: new string('9', 80), detail: new string('d', 600));

        var stored = Assert.Single(Events());
        Assert.Equal(row.Id, stored.Id);
        Assert.Equal(SecurityKeyEventType.SignInRefused, stored.EventType);
        Assert.Equal(4, stored.UserId);
        Assert.Equal(1, stored.CredentialId);
        Assert.Equal(SecurityKeyEventWriter.ActorMaxLength, stored.Actor.Length);
        Assert.Equal(SecurityKeyEventWriter.ClientAddressMaxLength, stored.ClientAddress!.Length);
        Assert.Equal(SecurityKeyEventWriter.DetailMaxLength, stored.Detail!.Length);
        Assert.Equal(DateTimeKind.Utc, row.CreatedAt.Kind);
    }

    [Fact]
    public void AnActorWithNoNameIsRecordedAsTheSystem()
    {
        var row = SecurityKeyEventWriter.Build(SecurityKeyEventType.ConsoleReset, 1, new SecurityKeyActor(null, " "),
            null, null, null);

        Assert.Equal(SecurityKeyActor.SystemName, row.Actor);
        Assert.Equal(SecurityKeyActor.ConsoleName, SecurityKeyActor.Console.Name);
        Assert.Null(SecurityKeyActor.Console.UserId);
    }

    // --- the decoy comparison (T435, threat case 3) ----------------------------------------------------------------

    [Theory]
    [InlineData("$2a$15$abcdefghijklmnopqrstuuJ1lcbDj6uKk3fSJbX1V3ZcOmB0hT0Pa", true)]
    [InlineData("$2b$04$abcdefghijklmnopqrstuuJ1lcbDj6uKk3fSJbX1V3ZcOmB0hT0Pa", true)]
    [InlineData("", false)]
    [InlineData("hash", false)]
    [InlineData(null, false)]
    public void TheDecoyRecognisesABcryptHashByShape(string? value, bool expected)
    {
        Assert.Equal(expected, PasswordComparisonDecoy.IsBcryptHash(value));
    }

    /// <summary>Whatever the stored value — a hash, garbage, nothing — the comparison runs and never throws or grants.</summary>
    [Fact]
    public void TheDecoySpendsAComparisonWhateverIsStored()
    {
        var stored = Encoding.UTF8.GetBytes(BCrypt.Net.BCrypt.HashPassword("pw", 4));

        PasswordComparisonDecoy.Spend(stored, "pw");
        PasswordComparisonDecoy.Spend(Encoding.UTF8.GetBytes("$2a$99$" + new string('x', 53)), "pw");
        PasswordComparisonDecoy.Spend(null, "pw");
        PasswordComparisonDecoy.Spend([], "pw");
    }
}
