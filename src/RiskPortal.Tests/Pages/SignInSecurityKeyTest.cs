using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Authentication;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using RiskPortal.Models;
using RiskPortal.Pages;
using RiskPortal.Services;
using RiskPortal.Tests.Mock;
using Xunit;

namespace RiskPortal.Tests.Pages;

/// <summary>
/// S60 T441: the portal's key sign-in. The verifier and the redirect live in the server-side session, never in the page;
/// the redirect is the configured one; the code is exchanged at most once, only in the browser that started it; and an
/// account that must still enrol gets no portal session.
/// </summary>
[TestSubject(typeof(SignInModel))]
public class SignInSecurityKeyTest
{
    private const string Callback = "https://portal.test/SignIn?handler=KeyCallback";

    private readonly FakePortalApiClient _api = new();
    private readonly PortalOptions _options = new() { KeySignInRedirectUri = Callback };
    private readonly MemorySession _session = new();
    private readonly IAuthenticationService _cookies = Substitute.For<IAuthenticationService>();

    private SignInModel NewPage(string? returnUrl = null)
    {
        var services = new ServiceCollection().AddSingleton(_cookies).BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = services };
        httpContext.Features.Set<ISessionFeature>(new SessionFeatureStub { Session = _session });

        var url = Substitute.For<IUrlHelper>();
        url.IsLocalUrl(Arg.Any<string?>()).Returns(call => call.Arg<string?>()?.StartsWith('/') == true
                                                          && call.Arg<string?>()?.StartsWith("//") == false);

