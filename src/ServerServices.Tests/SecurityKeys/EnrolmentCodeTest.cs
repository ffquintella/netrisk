using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Interfaces;
using ServerServices.Security;
using ServerServices.Services;
using SyncContracts;
using Tools;
using Tools.Security;
using Xunit;
using ILogger = Serilog.ILogger;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T437: the enrolment code an administrator issues for an account that lost every key or never had one. 20 base32
/// characters, shown once, stored only as SHA-256 in a links row of its own type that is never pushed to the website;
/// single use, expiring after enrolmentCodeMinutes, throttled, compared in fixed time, and refused with one answer
/// whatever went wrong. Redeeming it opens an enrolment-only session because issuing it flagged the account.
/// </summary>
[TestSubject(typeof(SecurityKeyEnrolmentCodes))]
public class EnrolmentCodeTest : SecurityKeyTestBase
{
    private static readonly SecurityKeyActor AdaActor = new(Ada, "ada");

    private Task<Model.Authentication.SecurityKeys.SecurityKeyEnrolmentCodeIssued> IssueAsync(int userId = Pat) =>
        Accounts().IssueEnrolmentCodeAsync(userId, AdaActor, Address);

    private Link[] CodeLinks()
    {
        using var db = OpenContext();
        return db.Links.Where(l => l.Type == SecurityKeyEnrolmentCodes.LinkType).ToArray();
    }

    // --- issuing -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheCodeIsTwentyBase32CharactersStoredOnlyAsItsHash()
    {
        var issued = await IssueAsync();

        Assert.Equal(SecurityKeyEnrolmentCodes.Length, issued.Code.Length);
        Assert.All(issued.Code, c => Assert.Contains(c, RandomGenerator.Base32Alphabet));
        Assert.Equal(60, issued.ValidForMinutes);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime.AddMinutes(60), issued.ExpiresAtUtc);

