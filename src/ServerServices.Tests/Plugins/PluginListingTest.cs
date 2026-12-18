using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using Model.Plugins;
using ServerServices.Plugins;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// How the administration list behaves when the same plugin is installed more than once.
///
/// This is the regression cover for the reported defect: BastionVaultPlugin appeared twice, at
/// 1.2.0 and 1.2.1, each row with its own enabled switch, because each uploaded release had landed
/// in its own directory. The install path now replaces rather than accumulates
/// (<see cref="PluginPackageInstallerTest"/>), and this is the second half of the fix: a duplicate
/// that arrived some other way is listed once.
/// </summary>
[TestSubject(typeof(PluginListing))]
public class PluginListingTest
{
    private static PluginInfo Plugin(string name, string version, string package, bool enabled = false) =>
        new() { Name = name, Version = version, PackageName = package, IsEnabled = enabled };

    [Fact]
    public void TestTwoVersionsOfOnePluginCollapseToTheNewer()
    {
        var listed = PluginListing.CollapseVersions(
        [
            Plugin("BastionVaultPlugin", "1.2.0", "BastionVaultPlugin-1.2.0"),
            Plugin("BastionVaultPlugin", "1.2.1", "BastionVaultPlugin-1.2.1", enabled: true)
        ]);

        var plugin = Assert.Single(listed);
        Assert.Equal("BastionVaultPlugin", plugin.Name);
        Assert.Equal("1.2.1", plugin.Version);
        Assert.Equal("BastionVaultPlugin-1.2.1", plugin.PackageName);
    }

    /// <summary>
    /// The newer version wins whichever order the loaders were enumerated in -- the directory
    /// listing's order is the filesystem's business, not a version ordering.
    /// </summary>
    [Fact]
    public void TestTheOlderVersionDoesNotWinByComingFirst()
    {
        var listed = PluginListing.CollapseVersions(
        [
            Plugin("BastionVaultPlugin", "1.2.1", "b"),
            Plugin("BastionVaultPlugin", "1.2.0", "a")
        ]);

        Assert.Equal("1.2.1", Assert.Single(listed).Version);
    }

    [Fact]
    public void TestDifferentPluginsAreAllListed()
    {
        var listed = PluginListing.CollapseVersions(
        [
            Plugin("FaceIdPlugin", "1.0.1", "FaceIdPlugin"),
            Plugin("BastionVaultPlugin", "1.2.1", "BastionVaultPlugin")
        ]);

        Assert.Equal(2, listed.Count);
        Assert.Contains(listed, p => p.Name == "FaceIdPlugin");
        Assert.Contains(listed, p => p.Name == "BastionVaultPlugin");
    }

    /// <summary>
    /// Grouping is ordinal, because <c>Plugin_&lt;name&gt;_Enabled</c> is read with the plugin's own
    /// spelling: two plugins differing only in case are two settings, so collapsing them would show
    /// one switch that drives the other's plugin.
    /// </summary>
    [Fact]
    public void TestNamesDifferingOnlyInCaseAreDifferentPlugins()
    {
        var listed = PluginListing.CollapseVersions(
        [
            Plugin("MyPlugin", "1.0.0", "one"),
            Plugin("myplugin", "2.0.0", "two")
        ]);

        Assert.Equal(2, listed.Count);
    }

    #region WHICH COPY SERVES

    private sealed record Candidate(string Name, string Version, string Directory);

    private static List<Candidate> Select(params Candidate[] candidates) =>
        PluginListing.PreferNewestPerName(candidates, c => c.Name, c => c.Version);

    /// <summary>
    /// The incident this was written for. A host with BastionVaultPlugin 1.2.0 and 1.2.1 side by
    /// side resolved credentials through whichever directory the filesystem enumerated first, which
    /// was 1.2.0 — so a vault test reported a denied token without the vault's own explanation,
    /// because quoting that explanation is exactly what 1.2.1 added.
    /// </summary>
    [Fact]
    public void TestTheNewestCopyServesRegardlessOfEnumerationOrder()
    {
        var oldFirst = Select(
            new Candidate("BastionVaultPlugin", "1.2.0", "BastionVaultPlugin-1.2.0"),
            new Candidate("BastionVaultPlugin", "1.2.1", "BastionVaultPlugin-1.2.1"));

        var newFirst = Select(
            new Candidate("BastionVaultPlugin", "1.2.1", "BastionVaultPlugin-1.2.1"),
            new Candidate("BastionVaultPlugin", "1.2.0", "BastionVaultPlugin-1.2.0"));

        Assert.Equal("1.2.1", Assert.Single(oldFirst).Version);
        Assert.Equal("1.2.1", Assert.Single(newFirst).Version);
    }

