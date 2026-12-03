using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;
using ServerServices.Auth;
using ServerServices.Security;
using Tools.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T432: the usernameless key sign-in. A started request holds a PKCE challenge and a checked redirect; a verified
/// assertion that passes the gate mints a 60-second, single-use code bound to both; the exchange needs the verifier and
/// the same redirect, and asks the gate again. Every refusal is the same answer; its cause is in security_key_events.
/// </summary>
[TestSubject(typeof(KeySignInService))]
public class KeySignInCodeFlowTest : SecurityKeyTestBase
{
    private const string Redirect = "http://127.0.0.1:50123/callback";

    private sealed record Attempt(string RequestId, string Verifier, KeySignInStep Step)
    {
        public string? Code => Step.RedirectTo == null
            ? null
            : Uri.UnescapeDataString(Step.RedirectTo[(Step.RedirectTo.IndexOf("code=", StringComparison.Ordinal) + 5)..]);
    }

    private async Task<Attempt> AssertAsync(SoftwareAuthenticator key, int userId, string redirect = Redirect,
        uint? signCount = null, bool userVerified = true)
    {
        var service = SignIn();
        var verifier = KeySignInPkce.CreateVerifier();
        var started = service.Start(KeySignInPkce.ChallengeFor(verifier), redirect);
        var options = await service.GetOptionsAsync(started.RequestId, Address);
        Assert.True(options.Ok);

        var step = await service.AssertAsync(started.RequestId,
            key.Assert(options.OptionsJson!, userId, userVerified, signCount), Address);
        return new Attempt(started.RequestId, verifier, step);
    }

    private static void AssertUniformRefusal(KeySignInStep step)
    {
        Assert.Equal(KeySignInStep.Refused, step);
        Assert.Null(step.OptionsJson);
        Assert.Null(step.RedirectTo);
    }

    // --- the happy path ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AVerifiedKeyGetsACodeThatTheVerifierExchangesForTheAccount()
    {
        var (key, row) = await EnrolAsync(Pat);
        ClearEvents();

        var attempt = await AssertAsync(key, Pat);

        Assert.True(attempt.Step.Ok);
        Assert.StartsWith(Redirect + "?code=", attempt.Step.RedirectTo);
        var grant = await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address);