        var link = Assert.Single(CodeLinks());
        Assert.Equal(HashTool.CreateSha256(issued.Code), link.KeyHash);
        Assert.DoesNotContain(issued.Code, Encoding.UTF8.GetString(link.Data!));
        Assert.DoesNotContain(issued.Code, link.KeyHash);
    }

    [Fact]
    public async Task IssuingFlagsTheAccountRecordsAnEventAndTellsTheUser()
    {
        var code = (await IssueAsync()).Code;

        Assert.True(Stored(Pat).SecurityKeyEnrolmentRequired);
        var issued = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.EnrolmentCodeIssued, issued.EventType);
        Assert.Equal(Ada, issued.ActorUserId);
        Assert.Contains(Email.NotificationSends, s => s.To == "pat@x.test" && s.Subject.Contains("enrolment code"));
        // The code is shown once, to the administrator; the e-mail only says one was issued.
        Assert.DoesNotContain(Email.NotificationSends, s => s.Html.Contains(code) || (s.Text ?? string.Empty).Contains(code));
    }

    [Fact]
    public async Task ReissuingWithdrawsTheEarlierCode()
    {
        var first = await IssueAsync();
        var second = await IssueAsync();

        Assert.Single(CodeLinks());
        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", first.Code, Address));
        Assert.NotNull(await SignIn().RedeemEnrolmentCodeAsync("pat", second.Code, Address));
    }

    [Fact]
    public async Task AnAdministratorCannotIssueACodeForTheirOwnAccount()
    {
        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => Accounts().IssueEnrolmentCodeAsync(Ada, AdaActor, Address));

        Assert.Equal(ISecurityKeyAccountService.OwnAccountRule, refused.RuleName);
        Assert.Empty(CodeLinks());
        Assert.False(Stored(Ada).SecurityKeyEnrolmentRequired);
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData("1440", 1440)]
    [InlineData("1", 5)] // clamped to the range, with a warning
    [InlineData("100000", 1440)]
    [InlineData("soon", 60)] // not a number: the default, and a startup problem
    public async Task TheLifetimeComesFromTheSettingWithinItsRange(string configured, int expected)
    {
        Settings[SecurityKeyPolicy.EnrolmentCodeMinutesKey] = configured;

        Assert.Equal(expected, (await IssueAsync()).ValidForMinutes);
    }

    [Fact]
    public void TheCodeTypeIsNeverPushedToTheWebsite() =>
        Assert.DoesNotContain(SecurityKeyEnrolmentCodes.LinkType, SyncLinkTypes.Pushed);

    [Fact]
    public async Task TheFastPushCarriesNoEnrolmentCode()
    {
        await IssueAsync();
        // The links table is cleaned against the real local clock; keep this code live under it.
        Seed(ctx => ctx.Links.Single(l => l.Type == SecurityKeyEnrolmentCodes.LinkType).ExpirationDate = DateTime.Now.AddDays(1));
        GetService<ILinksService>().CreateLinkKey(SyncLinkTypes.PasswordReset, DateTime.Now.AddDays(1), null);

        var payload = await new SyncPushBuilder(GetService<ILogger>(), GetService<IDalService>(),
            GetService<IFixRequestsService>(), GetService<ICommentsService>(), GetService<ITeamsService>(),
            GetService<IUsersService>(), GetService<IIncidentResponsePlansService>(), GetService<ILinksService>())
            .BuildFastAsync();

        Assert.Single(payload.Links, l => l.Type == SyncLinkTypes.PasswordReset);
        Assert.DoesNotContain(payload.Links, l => l.Type == SecurityKeyEnrolmentCodes.LinkType);
        Assert.Single(CodeLinks());
    }

    // --- redeeming ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACodeIsRedeemedOnceForAnEnrolmentOnlySession()
    {
        var issued = await IssueAsync();
        ClearEvents();

        var grant = await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address);

        Assert.Equal(Pat, grant!.User.Value);
        Assert.True(grant.MustEnrol);
        Assert.Empty(CodeLinks());
        Assert.Equal([SecurityKeyEventType.EnrolmentCodeRedeemed], EventTypes(Pat));

        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
        Assert.Equal(SecurityKeyEventType.EnrolmentCodeRefused, EventTypes(Pat).Last());
    }

    [Fact]
    public async Task ACodeIsAcceptedAsAPersonTypesIt()
    {
        var issued = await IssueAsync();
        var typed = string.Join("-", issued.Code.Chunk(5).Select(c => new string(c))).ToLowerInvariant();

        Assert.NotNull(await SignIn().RedeemEnrolmentCodeAsync("pat", typed, Address));
    }

    [Fact]
    public async Task AnExpiredCodeIsRefusedAndRemoved()
    {
        Settings[SecurityKeyPolicy.EnrolmentCodeMinutesKey] = "5";
        var issued = await IssueAsync();
        ClearEvents();

        Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
        Assert.Empty(CodeLinks());
        Assert.Equal("expired", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task EveryFailureIsTheSameAnswer()
    {
        var issued = await IssueAsync();
        await IssueAsync(Bob);
        Seed(ctx => ctx.Users.Find(Bob)!.Enabled = false);
        ClearEvents();

        var answers = new[]
        {
            await SignIn().RedeemEnrolmentCodeAsync("nobody", issued.Code, Address),
            await SignIn().RedeemEnrolmentCodeAsync("sam", issued.Code, Address),
            await SignIn().RedeemEnrolmentCodeAsync("pat", RandomGenerator.RandomBase32(20), Address),
            await SignIn().RedeemEnrolmentCodeAsync("pat", "not a code", Address),
            await SignIn().RedeemEnrolmentCodeAsync("pat", null, Address),
            await SignIn().RedeemEnrolmentCodeAsync("bob", issued.Code, Address),
            await SignIn().RedeemEnrolmentCodeAsync(null, issued.Code, Address)
        };

        Assert.All(answers, Assert.Null);
        // The cause is recorded for the accounts that exist, never returned.
        Assert.Equal(["wrong code", "wrong code", "wrong code"], EventsOf(Pat).Select(e => e.Detail));
        Assert.Contains("gate refused: Disabled", Assert.Single(EventsOf(Bob)).Detail);
        Assert.Equal(2, CodeLinks().Length);
    }

    [Fact]
    public async Task ADisabledAccountKeepsItsCodeForAfterItIsFixed()
    {
        var issued = await IssueAsync();
        Seed(ctx => ctx.Users.Find(Pat)!.Enabled = false);

        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
        Seed(ctx => ctx.Users.Find(Pat)!.Enabled = true);

        Assert.NotNull(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
    }

    [Fact]
    public async Task GuessingIsThrottledAndAThrottledAccountDoesNotSpendItsCode()
    {
        var issued = await IssueAsync();

        for (var i = 0; i < 5; i++)
            Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", RandomGenerator.RandomBase32(20), Address));

        Assert.True(Attempts.Check("pat", Address).IsLockedOut);
        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
        Assert.Single(CodeLinks());

        Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.NotNull(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
    }

    [Fact]
    public async Task AnUnknownLoginCountsAgainstTheThrottleToo()
    {
        for (var i = 0; i < 5; i++) await SignIn().RedeemEnrolmentCodeAsync("nobody", RandomGenerator.RandomBase32(20), Address);

        Assert.True(Attempts.Check("nobody", Address).IsLockedOut);
    }

    // --- a code outliving the requirement (review finding 1) --------------------------------------------------------
    // The code never signs anybody in without leaving the session enrolment-only. A code still in the table after the
    // account stopped having to enrol would buy a full session with no key, so every operation that ends the
    // requirement withdraws the account's codes, and redemption refuses an account that no longer has to enrol.

    /// <summary>[R] Confirming a key withdraws an unused code; redeeming it afterwards buys nothing.</summary>
    [Fact]
    public async Task AKeyConfirmedWithACodeOutstandingWithdrawsTheCode()
    {
        var issued = await IssueAsync();

        await EnrolAsync(Pat);

        Assert.False(Stored(Pat).SecurityKeyEnrolmentRequired);
        Assert.Empty(CodeLinks());
        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
    }

    /// <summary>[R] An administrator lifting the requirement withdraws the code it came with.</summary>
    [Fact]
    public async Task LiftingTheRequirementWithdrawsTheCode()
    {
        var issued = await IssueAsync();

        await Accounts().SetEnrolmentRequiredAsync(Pat, false, AdaActor, Address);

        Assert.False(Stored(Pat).SecurityKeyEnrolmentRequired);
        Assert.Empty(CodeLinks());
        Assert.Contains("1 enrolment code(s) withdrawn",
            EventsOf(Pat).Single(e => e.EventType == SecurityKeyEventType.EnrolmentRequiredCleared).Detail);
        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
    }

    /// <summary>[R] Returning an account to its password withdraws a code issued while it was on keys.</summary>
    [Fact]
    public async Task ReturningToAPasswordWithdrawsTheCode()
    {
        await EnrolAsync(Pat);
        var issued = await IssueAsync();
        // The reset link this operation creates cleans the links table against the real local clock; keep the code live
        // under it, so only the withdrawal can remove it.
        Seed(ctx => ctx.Links.Single(l => l.Type == SecurityKeyEnrolmentCodes.LinkType).ExpirationDate = DateTime.Now.AddDays(1));

        await Accounts().ReturnToPasswordAsync(Pat, AdaActor, Address);

        Assert.Empty(CodeLinks());
        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));
    }

    /// <summary>The console reset keeps exactly its own new code: an earlier one is withdrawn, the new one works.</summary>
    [Fact]
    public async Task TheConsoleResetKeepsOnlyItsOwnCode()
    {
        var earlier = await IssueAsync();

        var reset = await Accounts().ResetSignInAsync(Pat, SecurityKeyActor.Console, null);

        Assert.Equal(HashTool.CreateSha256(reset.Code), Assert.Single(CodeLinks()).KeyHash);
        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", earlier.Code, Address));
        Assert.True((await SignIn().RedeemEnrolmentCodeAsync("pat", reset.Code, Address))!.MustEnrol);
    }

    /// <summary>
    /// [R] However the requirement went away, a code for an account that no longer has to enrol is refused like a
    /// wrong one, and spent: it never buys an unmarked session.
    /// </summary>
    [Fact]
    public async Task ACodeForAnAccountThatNoLongerHasToEnrolIsRefusedAndSpent()
    {
        var issued = await IssueAsync();
        Seed(ctx => ctx.Users.Find(Pat)!.SecurityKeyEnrolmentRequired = false);
        ClearEvents();

        Assert.Null(await SignIn().RedeemEnrolmentCodeAsync("pat", issued.Code, Address));

        Assert.Empty(CodeLinks());
        var refused = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.EnrolmentCodeRefused, refused.EventType);
        Assert.Equal("the account no longer has to enrol", refused.Detail);
    }

    // --- the code helpers --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABCDEFGHIJKLMNOPQRS")] // 19
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")] // 21
    [InlineData("ABCDEFGHIJKLMNOPQRS1")] // 1 is not base32
    [InlineData("ABCDEFGHIJKLMNOPQRS0")]
    public void ShapesThatCannotBeACodeNormalizeToNothing(string? code) =>
        Assert.Null(SecurityKeyEnrolmentCodes.Normalize(code));

    [Fact]
    public void GeneratedCodesDiffer() =>
        Assert.Equal(50, Enumerable.Range(0, 50).Select(_ => SecurityKeyEnrolmentCodes.Generate()).Distinct().Count());

    [Fact]
    public void HashesAreComparedWhole()
    {
        var hash = SecurityKeyEnrolmentCodes.Hash("ABCDEFGHIJKLMNOPQRST");

        Assert.True(SecurityKeyEnrolmentCodes.HashesMatch(hash, SecurityKeyEnrolmentCodes.Hash("ABCDEFGHIJKLMNOPQRST")));
        Assert.False(SecurityKeyEnrolmentCodes.HashesMatch(hash, SecurityKeyEnrolmentCodes.Hash("ABCDEFGHIJKLMNOPQRSU")));
        Assert.False(SecurityKeyEnrolmentCodes.HashesMatch(hash, hash[..^1]));
    }
}
