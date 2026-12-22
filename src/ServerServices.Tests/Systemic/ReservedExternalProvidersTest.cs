using JetBrains.Annotations;
using ServerServices.Integrations;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T681 (S82 D1.2): the providers NetRisk's own importers write to <c>hosts.external_provider</c> and
/// <c>host_external_ids.provider</c> are reserved, so a systemic caller can never claim an identity an importer owns. The
/// expected names are written out by hand: an importer renaming its provider must be a visible change here.
/// </summary>
[TestSubject(typeof(ReservedExternalProviders))]
public class ReservedExternalProvidersTest
{
    [Theory]
    [InlineData("JiraAssets")]
    [InlineData("TrendMicroVisionOne")]
    [InlineData("SecurityScorecard")]
    [InlineData("TenableVulnerabilityManagement")]
    public void TestEveryImportersProviderIsReserved(string provider)
    {
        Assert.Contains(provider, ReservedExternalProviders.Names);
        Assert.True(ReservedExternalProviders.IsReserved(provider));
    }

    /// <summary>Case does not help a caller around it: the hosts' columns compare without regard to case.</summary>
    [Theory]
    [InlineData("jiraassets")]
    [InlineData("TENABLEVULNERABILITYMANAGEMENT")]
    public void TestAnotherCaseOfAReservedProviderIsReserved(string provider) =>
        Assert.True(ReservedExternalProviders.IsReserved(provider));

    [Theory]
    [InlineData("ExampleCmdb")]
    [InlineData("Jira")]
    [InlineData("")]
    [InlineData(null)]
    public void TestAnyOtherProviderIsNotReserved(string? provider) =>
        Assert.False(ReservedExternalProviders.IsReserved(provider));
}
