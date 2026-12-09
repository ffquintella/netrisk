using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// S60 T439: one key sign-in attempt end to end against a real loopback socket — fresh verifier and state, the ceremony
/// URL opened, one callback, the code exchanged with the verifier and the same redirect — and each way it can stop.
/// </summary>
[TestSubject(typeof(SecurityKeySignInFlow))]
public class SecurityKeySignInFlowTest
{
    private const string Ceremony = "https://api.test/Authentication/key/page#r=r1";
    private static readonly CallbackPages Pages = new("NetRisk", "Done", "Not this sign-in");

    private readonly IAuthenticationService _auth = Substitute.For<IAuthenticationService>();
    private readonly List<(string Challenge, string Redirect)> _starts = [];

    public SecurityKeySignInFlowTest()
    {
        _auth.StartSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _starts.Add((call.ArgAt<string>(0), call.ArgAt<string>(1)));
                return new KeySignInStartResponse { RequestId = "r1", CeremonyUrl = Ceremony, ExpiresInSeconds = 300 };
            });
        _auth.CompleteSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<CancellationToken>()).Returns(0);
    }

    private static CancellationToken Timeout() => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    /// <summary>A browser that, once the ceremony is opened, follows the redirect with <paramref name="suffix"/>.</summary>
    private Func<string, bool> Browser(string suffix, List<string>? opened = null) => url =>
    {
        opened?.Add(url);
        var redirect = _starts[^1].Redirect;
        var target = new Uri(redirect + suffix);
        _ = Task.Run(() => LoopbackCallbackListenerTest.SendAsync(target.Port,
            $"GET {target.PathAndQuery} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
        return true;
    };

    [Fact]
    public async Task TestTheCodeIsExchangedWithTheVerifierOfTheChallengeAndTheSameRedirect()
    {
        var opened = new List<string>();
        var flow = new SecurityKeySignInFlow(_auth, Browser("&code=the-code", opened), Pages);

        Assert.Equal(KeySignInOutcome.Succeeded, await flow.RunAsync(Timeout()));

        Assert.Equal([Ceremony], opened);
        var (challenge, redirect) = Assert.Single(_starts);
        Assert.StartsWith("http://127.0.0.1:", redirect);
        await _auth.Received(1).CompleteSecurityKeySignInAsync("the-code",
            Arg.Is<string>(v => KeySignInPkce.ChallengeFor(v) == challenge), redirect, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// T495: with the ticket a SAML sign-in answered, the flow starts the ceremony bound to that account and never the
    /// usernameless one; the rest (loopback, PKCE, exchange) is the same.
    /// </summary>
    [Fact]
    public async Task TestATicketStartsTheSecondFactorCeremony()
    {
        var tickets = new List<string>();
        _auth.StartSecurityKeySecondFactorAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _starts.Add((call.ArgAt<string>(0), call.ArgAt<string>(1)));
                tickets.Add(call.ArgAt<string>(2));
                return new KeySignInStartResponse { RequestId = "r2", CeremonyUrl = Ceremony, ExpiresInSeconds = 300 };
            });
        var flow = new SecurityKeySignInFlow(_auth, Browser("&code=the-code"), Pages, "the-ticket");

        Assert.Equal(KeySignInOutcome.Succeeded, await flow.RunAsync(Timeout()));

        Assert.Equal(["the-ticket"], tickets);
        await _auth.DidNotReceiveWithAnyArgs().StartSecurityKeySignInAsync(default!, default!, default);
        var (challenge, redirect) = Assert.Single(_starts);
        await _auth.Received(1).CompleteSecurityKeySignInAsync("the-code",
            Arg.Is<string>(v => KeySignInPkce.ChallengeFor(v) == challenge), redirect, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestEveryAttemptHasItsOwnVerifierStateAndPort()
    {
        var flow = new SecurityKeySignInFlow(_auth, Browser("&code=c"), Pages);

        await flow.RunAsync(Timeout());
        await flow.RunAsync(Timeout());

        Assert.Equal(2, _starts.Count);
        Assert.NotEqual(_starts[0].Challenge, _starts[1].Challenge);
        Assert.NotEqual(_starts[0].Redirect, _starts[1].Redirect);
        Assert.NotEqual(new Uri(_starts[0].Redirect).Query, new Uri(_starts[1].Redirect).Query);
    }

    [Fact]
    public async Task TestARefusedStartOpensNoBrowser()
    {
        _auth.StartSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((KeySignInStartResponse?)null);
        var opened = false;

        var outcome = await new SecurityKeySignInFlow(_auth, _ => opened = true, Pages).RunAsync(Timeout());

        Assert.Equal(KeySignInOutcome.StartFailed, outcome);
        Assert.False(opened);
    }

    [Fact]
    public async Task TestABrowserThatCannotOpenStopsTheAttempt() =>
        Assert.Equal(KeySignInOutcome.BrowserFailed,
            await new SecurityKeySignInFlow(_auth, _ => false, Pages).RunAsync(Timeout()));

    [Fact]
    public async Task TestACallbackForAnotherAttemptIsNotExchangedAndTheWaitTimesOut()
    {
        _auth.StartSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                _starts.Add((call.ArgAt<string>(0), call.ArgAt<string>(1)));
                return new KeySignInStartResponse { CeremonyUrl = Ceremony, ExpiresInSeconds = 1 };
            });
        Func<string, bool> forged = ceremony =>
        {
            Assert.Equal(Ceremony, ceremony);
            var port = new Uri(_starts[^1].Redirect).Port;
            _ = Task.Run(() => LoopbackCallbackListenerTest.SendAsync(port,
                "GET /netrisk/key-callback?state=guessed&code=c HTTP/1.1\r\n\r\n"));
            return true;
        };

        Assert.Equal(KeySignInOutcome.TimedOut, await new SecurityKeySignInFlow(_auth, forged, Pages).RunAsync(Timeout()));
        await _auth.DidNotReceiveWithAnyArgs().CompleteSecurityKeySignInAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task TestCancellingWhileWaitingIsCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var flow = new SecurityKeySignInFlow(_auth, _ =>
        {
            cancel.CancelAfter(TimeSpan.FromMilliseconds(100));
            return true;
        }, Pages);

        Assert.Equal(KeySignInOutcome.Cancelled, await flow.RunAsync(cancel.Token));
        await _auth.DidNotReceiveWithAnyArgs().CompleteSecurityKeySignInAsync(default!, default!, default!, default);
    }

    [Theory]
    [InlineData(1, KeySignInOutcome.Refused)]
    [InlineData(-1, KeySignInOutcome.Failed)]
    public async Task TestARefusedOrFailedExchangeIsReported(int exchanged, KeySignInOutcome expected)
    {
        _auth.CompleteSecurityKeySignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<CancellationToken>()).Returns(exchanged);

        Assert.Equal(expected, await new SecurityKeySignInFlow(_auth, Browser("&code=c"), Pages).RunAsync(Timeout()));
    }
}
