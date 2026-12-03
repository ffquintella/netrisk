using System.Threading;
using System.Threading.Tasks;
using Contracts.Connectors;
using Contracts.Secrets;
using JetBrains.Annotations;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Plugins;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T462: the job host's plugin service asks for recovery only when a by-name lookup misses, looks again only when the
/// recovery says it is worth it, and never retries a connector that is installed but refused.
/// </summary>
[TestSubject(typeof(RecoveringPluginsService))]
public class RecoveringPluginsServiceTest
{
    private const string Name = "FixtureVaultPlugin";

    private readonly IPluginsService _inner = Substitute.For<IPluginsService>();
    private readonly IMissingPluginRecovery _recovery = Substitute.For<IMissingPluginRecovery>();
    private readonly RecoveringPluginsService _plugins;

    public RecoveringPluginsServiceTest()
    {
        _plugins = new RecoveringPluginsService(_inner, _recovery);
    }

    [Fact]
    public async Task AHitAsksForNoRecovery()
    {
        var plugin = Substitute.For<INetriskSecretVaultPlugin>();
        _inner.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name).Returns(plugin);

        Assert.Same(plugin, await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name));

        await _recovery.DidNotReceiveWithAnyArgs().TryRecoverAsync(default!, default);
    }

    [Fact]
    public async Task AMissThatRecoveryFixesIsFoundByTheSecondLook()
    {
        var plugin = Substitute.For<INetriskSecretVaultPlugin>();
        _inner.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name).Returns(null, plugin);
        _recovery.TryRecoverAsync(Name, Arg.Any<CancellationToken>()).Returns(true);

        Assert.Same(plugin, await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name));

        await _recovery.Received(1).TryRecoverAsync(Name, Arg.Any<CancellationToken>());
        await _inner.Received(2).GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name);
    }

    [Fact]
    public async Task AMissRecoveryCannotHelpIsAnsweredWithoutASecondLook()
    {
        _inner.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name).Returns((INetriskSecretVaultPlugin?)null);
        _recovery.TryRecoverAsync(Name, Arg.Any<CancellationToken>()).Returns(false);

        Assert.Null(await _plugins.GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name));

        await _inner.Received(1).GetPluginByNameAsync<INetriskSecretVaultPlugin>(Name);
    }

    [Fact]
    public async Task AConnectorThatIsNotInstalledIsLookedForAgainAfterRecovery()
    {
        var connector = Substitute.For<INetriskIntegrationConnectorPlugin>();
        _inner.ResolveConnectorAsync(Name).Returns(new ConnectorResolution(null, null), new ConnectorResolution(connector, null));
        _recovery.TryRecoverAsync(Name, Arg.Any<CancellationToken>()).Returns(true);

        var resolution = await _plugins.ResolveConnectorAsync(Name);

        Assert.Same(connector, resolution.Plugin);
        await _recovery.Received(1).TryRecoverAsync(Name, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConnectorThatIsInstalledButRefusedOrBrokenIsNotRetried(bool broken)
    {
        var refused = new ConnectorResolution(null, broken ? null : "contract 9.0 is newer than this host", Broken: broken);
        _inner.ResolveConnectorAsync(Name).Returns(refused);

        Assert.Same(refused, await _plugins.ResolveConnectorAsync(Name));

        await _recovery.DidNotReceiveWithAnyArgs().TryRecoverAsync(default!, default);
        await _inner.Received(1).ResolveConnectorAsync(Name);
    }
}
