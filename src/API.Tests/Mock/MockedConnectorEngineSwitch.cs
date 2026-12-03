using System.Threading;
using NSubstitute;
using ServerServices.Integrations.Connectors;

namespace API.Tests.Mock;

/// <summary>The engine switch's double (T11): every kind reads <c>builtin</c>, the default, so /Tenable stays built-in.</summary>
public static class MockedConnectorEngineSwitch
{
    public static IConnectorEngineSwitch Create()
    {
        var engineSwitch = Substitute.For<IConnectorEngineSwitch>();
        engineSwitch.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ConnectorEngine.Builtin);
        return engineSwitch;
    }
}
