using System.Linq;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using Tools.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T443, the console break-glass: <c>user resetSignIn</c> revokes every key of the account, ends its sessions and
/// issues an enrolment code, all recorded with the actor <c>console</c>, so the last administrator who lost their only
/// key (threat case 13) can enrol again.
/// </summary>
[TestSubject(typeof(SecurityKeyAccountService))]
public class ConsoleResetTest : SecurityKeyTestBase
{
    [Fact]
    public async Task TheResetRevokesEveryKeyEndsTheSessionsAndIssuesACode()
    {
        await EnrolAsync(Kim);
        await EnrolAsync(Kim);
        var before = Stored(Kim).LastPasswordChangeDate;
        Clock.Advance(System.TimeSpan.FromMinutes(5));

        var issued = await Accounts().ResetSignInAsync(Kim, SecurityKeyActor.Console, null);

        Assert.All(Keys(Kim), k => Assert.NotNull(k.RevokedAt));
        var user = Stored(Kim);
        Assert.Equal(SignInMethod.SecurityKey, user.SignInMethod);
        Assert.True(user.SecurityKeyEnrolmentRequired);
        Assert.NotEqual(before, user.LastPasswordChangeDate);
        Assert.Equal(SessionCutoff.EndingEverySessionAt(Clock.GetUtcNow().UtcDateTime), user.LastPasswordChangeDate);

        Assert.Equal(Kim, issued.UserId);
        Assert.Equal(SecurityKeyEnrolmentCodes.Length, issued.Code.Length);
        using var db = OpenContext();
        var link = Assert.Single(db.Links.Where(l => l.Type == SecurityKeyEnrolmentCodes.LinkType));
        Assert.Equal(HashTool.CreateSha256(issued.Code), link.KeyHash);
    }

    [Fact]
    public async Task EveryStepIsAnEventWhoseActorIsTheConsole()
    {
        await EnrolAsync(Kim);
        ClearEvents();

        await Accounts().ResetSignInAsync(Kim, SecurityKeyActor.Console, null);

        var events = EventsOf(Kim);
        Assert.Equal(
            new[] { SecurityKeyEventType.KeyRevoked, SecurityKeyEventType.ConsoleReset, SecurityKeyEventType.EnrolmentCodeIssued },
            events.Select(e => e.EventType));
        Assert.All(events, e =>
        {
            Assert.Equal(SecurityKeyActor.ConsoleName, e.Actor);
            Assert.Null(e.ActorUserId);
        });
    }

    [Fact]
    public async Task TheCodeOpensAnEnrolmentOnlySession()
    {
        await EnrolAsync(Kim);

        var issued = await Accounts().ResetSignInAsync(Kim, SecurityKeyActor.Console, null);

        Assert.NotNull(await SignIn().RedeemEnrolmentCodeAsync("kim", issued.Code, Address));
        Assert.True(Stored(Kim).SecurityKeyEnrolmentRequired);
    }

    [Fact]
    public async Task APasswordAccountKeepsItsMethodAndGetsACode()
    {
        var issued = await Accounts().ResetSignInAsync(Pat, SecurityKeyActor.Console, null);

        Assert.Equal(SignInMethod.Password, Stored(Pat).SignInMethod);
        Assert.True(Stored(Pat).SecurityKeyEnrolmentRequired);
        Assert.False(string.IsNullOrEmpty(issued.Code));
        Assert.Contains(SecurityKeyEventType.ConsoleReset, EventTypes(Pat));
    }

    [Fact]
    public async Task AFederatedAccountIsRefusedAndNothingChanges()
    {
        var broken = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            Accounts().ResetSignInAsync(Sam, SecurityKeyActor.Console, null));

        Assert.Equal(ISecurityKeyAccountService.FederatedAccountRule, broken.RuleName);
        Assert.False(Stored(Sam).SecurityKeyEnrolmentRequired);
        Assert.Empty(EventsOf(Sam));
    }

    [Fact]
    public async Task AnUnknownAccountIsNotFound() =>
        await Assert.ThrowsAsync<DataNotFoundException>(() =>
            Accounts().ResetSignInAsync(999, SecurityKeyActor.Console, null));
}
