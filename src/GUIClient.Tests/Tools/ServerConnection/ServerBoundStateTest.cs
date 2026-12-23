using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Tools.ServerConnection;
using JetBrains.Annotations;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GUIClient.Tests.Tools.ServerConnection;

/// <summary>T700: a session token goes only to the server that issued it, now that the address can be edited.</summary>
[TestSubject(typeof(ServerBoundState))]
public class ServerBoundStateTest
{
    private readonly FakeStore _store = new()
    {
        ["Server"] = "https://app.example.com:5443",
        ["IsAuthenticate"] = "true",
        ["AuthToken"] = "token-of-app",
        ["AuthTokenTime"] = "1",
        ["IsRegistered"] = "true",
        ["IsAccepted"] = "true",
        ["RegistrationID"] = "ABC"
    };

    [Theory]
    [InlineData("https://other.example.com:5443")]
    [InlineData("https://app.example.com:6443")]
    [InlineData("http://app.example.com:5443")]
    public void AnotherServerGetsNeitherTheTokenNorTheRegistration(string address)
    {
        Assert.False(ServerBoundState.Reconcile(_store.Service));
        _store["Server"] = address;

        Assert.True(ServerBoundState.Reconcile(_store.Service));

        Assert.Equal("false", _store["IsAuthenticate"]);
        Assert.Null(_store["AuthToken"]);
        Assert.Null(_store["AuthTokenTime"]);
        Assert.Null(_store["IsRegistered"]);
        Assert.Null(_store["IsAccepted"]);
        Assert.Null(_store["RegistrationID"]);
        Assert.Equal(address, _store["Server"]);
    }

    [Theory]
    [InlineData("https://app.example.com:5443/")]
    [InlineData("https://APP.example.com:5443")]
    public void TheSameServerWrittenAnotherWayKeepsTheSession(string address)
    {
        ServerBoundState.Reconcile(_store.Service);
        _store["Server"] = address;

        Assert.False(ServerBoundState.Reconcile(_store.Service));
        Assert.Equal("token-of-app", _store["AuthToken"]);
    }

    /// <summary>The first start after the update must not sign everyone out.</summary>
    [Fact]
    public void AnInstallationThatNeverRecordedAnOwnerKeepsItsSession()
    {
        Assert.False(ServerBoundState.Reconcile(_store.Service));

        Assert.Equal("token-of-app", _store["AuthToken"]);
        Assert.Equal("https://app.example.com:5443", _store[ServerBoundState.OwnerKey]);
    }

    /// <summary>A running client may renew its token after the address was saved; the next start still drops it.</summary>
    [Fact]
    public void ATokenTheOldServerRenewedAfterTheChangeIsDroppedToo()
    {
        ServerBoundState.Reconcile(_store.Service);
        _store["Server"] = "https://other.example.com";
        _store["AuthToken"] = "renewed-by-app";

        Assert.True(ServerBoundState.Reconcile(_store.Service));
        Assert.Null(_store["AuthToken"]);
    }

    /// <summary>--cleanServer removes the address; the owner is remembered until another server is configured.</summary>
    [Fact]
    public void ClearingTheAddressDoesNotForgetTheOwner()
    {
        ServerBoundState.Reconcile(_store.Service);

        _store["Server"] = null;
        Assert.False(ServerBoundState.Reconcile(_store.Service));

        _store["Server"] = "https://other.example.com";
        Assert.True(ServerBoundState.Reconcile(_store.Service));
        Assert.Null(_store["AuthToken"]);
    }

    /// <summary>
    /// The rule only holds if it runs before the main window, whose first act is to send the saved token. App.axaml.cs is
    /// Avalonia, so its source is read, as the other view guards do.
    /// </summary>
    [Fact]
    public void TheApplicationReconcilesBeforeItOpensTheMainWindow()
    {
        var app = File.ReadAllText(Path.Combine(ClientDirectory(), "App.axaml.cs"));

        var reconcile = app.IndexOf("ServerBoundState.Reconcile(", StringComparison.Ordinal);
        var open = app.IndexOf("new MainWindow()", StringComparison.Ordinal);

        Assert.True(reconcile >= 0 && open > reconcile, "App must reconcile the saved session before creating MainWindow.");
        Assert.Equal(open, app.LastIndexOf("new MainWindow()", StringComparison.Ordinal));
    }

    internal static string ClientDirectory([CallerFilePath] string thisFile = "") =>
        Path.Combine(new FileInfo(thisFile).Directory!.Parent!.Parent!.Parent!.FullName, "GUIClient");
}

/// <summary>T700: an unreachable server used to end the process from the main window's <c>async void</c> Opened handler.</summary>
[TestSubject(typeof(StartupUpgradeCheck))]
public class StartupUpgradeCheckTest
{
    private readonly ISystemService _system = Substitute.For<ISystemService>();

    [Fact]
    public async Task AServerThatCannotBeAskedOffersNoUpgrade()
    {
        _system.NeedsUpgradeAsync().ThrowsAsync(new InvalidOperationException("unreachable"));

        Assert.False(await StartupUpgradeCheck.NeedsUpgradeAsync(_system));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AServerThatAnswersIsBelieved(bool needed)
    {
        _system.NeedsUpgradeAsync().Returns(needed);

        Assert.Equal(needed, await StartupUpgradeCheck.NeedsUpgradeAsync(_system));
    }

    [Fact]
    public void TheMainWindowAsksThroughTheGuard()
    {
        var source = File.ReadAllText(Path.Combine(ServerBoundStateTest.ClientDirectory(), "Views", "MainWindow.axaml.cs"));

        Assert.Contains("StartupUpgradeCheck.NeedsUpgradeAsync(", source);
        Assert.DoesNotContain("systemsService.NeedsUpgradeAsync(", source);
    }
}
