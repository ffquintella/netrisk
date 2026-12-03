using System;
using System.Linq;
using JetBrains.Annotations;
using ServerServices.Importers;
using ServerServices.Plugins;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T34 (connector spec S2 §2, S4 §2, S5 Host): a connector kind is the <c>import_source</c> its findings are deduplicated
/// and closed under, so the host refuses one that collides with an importer, a name the host writes under, or another
/// loaded connector — and one that is not lower-case and URL-safe.
/// </summary>
[TestSubject(typeof(ConnectorKindRules))]
public class ConnectorKindRulesTest
{
    private static readonly (string, string?)[] NoConnectors = [];

    private static string? Refusal(string kind, (string, string?)[]? connectors = null, string[]? importers = null) =>
        ConnectorKindRules.Refusal("Mine", kind, connectors ?? NoConnectors, importers ?? ImporterRegistry.BuiltInNames.ToArray());

    [Theory]
    [InlineData("tenable-vm")]
    [InlineData("fixture-connector")]
    [InlineData("vendor.v2_x")]
    public void TestAWellFormedKindNobodyElseUsesIsAccepted(string kind) => Assert.Null(Refusal(kind));

    [Theory]
    [InlineData("nessus")]
    [InlineData("sarif")]
    [InlineData("dependabot")]
    public void TestAKindThatCollidesWithABuiltInImporterIsRefused(string kind) =>
        Assert.Contains("collides with the importer", Refusal(kind));

    [Fact]
    public void TestAKindThatCollidesWithAPluginImporterIsRefused() =>
        Assert.Contains("'my-scanner'", Refusal("my-scanner", importers: ["My-Scanner", "nessus"])!, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("auto")]
    [InlineData("trendmicro-visionone")]
    [InlineData("securityscorecard")]
    public void TestAKindTheHostWritesUnderItselfIsReserved(string kind) => Assert.Contains("reserved", Refusal(kind));

    [Fact]
    public void TestAKindAnotherLoadedConnectorDeclaresIsRefusedNamingIt()
    {
        var refusal = Refusal("acme-vm", [("Mine", "acme-vm"), ("Theirs", "ACME-VM")]);

        Assert.Contains("also declared by the plugin 'Theirs'", refusal);
    }

    [Fact]
    public void TestTheSamePluginIsNotACollisionWithItself() =>
        Assert.Null(Refusal("acme-vm", [("Mine", "acme-vm"), ("Other", "other-vm")]));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Tenable-VM")]
    [InlineData("tenable vm")]
    [InlineData("-tenable")]
    [InlineData("tenable/vm")]
    [InlineData("tenable?vm")]
    public void TestAKindThatIsNotLowerCaseAndUrlSafeIsRefused(string kind) => Assert.NotNull(Refusal(kind));

    [Fact]
    public void TestAKindLongerThanTheColumnIsRefused() => Assert.NotNull(Refusal(new string('a', 65)));
}
