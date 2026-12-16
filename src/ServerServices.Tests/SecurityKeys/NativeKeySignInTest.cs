using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using Model.Exceptions;
using ServerServices.Auth;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// T446: the desktop's native sign-in. The desktop builds clientDataJSON itself, so the server binds what a browser bound:
/// the request to the client registration that started it and to its PKCE verifier, one assertion per request, and the
/// page and native routes never advancing each other's requests. The origin is still checked against the configured list.
/// </summary>
[TestSubject(typeof(KeySignInService))]
public class NativeKeySignInTest : SecurityKeyTestBase
{
    private const string Desktop = "desktop-1";

    private sealed record Started(string RequestId, string Verifier, string OptionsJson);

    private async Task<Started> StartAsync(string clientId = Desktop, string? ticket = null)
    {
        var verifier = KeySignInPkce.CreateVerifier();
        var started = await SignIn().StartNativeAsync(KeySignInPkce.ChallengeFor(verifier), ticket, clientId, Address);
        Assert.NotNull(started);
        return new Started(started!.RequestId, verifier, started.OptionsJson);
    }

    // --- the happy path ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AVerifiedKeySignsInWithTheVerifierAndNoCodeIsLeftInFlight()
    {
        var (key, row) = await EnrolAsync(Pat);
        ClearEvents();

        var started = await StartAsync();
        var grant = await SignIn().AssertNativeAsync(started.RequestId, key.Assert(started.OptionsJson, Pat),
            started.Verifier, Desktop, Address);

        Assert.NotNull(grant);
        Assert.Equal(Pat, grant!.User.Value);
        Assert.Empty(SignInStore.Codes);
        Assert.Empty(SignInStore.Requests);
        var succeeded = Assert.Single(EventsOf(Pat));
        Assert.Equal(SecurityKeyEventType.SignInSucceeded, succeeded.EventType);
        Assert.Equal(row, succeeded.CredentialId);
    }

    [Fact]
    public async Task TheNativeOptionsAreUsernamelessAndRequireUserVerification()
    {
        var started = await StartAsync();

        using var options = JsonDocument.Parse(started.OptionsJson);
        Assert.Equal("localhost", options.RootElement.GetProperty("rpId").GetString());
        Assert.Equal("required", options.RootElement.GetProperty("userVerification").GetString());
        Assert.True(!options.RootElement.TryGetProperty("allowCredentials", out var allowed)
                    || allowed.ValueKind == JsonValueKind.Null || allowed.GetArrayLength() == 0);
    }

    // --- the binding to the starter -----------------------------------------------------------------------------------

