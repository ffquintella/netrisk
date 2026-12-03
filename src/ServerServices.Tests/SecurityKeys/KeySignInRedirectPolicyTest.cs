using System.Collections.Generic;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.SecurityKeys;

/// <summary>
/// S60 T432, threat case 1: where a key sign-in may send its code. Only the desktop's loopback listener on an explicit
/// port, or an exact entry of <c>app:allowedRedirectUris</c>; everything else is refused before any ceremony starts.
/// </summary>
[TestSubject(typeof(KeySignInRedirectPolicy))]
public class KeySignInRedirectPolicyTest
{
    private const string Portal = "https://portal.example.org/auth/key/callback";

    private static SecurityKeyPolicy Policy(string? allowed = Portal) =>
        SecurityKeyPolicy.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SecurityKeyPolicy.AllowedRedirectUrisKey] = allowed
        }).Build());

    [Theory]
    [InlineData("http://127.0.0.1:50123/")]
    [InlineData("http://127.0.0.1:50123/callback")]
    [InlineData("http://127.0.0.1:1/cb?state=x")]
    [InlineData(Portal)]
    public void TheLoopbackListenerAndAListedUriAreAllowed(string redirect) =>
        Assert.True(KeySignInRedirectPolicy.IsAllowed(redirect, Policy()));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("callback")]
    [InlineData("http://localhost:50123/callback")] // a name, resolvable elsewhere
    [InlineData("http://127.0.0.1/callback")] // no explicit port
    [InlineData("http://127.0.0.1:80/callback")] // the default port, written out
    [InlineData("https://127.0.0.1:50123/callback")] // the listener speaks http
    [InlineData("http://127.0.0.2:50123/callback")]
    [InlineData("http://[::1]:50123/callback")]
    [InlineData("http://user@127.0.0.1:50123/callback")]
    [InlineData("http://127.0.0.1:50123/callback#fragment")]
    [InlineData("http://127.0.0.1:50123")] // no path: the prefix check needs the slash
    [InlineData("http://127.0.0.1:50123@evil.example/")]
    [InlineData("http://127.0.0.1.evil.example:50123/")]
    [InlineData("http://0x7f000001:50123/")]
    [InlineData("http://127.0.0.1:50123/ callback")]
    [InlineData("http://127.0.0.1:50123/\ncallback")]
    [InlineData("https://portal.example.org/auth/key/callback/")] // not the listed string exactly
    [InlineData("https://PORTAL.example.org/auth/key/callback")]
    [InlineData("https://evil.example/auth/key/callback")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    public void EverythingElseIsRefused(string? redirect) =>
        Assert.False(KeySignInRedirectPolicy.IsAllowed(redirect, Policy()));

    [Fact]
    public void AnOverlongRedirectIsRefused() =>
        Assert.False(KeySignInRedirectPolicy.IsAllowed(
            "http://127.0.0.1:50123/" + new string('a', KeySignInRedirectPolicy.MaxLength), Policy()));

    [Fact]
    public void AListedUriWithAFragmentOrUserInfoIsStillRefused()
    {
        Assert.False(KeySignInRedirectPolicy.IsAllowed(Portal + "#x", Policy(Portal + "#x")));
        Assert.False(KeySignInRedirectPolicy.IsAllowed("https://u@portal.example.org/cb", Policy("https://u@portal.example.org/cb")));
    }

    [Fact]
    public void WithoutAListOnlyTheLoopbackListenerIsAllowed()
    {
        Assert.False(KeySignInRedirectPolicy.IsAllowed(Portal, Policy(null)));
        Assert.True(KeySignInRedirectPolicy.IsAllowed("http://127.0.0.1:50123/cb", Policy(null)));
    }
}
