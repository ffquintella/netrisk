using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Model.Authentication;
using Model.Authentication.WebAuthn;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// S60 T440: after the ticket is opened, the enrolment screen waits for the confirmation to end its session (a 401 on
/// the user's own key list) or for the requirement to be lifted, and treats anything else as transient.
/// </summary>
[TestSubject(typeof(SecurityKeyEnrolmentMonitor))]
public class SecurityKeyEnrolmentMonitorTest
{
    private readonly IAuthenticationService _auth = Substitute.For<IAuthenticationService>();
    private readonly ISecurityKeysService _keys = Substitute.For<ISecurityKeysService>();

    public SecurityKeyEnrolmentMonitorTest()
    {
        _auth.IsAuthenticated.Returns(true);
        _keys.GetMyKeysAsync(Arg.Any<bool>()).Returns(new List<WebAuthnCredentialView>());
        _auth.GetAuthenticatedUserInfoAsync().Returns(0);
        _auth.AuthenticatedUserInfo.Returns(new AuthenticatedUserInfo { MustEnrolSecurityKey = true });
    }

    private SecurityKeyEnrolmentMonitor Monitor() => new(_auth, _keys, (_, _) => Task.CompletedTask);

    private static InvalidHttpRequestException Refusal(HttpStatusCode status) =>
        new("refused", "/WebAuthn/credentials", "GET") { StatusCode = status };

    [Fact]
    public async Task TestADroppedSessionHasEnded()
    {
        _auth.IsAuthenticated.Returns(false);

        Assert.Equal(EnrolmentWatchOutcome.SessionEnded, await Monitor().CheckOnceAsync());
        await _keys.DidNotReceiveWithAnyArgs().GetMyKeysAsync();
    }

    [Fact]
    public async Task TestA401OnTheOwnKeyListMeansTheKeyWasConfirmed()
    {
        _keys.GetMyKeysAsync(Arg.Any<bool>()).ThrowsAsync(Refusal(HttpStatusCode.Unauthorized));

        Assert.Equal(EnrolmentWatchOutcome.SessionEnded, await Monitor().CheckOnceAsync());
    }

    [Fact]
    public async Task TestALiftedRequirementReleasesTheSession()
    {
        _auth.AuthenticatedUserInfo.Returns(new AuthenticatedUserInfo { MustEnrolSecurityKey = false });

        Assert.Equal(EnrolmentWatchOutcome.Released, await Monitor().CheckOnceAsync());
    }

    [Fact]
    public async Task TestAStillRequiredEnrolmentKeepsWaiting() => Assert.Null(await Monitor().CheckOnceAsync());

    [Fact]
    public async Task TestAnUnreadableUserInfoKeepsWaiting()
    {
        _auth.GetAuthenticatedUserInfoAsync().Returns(-1);
        _auth.AuthenticatedUserInfo.Returns(new AuthenticatedUserInfo { MustEnrolSecurityKey = false });

        Assert.Null(await Monitor().CheckOnceAsync());
    }

    [Fact]
    public async Task TestTransportFailuresAndOtherRefusalsAreTransient()
    {
        _keys.GetMyKeysAsync(Arg.Any<bool>()).ThrowsAsync(new RestComunicationException("down"));
        Assert.Null(await Monitor().CheckOnceAsync());

        _keys.GetMyKeysAsync(Arg.Any<bool>()).ThrowsAsync(Refusal(HttpStatusCode.BadGateway));
        Assert.Null(await Monitor().CheckOnceAsync());
    }

    [Fact]
    public async Task TestTheWatchLoopsUntilAnOutcome()
    {
        var delays = 0;
        _keys.GetMyKeysAsync(Arg.Any<bool>()).Returns(
            _ => new List<WebAuthnCredentialView>(),
            _ => throw Refusal(HttpStatusCode.Unauthorized));
        var monitor = new SecurityKeyEnrolmentMonitor(_auth, _keys, (interval, _) =>
        {
            Assert.Equal(SecurityKeyEnrolmentMonitor.Interval, interval);
            delays++;
            return Task.CompletedTask;
        });

        Assert.Equal(EnrolmentWatchOutcome.SessionEnded, await monitor.WaitAsync(CancellationToken.None));
        Assert.Equal(2, delays);
    }

    [Fact]
    public async Task TestCancellingTheWatchEndsIt()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SecurityKeyEnrolmentMonitor(_auth, _keys).WaitAsync(cancel.Token));
    }
}