    /// <summary>[R] The verifier is checked before the assertion is spent, and a wrong one ends the request.</summary>
    [Fact]
    public async Task AWrongVerifierIsRefusedBeforeTheAssertionIsSpentAndEndsTheRequest()
    {
        var (key, _) = await EnrolAsync(Pat);
        var counter = Keys(Pat).Single().SignCount;
        var started = await StartAsync();
        var assertion = key.Assert(started.OptionsJson, Pat);
        ClearEvents();

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId, assertion, KeySignInPkce.CreateVerifier(), Desktop,
            Address));
        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId, assertion, started.Verifier, Desktop, Address));

        Assert.Contains("native: wrong verifier", Assert.Single(EventsOf()).Detail);
        Assert.Equal(counter, Keys(Pat).Single().SignCount);
    }

    /// <summary>[R] Only the client registration that started a native request may finish it.</summary>
    [Fact]
    public async Task AnotherClientRegistrationCannotFinishTheRequest()
    {
        var (key, _) = await EnrolAsync(Pat);
        var counter = Keys(Pat).Single().SignCount;
        var started = await StartAsync();
        ClearEvents();

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId, key.Assert(started.OptionsJson, Pat),
            started.Verifier, "desktop-2", Address));

        Assert.Equal("native: another client registration", Assert.Single(EventsOf()).Detail);
        Assert.Empty(SignInStore.Requests);
        Assert.Equal(counter, Keys(Pat).Single().SignCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ANativeStartNeedsTheClientRegistration(string? clientId)
    {
        var refused = await Assert.ThrowsAsync<InvalidParameterException>(() => SignIn().StartNativeAsync(
            KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), null, clientId, Address));

        Assert.Equal("clientId", refused.ParameterName);
        Assert.Empty(SignInStore.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("plain-not-s256")]
    public async Task ABadChallengeIsRefusedBeforeAnyCeremony(string? challenge)
    {
        var refused = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            SignIn().StartNativeAsync(challenge, null, Desktop, Address));

        Assert.Equal("codeChallenge", refused.ParameterName);
        Assert.Empty(SignInStore.Requests);
    }

    // --- the page and the native routes never cross ------------------------------------------------------------------

    /// <summary>[R] Threat case 1 again: a native request's id sent to a victim's browser gets no options and no code.</summary>
    [Fact]
    public async Task ThePageCannotAdvanceANativeRequest()
    {
        var (key, _) = await EnrolAsync(Pat);
        var started = await StartAsync();
        ClearEvents();

        var service = SignIn();
        Assert.False((await service.GetOptionsAsync(started.RequestId, Address)).Ok);
        var step = await service.AssertAsync(started.RequestId, key.Assert(started.OptionsJson, Pat), Address);

        Assert.False(step.Ok);
        Assert.Null(step.RedirectTo);
        Assert.All(EventsOf(), e => Assert.Contains("desktop sign-in request was presented to the page", e.Detail));
        Assert.Empty(SignInStore.Codes);
    }

    [Fact]
    public async Task TheNativeRouteCannotFinishAPageRequest()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = SignIn();
        var verifier = KeySignInPkce.CreateVerifier();
        var started = service.Start(KeySignInPkce.ChallengeFor(verifier), "http://127.0.0.1:50123/callback");
        var options = await service.GetOptionsAsync(started.RequestId, Address);
        ClearEvents();

        Assert.Null(await service.AssertNativeAsync(started.RequestId, key.Assert(options.OptionsJson!, Pat), verifier,
            Desktop, Address));

        Assert.Contains("page sign-in request was presented by a desktop", Assert.Single(EventsOf()).Detail);
    }

    [Fact]
    public void APageStartCannotClaimTheNativeRedirectEvenWhenAnOperatorListsIt()
    {
        Settings["app:allowedRedirectUris"] = KeySignInService.NativeRedirect;

        var refused = Assert.Throws<InvalidParameterException>(() =>
            SignIn().Start(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), KeySignInService.NativeRedirect));

        Assert.Equal("redirectUri", refused.ParameterName);
    }

    // --- what the server checks because no browser does ---------------------------------------------------------------

    /// <summary>[R] The desktop writes the origin itself; one outside <c>authentication:webauthn:origins</c> is refused.</summary>
    [Fact]
    public async Task AnOriginOutsideTheConfiguredListIsRefused()
    {
        var (key, _) = await EnrolAsync(Pat);
        var started = await StartAsync();
        ClearEvents();

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId,
            key.Assert(started.OptionsJson, Pat, origin: "https://netrisk.evil.example"), started.Verifier, Desktop,
            Address));

        Assert.Contains("assertion refused: VerificationFailed", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task ACrossOriginClientDataIsRefused()
    {
        var (key, _) = await EnrolAsync(Pat);
        var started = await StartAsync();
        ClearEvents();

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId,
            key.Assert(started.OptionsJson, Pat, crossOrigin: true), started.Verifier, Desktop, Address));

        Assert.Equal(SecurityKeyEventType.SignInRefused, Assert.Single(EventsOf(Pat)).EventType);
    }

    [Fact]
    public async Task ANativeRequestTakesOneAssertion()
    {
        var (key, _) = await EnrolAsync(Pat);
        var started = await StartAsync();

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId,
            key.Assert(started.OptionsJson, Pat, userVerified: false), started.Verifier, Desktop, Address));
        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId, key.Assert(started.OptionsJson, Pat),
            started.Verifier, Desktop, Address));

        Assert.Empty(SignInStore.Requests);
    }

    [Fact]
    public async Task TheSignInGateAppliesToTheNativePath()
    {
        var (key, _) = await EnrolAsync(Pat);
        Seed(ctx => ctx.Users.Single(u => u.Value == Pat).Enabled = false);
        var started = await StartAsync();
        ClearEvents();

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId, key.Assert(started.OptionsJson, Pat),
            started.Verifier, Desktop, Address));

        Assert.Contains("gate refused: Disabled", Assert.Single(EventsOf(Pat)).Detail);
    }

    [Fact]
    public async Task AThrottledAddressGetsNoOptionsAndLeavesNoRequest()
    {
        for (var i = 0; i < 60; i++) Attempts.RegisterFailure(null, Address);

        Assert.Null(await SignIn().StartNativeAsync(KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier()), null,
            Desktop, Address));

        Assert.Empty(SignInStore.Requests);
    }

    // --- the SAML second factor (T495) on the native routes ------------------------------------------------------------

    [Fact]
    public async Task ASecondFactorTicketStartsANativeCeremonyBoundToItsAccount()
    {
        var (key, _) = await EnrolAsync(Sam, requesterId: Ada);
        var ticket = SignIn().IssueSecondFactorTicket(Stored(Sam), Desktop).Ticket;

        var started = await StartAsync(ticket: ticket);
        using (var options = JsonDocument.Parse(started.OptionsJson))
            Assert.Equal(1, options.RootElement.GetProperty("allowCredentials").GetArrayLength());

        var grant = await SignIn().AssertNativeAsync(started.RequestId, key.Assert(started.OptionsJson, Sam),
            started.Verifier, Desktop, Address);

        Assert.Equal(Sam, grant!.User.Value);
        Assert.Contains(EventsOf(Sam), e => e.Detail == KeySignInService.SecondFactorDetail);
    }

    /// <summary>[R] The ticket is spent by a start from another registration, which never sees the account's challenge.</summary>
    [Fact]
    public async Task ASecondFactorTicketFromAnotherRegistrationIsRefusedAndSpent()
    {
        await EnrolAsync(Sam, requesterId: Ada);
        var ticket = SignIn().IssueSecondFactorTicket(Stored(Sam), Desktop).Ticket;
        var challenge = KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier());

        var refused = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            SignIn().StartNativeAsync(challenge, ticket, "desktop-2", Address));
        Assert.Equal("secondFactorTicket", refused.ParameterName);
        Assert.Empty(SignInStore.Requests);

        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            SignIn().StartNativeAsync(challenge, ticket, Desktop, Address));
    }

    [Fact]
    public async Task ASecondFactorIsAnsweredByTheBoundAccountOnly()
    {
        await EnrolAsync(Sam, requesterId: Ada);
        var (patKey, _) = await EnrolAsync(Pat);
        var started = await StartAsync(ticket: SignIn().IssueSecondFactorTicket(Stored(Sam), Desktop).Ticket);

        Assert.Null(await SignIn().AssertNativeAsync(started.RequestId, patKey.Assert(started.OptionsJson, Pat),
            started.Verifier, Desktop, Address));
    }
}
