using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Model.Plugins;
using NSubstitute;
using ServerServices.Interfaces;

namespace API.Tests.Mock;

/// <summary>T401 (S57): no receiver has written a status row unless a test says otherwise.</summary>
public static class MockedPluginSyncStatusStore
{
    public static IPluginSyncStatusStore Create()
    {
        var store = Substitute.For<IPluginSyncStatusStore>();
        store.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(new List<PluginSyncStatus>()));
        return store;
    }
}

/// <summary>T402 (S57): no plugin-sync token is provisioned unless a test says otherwise.</summary>
public static class MockedPluginSyncCredentialService
{
    public static IPluginSyncCredentialService Create()
    {
        var service = Substitute.For<IPluginSyncCredentialService>();
        service.ReadStateAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<PluginSyncTokenState?>(null));
        return service;
    }
}
