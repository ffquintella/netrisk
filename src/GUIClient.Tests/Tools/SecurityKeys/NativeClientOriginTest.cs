using System.Text.Json;
using GUIClient.Tools.SecurityKeys;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools.SecurityKeys;

/// <summary>
/// T446: what the desktop now enforces in place of the browser. The origin it writes is the address it connects to,
/// serialized as a browser would; the relying-party id a server asks for must be that host or a domain above it.
/// </summary>
[TestSubject(typeof(NativeClientOrigin))]
public class NativeClientOriginTest
{
    [Theory]
    [InlineData("https://netrisk.example", "https://netrisk.example")]
    [InlineData("https://NetRisk.Example:443/api/", "https://netrisk.example")]
    [InlineData("https://netrisk.example:5443/", "https://netrisk.example:5443")]
    [InlineData("https://127.0.0.1:5443", "https://127.0.0.1:5443")]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("http://127.0.0.1:5000", "http://127.0.0.1:5000")]
    [InlineData("https://bücher.example", "https://xn--bcher-kva.example")]
    public void TheOriginIsTheConfiguredAddressAsABrowserSerializesIt(string serverUrl, string origin) =>
        Assert.Equal(origin, NativeClientOrigin.For(serverUrl));

    /// <summary>[R] A browser refuses WebAuthn over plain http except to loopback; so does the desktop.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("netrisk.example")]
    [InlineData("http://netrisk.example")]
    [InlineData("ftp://netrisk.example")]
    [InlineData("file:///etc/passwd")]
    public void AnythingButHttpsOrLoopbackHttpHasNoOrigin(string? serverUrl) =>
        Assert.Null(NativeClientOrigin.For(serverUrl));

    [Theory]
    [InlineData("netrisk.example", "https://netrisk.example")]
    [InlineData("example", "https://netrisk.example", false)]
    [InlineData("corp.example", "https://api.netrisk.corp.example:5443", true)]
    [InlineData("NETRISK.example", "https://netrisk.example", true)]
    [InlineData("127.0.0.1", "https://127.0.0.1:5443", true)]
    [InlineData("localhost", "http://localhost:5000", true)]
    public void TheHostOrADomainAboveItIsAllowed(string relyingPartyId, string serverUrl, bool allowed = true) =>
        Assert.Equal(allowed, NativeClientOrigin.IsRelyingPartyIdAllowed(relyingPartyId, serverUrl));

    /// <summary>
    /// [R] The relay case: a server this client was pointed at asks the key to sign for the real NetRisk's relying party.
    /// None of these is the client's host or a domain above it, so the key is never asked.
    /// </summary>
    [Theory]
    [InlineData("netrisk.corp", "https://netrisk-corp.evil.example")]
    [InlineData("netrisk.corp", "https://netrisk.corp.evil.example")]
    [InlineData("netrisk.corp", "https://evilnetrisk.corp")]
    [InlineData("api.netrisk.corp", "https://netrisk.corp")]
    [InlineData("0.0.1", "https://127.0.0.1")]
    [InlineData("", "https://netrisk.corp")]
    [InlineData(".netrisk.corp", "https://a.netrisk.corp")]
    [InlineData("netrisk.corp/path", "https://netrisk.corp")]
    [InlineData("netrisk.corp:443", "https://netrisk.corp")]
    [InlineData("netrisk.corp", "not a url")]
    public void AnotherSitesRelyingPartyIsRefused(string relyingPartyId, string serverUrl) =>
        Assert.False(NativeClientOrigin.IsRelyingPartyIdAllowed(relyingPartyId, serverUrl));

    [Fact]
    public void TheClientDataIsWhatABrowserWrites()
    {
        var clientData = NativeClientOrigin.ClientData("webauthn.get", "2r3NkXZk9YdMXITele4gbA", "https://netrisk.example");

        using var document = JsonDocument.Parse(clientData);
        var root = document.RootElement;
        Assert.Equal("webauthn.get", root.GetProperty("type").GetString());
        Assert.Equal("2r3NkXZk9YdMXITele4gbA", root.GetProperty("challenge").GetString());
        Assert.Equal("https://netrisk.example", root.GetProperty("origin").GetString());
        Assert.False(root.GetProperty("crossOrigin").GetBoolean());
    }

    [Fact]
    public void APaddedChallengeIsWrittenUnpadded() =>
        Assert.Contains("\"challenge\":\"AQID\"",
            System.Text.Encoding.UTF8.GetString(NativeClientOrigin.ClientData("webauthn.get", "AQID", "https://a.b")));

    [Fact]
    public void TheFlagsAndTheRelyingPartyHashAreReadFromTheAuthenticatorData()
    {
        var authData = new byte[37];
        System.Security.Cryptography.SHA256.HashData("netrisk.example"u8).CopyTo(authData, 0);

        authData[32] = 0x01;
        Assert.False(NativeClientOrigin.IsUserVerified(authData));
        authData[32] = 0x05;
        Assert.True(NativeClientOrigin.IsUserVerified(authData));

        Assert.True(NativeClientOrigin.AuthenticatorDataNames(authData, "netrisk.example"));
        Assert.False(NativeClientOrigin.AuthenticatorDataNames(authData, "evil.example"));
        Assert.False(NativeClientOrigin.AuthenticatorDataNames(new byte[10], "netrisk.example"));
    }
}