    [Fact]
    public void TestEveryDistinctPluginIsKeptInFirstSeenOrder()
    {
        var selected = Select(
            new Candidate("FaceIdPlugin", "1.0.1", "a"),
            new Candidate("BastionVaultPlugin", "1.2.0", "b"),
            new Candidate("BastionVaultPlugin", "1.2.1", "c"));

        Assert.Equal(["FaceIdPlugin", "BastionVaultPlugin"], selected.Select(c => c.Name));
    }

    /// <summary>
    /// Two directories at the same version keep the first. Not arbitrary: the alternative is a
    /// selection that changes with directory enumeration order, which is the property this whole
    /// function exists to remove.
    /// </summary>
    [Fact]
    public void TestATieKeepsTheIncumbent()
    {
        var selected = Select(
            new Candidate("Plugin", "1.0.0", "first"),
            new Candidate("Plugin", "1.0.0", "second"));

        Assert.Equal("first", Assert.Single(selected).Directory);
    }

    [Fact]
    public void TestNamesDifferingOnlyInCaseAreNotMerged()
    {
        var selected = Select(
            new Candidate("MyPlugin", "1.0.0", "a"),
            new Candidate("myplugin", "2.0.0", "b"));

        Assert.Equal(2, selected.Count);
    }

    #endregion

    [Fact]
    public void TestAnEmptyListStaysEmpty()
    {
        Assert.Empty(PluginListing.CollapseVersions(new List<PluginInfo>()));
    }

    /// <summary>
    /// A version string no one can parse must still produce exactly one row. Which of the two is
    /// shown is arbitrary; that only one is shown is not.
    /// </summary>
    [Fact]
    public void TestUnparseableVersionsStillCollapse()
    {
        var listed = PluginListing.CollapseVersions(
        [
            Plugin("Odd", "2026.1-rc1", "a"),
            Plugin("Odd", "", "b")
        ]);

        Assert.Single(listed);
    }
}

[TestSubject(typeof(PluginVersionOrder))]
public class PluginVersionOrderTest
{
    [Theory]
    [InlineData("1.2.0", "1.2.1")]
    [InlineData("1.2.9", "1.2.10")]
    [InlineData("1.9", "2.0")]
    [InlineData("1.0.0", "1.0.0.1")]
    public void TestTheNewerVersionOrdersHigher(string older, string newer)
    {
        Assert.True(PluginVersionOrder.Compare(older, newer) < 0);
        Assert.True(PluginVersionOrder.Compare(newer, older) > 0);
    }

    [Fact]
    public void TestEqualVersionsOrderEqually()
    {
        Assert.Equal(0, PluginVersionOrder.Compare("1.2.3", "1.2.3"));
        Assert.Equal(0, PluginVersionOrder.Compare(" 1.2.3 ", "1.2.3"));
    }

    /// <summary>
    /// "1.2.10" against "1.2.9" is the case an ordinal comparison gets backwards, which is the whole
    /// reason this helper exists rather than <c>string.Compare</c>.
    /// </summary>
    [Fact]
    public void TestOrderingIsNumericNotTextual()
    {
        Assert.True(string.CompareOrdinal("1.2.10", "1.2.9") < 0);
        Assert.True(PluginVersionOrder.Compare("1.2.10", "1.2.9") > 0);
    }

    [Fact]
    public void TestAVersionThatIsNotDottedNumericsStillOrdersTotally()
    {
        Assert.True(PluginVersionOrder.Compare("2026.1-rc1", "2026.1-rc2") < 0);
        Assert.True(PluginVersionOrder.Compare(null, "1.0.0") < 0);
        Assert.Equal(0, PluginVersionOrder.Compare(null, ""));
    }

    /// <summary>S79 D2.5: approval must know when two versions cannot be ordered, so it never carries a grant over a guess.</summary>
    [Theory]
    [InlineData("1.10.0-hotfix", "1.9.0")]
    [InlineData("1.9.0", "1.10.0-hotfix")]
    [InlineData("2026.1-rc1", "2026.1-rc2")]
    [InlineData(null, "1.0.0")]
    public void TestVersionsThatAreNotBothDottedNumbersCannotBeOrdered(string? left, string? right)
    {
        Assert.False(PluginVersionOrder.TryCompare(left, right, out _));
    }

    [Fact]
    public void TestDottedNumbersAreOrderedByTryCompare()
    {
        Assert.True(PluginVersionOrder.TryCompare("1.2.10", "1.2.9", out var order));
        Assert.True(order > 0);
    }
}
