using Contracts.Connectors;
using JetBrains.Annotations;
using ServerServices.Plugins;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// The version rule of S4 §2: the host runs a connector built against its own major, and no newer
/// minor than its own, because that plugin may call a member this host does not have.
/// </summary>
[TestSubject(typeof(ConnectorCompatibility))]
public class ConnectorCompatibilityTest
{
    [Theory]
    [InlineData(ConnectorContract.Major, ConnectorContract.Minor)]
    [InlineData(ConnectorContract.Major, 0)]
    public void TestAcceptsTheHostsMajorAtOrBelowItsMinor(int major, int minor) =>
        Assert.Null(ConnectorCompatibility.Refusal(major, minor));

    [Fact]
    public void TestRefusesANewerMinor() =>
        Assert.Contains("newer", ConnectorCompatibility.Refusal(ConnectorContract.Major, ConnectorContract.Minor + 1)!);

    [Theory]
    [InlineData(ConnectorContract.Major + 1, 0)]
    [InlineData(ConnectorContract.Major - 1, 0)]
    [InlineData(0, 0)]
    public void TestRefusesAnotherMajorInEitherDirection(int major, int minor) =>
        Assert.Contains("major", ConnectorCompatibility.Refusal(major, minor)!);

    [Fact]
    public void TestTheSentenceNamesBothVersions()
    {
        var sentence = ConnectorCompatibility.Refusal(ConnectorContract.Major + 1, 3)!;

        Assert.Contains($"{ConnectorContract.Major + 1}.3", sentence);
        Assert.Contains($"{ConnectorContract.Major}.{ConnectorContract.Minor}", sentence);
    }
}