        return new SignInModel(_api, _options, NullLogger<SignInModel>.Instance)
        {
            PageContext = new PageContext { HttpContext = httpContext },
            Url = url,
            ReturnUrl = returnUrl
        };
    }

    private async Task<string> StartAsync(string? returnUrl = null)
    {
        var result = await NewPage(returnUrl).OnGetSecurityKeyAsync();
        return Assert.IsType<RedirectResult>(result).Url;
    }

    // --- start ------------------------------------------------------------------------------

    [Fact]
    public async Task TheStartKeepsTheVerifierInTheSessionAndSendsOnlyItsChallenge()
    {
        var location = await StartAsync("/Campaign/1");

        Assert.Equal(_api.KeySignInToStart!.CeremonyUrl, location);
        var (challenge, redirect) = Assert.Single(_api.KeySignInStarts);
        Assert.Equal(Callback, redirect);
        var verifier = _session.GetString(SignInModel.VerifierKey);
        Assert.NotNull(verifier);
        Assert.Equal(KeySignInPkce.ChallengeFor(verifier), challenge);
        Assert.DoesNotContain(verifier, location);
        Assert.Equal(Callback, _session.GetString(SignInModel.RedirectKey));
        Assert.Equal("/Campaign/1", _session.GetString(SignInModel.ReturnKey));
    }

    [Fact]
    public async Task EveryStartHasItsOwnVerifier()
    {
        await StartAsync();
        var first = _session.GetString(SignInModel.VerifierKey);
        await StartAsync();

        Assert.NotEqual(first, _session.GetString(SignInModel.VerifierKey));
        Assert.NotEqual(_api.KeySignInStarts[0].Challenge, _api.KeySignInStarts[1].Challenge);
    }

    [Fact]
    public async Task AnExternalReturnUrlIsNotKept()
    {
        await StartAsync("https://evil.test/");

        Assert.Null(_session.GetString(SignInModel.ReturnKey));
    }

    [Fact]
    public async Task WithoutAConfiguredCallbackNothingStarts()
    {
        _options.KeySignInRedirectUri = null;
        var page = NewPage();

        Assert.IsType<PageResult>(await page.OnGetSecurityKeyAsync());

        Assert.False(page.SecurityKeyAvailable);
        Assert.Empty(_api.KeySignInStarts);
        Assert.NotNull(page.Alerts.Error);
    }

    [Fact]
    public async Task AnUnapprovedPortalStartsNothing()
    {
        _api.Registration = new PortalRegistrationState { ClientId = "portal-test", Approved = false };

        Assert.IsType<PageResult>(await NewPage().OnGetSecurityKeyAsync());
        Assert.Empty(_api.KeySignInStarts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedStartOrAnUnsafeCeremonyUrlKeepsNothing(bool unsafeUrl)
    {
        _api.KeySignInToStart = unsafeUrl ? new KeySignInStartResponse { CeremonyUrl = "javascript:alert(1)" } : null;
        var page = NewPage();

        Assert.IsType<PageResult>(await page.OnGetSecurityKeyAsync());

        Assert.NotNull(page.Alerts.Error);
        Assert.Null(_session.GetString(SignInModel.VerifierKey));
    }

    // --- callback ---------------------------------------------------------------------------

    [Fact]
    public async Task TheCallbackExchangesTheCodeWithTheSessionVerifierAndSignsIn()
    {
        await StartAsync("/Campaign/1");
        var verifier = _session.GetString(SignInModel.VerifierKey);

        var result = await NewPage().OnGetKeyCallbackAsync("the-code");

        Assert.Equal("/Campaign/1", Assert.IsType<RedirectResult>(result).Url);
        Assert.Equal(("the-code", verifier, Callback), Assert.Single(_api.KeyCodeExchanges));
        await _cookies.Received(1).SignInAsync(Arg.Any<HttpContext>(), Arg.Any<string?>(),
            Arg.Is<ClaimsPrincipal>(p => p.Identity!.Name == "kreviewer" &&
                                         p.FindFirst(PortalSession.TokenClaim)!.Value == "key-token"),
            Arg.Any<AuthenticationProperties?>());
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task ACodeIsExchangedAtMostOncePerStart()
    {
        await StartAsync();
        await NewPage().OnGetKeyCallbackAsync("the-code");

        var replay = NewPage();
        Assert.IsType<PageResult>(await replay.OnGetKeyCallbackAsync("the-code"));

        Assert.Single(_api.KeyCodeExchanges);
        Assert.NotNull(replay.Alerts.Error);
    }

    [Fact]
    public async Task ACallbackInABrowserThatDidNotStartIsRefused()
    {
        var page = NewPage();

        Assert.IsType<PageResult>(await page.OnGetKeyCallbackAsync("someone-elses-code"));

        Assert.Empty(_api.KeyCodeExchanges);
        Assert.NotNull(page.Alerts.Error);
        await _cookies.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task ACallbackWithoutACodeConsumesThePendingSignIn()
    {
        await StartAsync();

        Assert.IsType<PageResult>(await NewPage().OnGetKeyCallbackAsync(null));

        Assert.Empty(_api.KeyCodeExchanges);
        Assert.Empty(_session.Keys);
    }

    [Fact]
    public async Task ARefusedCodeSignsNobodyIn()
    {
        _api.KeyTokenToIssue = null;
        await StartAsync();
        var page = NewPage();

        Assert.IsType<PageResult>(await page.OnGetKeyCallbackAsync("the-code"));

        Assert.NotNull(page.Alerts.Error);
        await _cookies.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASessionThatMustEnrolOrHasNoAccountIsRevokedNotKept(bool mustEnrol)
    {
        _api.UserInfo = mustEnrol ? new AuthenticatedUserInfo { UserAccount = "kreviewer", MustEnrolSecurityKey = true } : null;
        await StartAsync();
        var page = NewPage();

        Assert.IsType<PageResult>(await page.OnGetKeyCallbackAsync("the-code"));

        Assert.Equal(["key-token"], _api.RevokedTokens);
        await _cookies.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
        Assert.NotNull(page.Alerts.Error);
    }

    private sealed class SessionFeatureStub : ISessionFeature
    {
        public ISession Session { get; set; } = null!;
    }

    /// <summary>The session a real <c>UseSession</c> would hand the page, in memory.</summary>
    private sealed class MemorySession : ISession
    {
        private readonly Dictionary<string, byte[]> _values = new(StringComparer.Ordinal);

        public bool IsAvailable => true;
        public string Id => "test-session";
        public IEnumerable<string> Keys => _values.Keys;
        public void Clear() => _values.Clear();
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string key) => _values.Remove(key);
        public void Set(string key, byte[] value) => _values[key] = value;

        public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value) =>
            _values.TryGetValue(key, out value);
    }
}
