using System;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Model.Authentication.SecurityKeys;
using ServerServices.Auth;
using Tools.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// Review finding 4: the anonymous <c>signin</c> and <c>signin/options</c> steps hold state in memory for five minutes.
/// The pending requests are capped per address and per process, a cap refuses the newcomer and never evicts a live
/// request, an options call replaces the request's earlier ceremony instead of piling up beside it, and the store is
/// walked for expired entries on a schedule rather than on every call.
/// </summary>
[TestSubject(typeof(KeySignInStore))]
public class KeySignInCapacityTest : SecurityKeyTestBase
{
    private const string Redirect = "http://127.0.0.1:50123/callback";

    private static string Challenge() => KeySignInPkce.ChallengeFor(KeySignInPkce.CreateVerifier());

    /// <summary>[R] One address holds at most its share; another address is not affected, and nothing is evicted.</summary>
    [Fact]
    public async Task OneAddressCannotHoldMoreThanItsShareOfPendingSignIns()
    {
        var store = new KeySignInStore(maxPendingRequests: 10, maxPendingRequestsPerAddress: 2);
        var service = SignIn(store);

        var first = service.Start(Challenge(), Redirect, "10.0.0.1");
        var second = service.Start(Challenge(), Redirect, "10.0.0.1");

        Assert.Throws<KeySignInCapacityException>(() => service.Start(Challenge(), Redirect, "10.0.0.1"));
        Assert.Equal(2, store.Requests.Count);

        service.Start(Challenge(), Redirect, "10.0.0.2");
        Assert.True((await service.GetOptionsAsync(first.RequestId, "10.0.0.1")).Ok);
        Assert.True((await service.GetOptionsAsync(second.RequestId, "10.0.0.1")).Ok);
    }

    /// <summary>[R] The process-wide cap refuses the next start from anywhere, and the live requests keep working.</summary>
    [Fact]
    public async Task TheGlobalCapRefusesTheNewcomerWithoutEvictingAnyone()
    {
        var store = new KeySignInStore(maxPendingRequests: 3, maxPendingRequestsPerAddress: 3);
        var service = SignIn(store);
        var live = new[]
        {
            service.Start(Challenge(), Redirect, "10.0.0.1"),
            service.Start(Challenge(), Redirect, "10.0.0.2"),
            service.Start(Challenge(), Redirect, "10.0.0.3")
        };

        Assert.Throws<KeySignInCapacityException>(() => service.Start(Challenge(), Redirect, "10.0.0.4"));
        Assert.Throws<KeySignInCapacityException>(() => service.Start(Challenge(), Redirect, null));

        foreach (var request in live) Assert.True((await service.GetOptionsAsync(request.RequestId, Address)).Ok);
    }

    /// <summary>Expired requests make room again: a full store is pruned before a start is refused.</summary>
    [Fact]
    public void ExpiredRequestsMakeRoomAgain()
    {
        var store = new KeySignInStore(maxPendingRequests: 2, maxPendingRequestsPerAddress: 2);
        var service = SignIn(store);
        service.Start(Challenge(), Redirect, "10.0.0.1");
        service.Start(Challenge(), Redirect, "10.0.0.1");

        Clock.Advance(KeySignInService.RequestLifetime + TimeSpan.FromSeconds(1));

        service.Start(Challenge(), Redirect, "10.0.0.1");
        Assert.Single(store.Requests);
    }

    /// <summary>A request that ends (asserted, or too many attempts) gives its address its place back.</summary>
    [Fact]
    public async Task AFinishedRequestGivesItsPlaceBack()
    {
        var (key, _) = await EnrolAsync(Pat);
        var store = new KeySignInStore(maxPendingRequests: 10, maxPendingRequestsPerAddress: 1);
        var service = SignIn(store);
        var started = service.Start(Challenge(), Redirect, Address);
        var options = await service.GetOptionsAsync(started.RequestId, Address);

        Assert.True((await service.AssertAsync(started.RequestId, key.Assert(options.OptionsJson!, Pat), Address)).Ok);

        service.Start(Challenge(), Redirect, Address);
    }

    /// <summary>[R] Asking a request for options again cancels its earlier ceremony instead of keeping both.</summary>
    [Fact]
    public async Task AnotherOptionsCallCancelsTheRequestsEarlierCeremony()
    {
        var (key, _) = await EnrolAsync(Pat);
        var service = SignIn();
        var started = service.Start(Challenge(), Redirect, Address);

        var firstOptions = await service.GetOptionsAsync(started.RequestId, Address);
        var firstCeremony = SignInStore.Requests[HashTool.CreateSha256(started.RequestId)].CeremonyId!;
        var secondOptions = await service.GetOptionsAsync(started.RequestId, Address);

        var stale = await WebAuthn().CompleteAssertionAsync(firstCeremony, key.Assert(firstOptions.OptionsJson!, Pat));
        Assert.False(stale.Success);
        Assert.Equal(Model.Authentication.WebAuthn.SecurityKeyAssertionFailure.Expired, stale.Failure);

        Assert.True((await service.AssertAsync(started.RequestId, key.Assert(secondOptions.OptionsJson!, Pat), Address)).Ok);
    }

    /// <summary>The cancellation reaches only a sign-in ceremony: a proof ceremony's id cancels nothing.</summary>
    [Fact]
    public async Task CancellingIgnoresACeremonyThatIsNotASignIn()
    {
        var (key, _) = await EnrolAsync(Pat);
        var proof = await WebAuthn().BeginProofAssertionAsync(Pat);

        WebAuthn().CancelSignInCeremony(proof.CeremonyId);

        Assert.True((await WebAuthn().CompleteAssertionAsync(proof.CeremonyId, key.Assert(proof.OptionsJson!, Pat))).Success);
    }

    /// <summary>A caller held at a cap forces at most one walk of the store per second, not one per refused call.</summary>
    [Fact]
    public void RefusalsAtACapDoNotWalkTheStoreEachTime()
    {
        var store = new KeySignInStore(maxPendingRequests: 1, maxPendingRequestsPerAddress: 1);
        var service = SignIn(store);
        service.Start(Challenge(), Redirect, "10.0.0.1");
        Assert.Equal(1, store.PruneRuns);

        Assert.Throws<KeySignInCapacityException>(() => service.Start(Challenge(), Redirect, "10.0.0.2"));
        Assert.Throws<KeySignInCapacityException>(() => service.Start(Challenge(), Redirect, "10.0.0.3"));
        Assert.Equal(2, store.PruneRuns);

        Clock.Advance(KeySignInStore.ForcedPruneInterval);
        Assert.Throws<KeySignInCapacityException>(() => service.Start(Challenge(), Redirect, "10.0.0.4"));
        Assert.Equal(3, store.PruneRuns);
    }

    /// <summary>[R] The store is walked for expired entries on a schedule, not once per anonymous call.</summary>
    [Fact]
    public async Task PruningRunsOnAScheduleNotOnEveryCall()
    {
        var store = new KeySignInStore();
        var service = SignIn(store);

        for (var i = 0; i < 5; i++)
        {
            var started = service.Start(Challenge(), Redirect, $"10.0.0.{i}");
            await service.GetOptionsAsync(started.RequestId, $"10.0.0.{i}");
        }

        Assert.Equal(1, store.PruneRuns);

        Clock.Advance(KeySignInStore.PruneInterval + TimeSpan.FromSeconds(1));
        service.Start(Challenge(), Redirect, "10.0.0.9");

        Assert.Equal(2, store.PruneRuns);
    }
}