        Assert.NotNull(grant);
        Assert.Equal(Pat, grant!.User.Value);
        Assert.False(grant.MustEnrol);
        var succeeded = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.SignInSucceeded, succeeded.EventType);
        Assert.Equal(row, succeeded.CredentialId);
    }

    [Fact]
    public async Task ARedirectWithAQueryGetsTheCodeAppended()
    {
        var (key, _) = await EnrolAsync(Pat);

        var attempt = await AssertAsync(key, Pat, Redirect + "?state=abc");

        Assert.StartsWith(Redirect + "?state=abc&code=", attempt.Step.RedirectTo);
    }

    [Fact]
    public async Task NoRandomIdIsHeldInTheClear()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = SignIn();
        var started = service.Start(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect);

        Assert.DoesNotContain(started.RequestId, SignInStore.Requests.Keys);
        Assert.Contains(HashTool.CreateSha256(started.RequestId), SignInStore.Requests.Keys);

        var attempt = await AssertAsync(key, Pat);
        Assert.DoesNotContain(attempt.Code!, SignInStore.Codes.Keys);
        Assert.Contains(HashTool.CreateSha256(attempt.Code!), SignInStore.Codes.Keys);
        Assert.True(attempt.Code!.Length >= 40, "the code carries 256 bits");
    }

    // --- the code ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheCodeIsSingleUse()
    {
        var (key, _) = await EnrolAsync(Pat);
        var attempt = await AssertAsync(key, Pat);

        Assert.NotNull(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address));
        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address));
    }

    [Fact]
    public async Task TheCodeExpiresAfterSixtySeconds()
    {
        var (key, _) = await EnrolAsync(Pat);
        var early = await AssertAsync(key, Pat);
        var late = await AssertAsync(key, Pat);

        Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.NotNull(await SignIn().ExchangeAsync(early.Code, early.Verifier, Redirect, Address));

        Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(await SignIn().ExchangeAsync(late.Code, late.Verifier, Redirect, Address));
    }

    [Fact]
    public async Task AWrongVerifierIsRefusedAndBurnsTheCode()
    {
        var (key, _) = await EnrolAsync(Pat);
        var attempt = await AssertAsync(key, Pat);
        ClearEvents();

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, KeySignInPkce.CreateVerifier(), Redirect, Address));
        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address));

        var refused = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.SignInRefused, refused.EventType);
        Assert.Contains("wrong verifier", refused.Detail);
    }

    [Fact]
    public async Task AnotherRedirectIsRefused()
    {
        var (key, _) = await EnrolAsync(Pat);
        var attempt = await AssertAsync(key, Pat);
        ClearEvents();

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, "http://127.0.0.1:50124/callback",
            Address));

        Assert.Contains("redirect mismatch", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task AnUnknownOrOversizedCodeIsRefused()
    {
        Assert.Null(await SignIn().ExchangeAsync("never-issued", KeySignInPkce.CreateVerifier(), Redirect, Address));
        Assert.Null(await SignIn().ExchangeAsync(new string('a', 500), KeySignInPkce.CreateVerifier(), Redirect, Address));
        Assert.Null(await SignIn().ExchangeAsync(null, null, null, Address));
    }

    [Fact]
    public async Task TheGateIsAskedAgainAtTheExchange()
    {
        var (key, _) = await EnrolAsync(Pat);
        var attempt = await AssertAsync(key, Pat);
        Seed(ctx => ctx.Users.Single(u => u.Value == Pat).Enabled = false);
        ClearEvents();

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address));

        Assert.Contains("gate refused: Disabled", Assert.Single(EventsOf(Pat)).Detail);
    }

    /// <summary>
    /// [R] Review finding 5: a key revoked in the code's 60 seconds buys no session. The account still has another key,
    /// so the gate alone would allow it; the asserting credential is read again at the exchange.
    /// </summary>
    [Fact]
    public async Task AKeyRevokedBeforeTheExchangeBuysNoSession()
    {
        var (key, row) = await EnrolAsync(Pat);
        await EnrolAsync(Pat);
        var attempt = await AssertAsync(key, Pat);
        await Accounts().RevokeKeyAsync(row, new SecurityKeyActor(Ada, "ada"), Address);
        ClearEvents();

        Assert.Null(await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address));

        var refused = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.SignInRefused, refused.EventType);
        Assert.Equal(row, refused.CredentialId);
        Assert.Contains("the key is no longer live", refused.Detail);
    }

    // --- the start ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain-not-s256")]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP==")]
    public void ABadChallengeIsRefusedBeforeAnyCeremony(string? challenge)
    {
        var refused = Assert.Throws<InvalidParameterException>(() => SignIn().Start(challenge, Redirect));

        Assert.Equal("codeChallenge", refused.ParameterName);
        Assert.Empty(SignInStore.Requests);
    }

    [Fact]
    public void ABadRedirectIsRefusedBeforeAnyCeremony()
    {
        var challenge = KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier());

        var refused = Assert.Throws<InvalidParameterException>(() => SignIn().Start(challenge, "https://evil.example/cb"));

        Assert.Equal("redirectUri", refused.ParameterName);
        Assert.Empty(SignInStore.Requests);
    }

    [Fact]
    public async Task ARequestExpiresAfterFiveMinutesAndAnUnknownOneGetsNoOptions()
    {
        var service = SignIn();
        var started = service.Start(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect);

        Clock.Advance(KeySignInService.RequestLifetime + TimeSpan.FromSeconds(1));

        AssertUniformRefusal(await service.GetOptionsAsync(started.RequestId, Address));
        AssertUniformRefusal(await service.GetOptionsAsync("never-issued", Address));
    }

    // --- refusals ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APendingKeyIsRefusedUniformlyWithTheCauseRecorded()
    {
        using var key = new SoftwareAuthenticator();
        var service = WebAuthn();
        var options = await service.BeginRegistrationAsync(Pat, new SecurityKeyActor(Pat, "pat"));
        Assert.True((await service.CompleteRegistrationAsync(options.CeremonyId, key.Register(options.OptionsJson))).Success);
        ClearEvents();

        var attempt = await AssertAsync(key, Pat);

        AssertUniformRefusal(attempt.Step);
        var refused = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.SignInRefused, refused.EventType);
        Assert.Contains("PendingCredential", refused.Detail);
    }

    [Fact]
    public async Task AKeyOfAnAccountThatSignsInWithAPasswordIsRefused()
    {
        var (key, _) = await EnrolAsync(Pat);
        Seed(ctx => ctx.Users.Single(u => u.Value == Pat).SignInMethod = SignInMethod.Password);
        ClearEvents();

        var attempt = await AssertAsync(key, Pat);

        AssertUniformRefusal(attempt.Step);
        Assert.Contains("gate refused: WrongMethod", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task ADisabledOrLockedAccountIsRefusedUniformly()
    {
        var (key, _) = await EnrolAsync(Pat);
        Seed(ctx => ctx.Users.Single(u => u.Value == Pat).Lockout = 1);
        ClearEvents();

        var attempt = await AssertAsync(key, Pat);

        AssertUniformRefusal(attempt.Step);
        Assert.Contains("gate refused: LockedOut", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task AnUnverifiedUserIsRefusedUniformly()
    {
        var (key, _) = await EnrolAsync(Pat);
        ClearEvents();

        var attempt = await AssertAsync(key, Pat, userVerified: false);

        AssertUniformRefusal(attempt.Step);
        Assert.Contains("UserNotVerified", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task ACounterRegressionIsRefusedAndRecordedAsAPossibleClone()
    {
        var (key, _) = await EnrolAsync(Pat);
        var stored = (uint)Keys(Pat).Single().SignCount;
        ClearEvents();

        var attempt = await AssertAsync(key, Pat, signCount: stored);

        AssertUniformRefusal(attempt.Step);
        Assert.Equal([SecurityKeyEventType.PossibleClone, SecurityKeyEventType.SignInRefused], EventTypes(Pat));
    }

    [Fact]
    public async Task AnUnknownKeyIsRefusedAndRecordedWithoutAnAccount()
    {
        using var stranger = new SoftwareAuthenticator();
        ClearEvents();

        var attempt = await AssertAsync(stranger, Pat);

        AssertUniformRefusal(attempt.Step);
        var refused = Assert.Single(EventsOf());
        Assert.Null(refused.UserId);
        Assert.Contains("UnknownCredential", refused.Detail);
    }

    [Fact]
    public async Task AFlaggedKeyAccountSignsInEnrolmentOnly()
    {
        var (key, _) = await EnrolAsync(Pat);
        Seed(ctx => ctx.Users.Single(u => u.Value == Pat).SecurityKeyEnrolmentRequired = true);

        var attempt = await AssertAsync(key, Pat);
        var grant = await SignIn().ExchangeAsync(attempt.Code, attempt.Verifier, Redirect, Address);

        Assert.True(grant!.MustEnrol);
    }

    // --- throttling --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AThrottledAddressIsRefusedBeforeVerification()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = SignIn();
        var started = service.Start(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect);
        var options = await service.GetOptionsAsync(started.RequestId, Address);
        for (var i = 0; i < 60; i++) Attempts.RegisterFailure(null, Address);
        ClearEvents();

        var step = await service.AssertAsync(started.RequestId, key.Assert(options.OptionsJson!, Pat), Address);

        AssertUniformRefusal(step);
        var refused = Assert.Single(EventsOf());
        Assert.Null(refused.UserId);
        Assert.Contains("throttled before verification", refused.Detail);
        // Not verified: the key's counter did not move.
        Assert.NotEqual(key.SignCount, (uint)Keys(Pat).Single().SignCount);
        AssertUniformRefusal(await service.GetOptionsAsync(started.RequestId, Address));
    }

    [Fact]
    public async Task AThrottledAccountIsRefusedAfterVerification()
    {
        var (key, _) = await EnrolAsync(Pat);
        for (var i = 0; i < 6; i++) Attempts.RegisterFailure("pat", "10.9.9.9");
        ClearEvents();

        var attempt = await AssertAsync(key, Pat);

        AssertUniformRefusal(attempt.Step);
        Assert.Contains("throttled (account)", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task FailuresCountAgainstTheAddressAndTheAccount()
    {
        var (key, _) = await EnrolAsync(Pat);

        for (var i = 0; i < 5; i++) await AssertAsync(key, Pat, userVerified: false);

        Assert.True(Attempts.Check("pat", "10.9.9.9").IsLockedOut);
        Assert.True(Attempts.Check(null, Address).FailureCount >= 5);
    }

    [Fact]
    public async Task ARequestAcceptsAtMostThreeAssertions()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = SignIn();
        var started = service.Start(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), Redirect);

        for (var i = 0; i < KeySignInService.MaxAttemptsPerRequest; i++)
        {
            var options = await service.GetOptionsAsync(started.RequestId, Address);
            AssertUniformRefusal(await service.AssertAsync(started.RequestId,
                key.Assert(options.OptionsJson!, Pat, userVerified: false), Address));
        }

        var last = await service.GetOptionsAsync(started.RequestId, Address);
        var step = await service.AssertAsync(started.RequestId, key.Assert(last.OptionsJson!, Pat), Address);

        AssertUniformRefusal(step);
        Assert.Contains("too many assertions", EventsOf().Last().Detail);
        AssertUniformRefusal(await service.GetOptionsAsync(started.RequestId, Address));
    }
}
