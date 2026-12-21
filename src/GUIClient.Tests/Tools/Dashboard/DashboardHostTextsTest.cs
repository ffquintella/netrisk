using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using GUIClient.Tools.Dashboard;
using JetBrains.Annotations;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>T454 (S61 §6.6, §9.2): the words of the panel host, and that every key it reads exists in the three resources.</summary>
[TestSubject(typeof(DashboardHostTexts))]
public class DashboardHostTextsTest
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo MinusThree = TimeZoneInfo.CreateCustomTimeZone("Test-3", TimeSpan.FromHours(-3), "Test-3", "Test-3");

    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        [DashboardHostTexts.AsOf] = "Updated {0}",
        [DashboardHostTexts.Snapshot] = "Snapshot of {0}",
        [DashboardHostTexts.LastUpdated] = "Last updated {0}",
        [DashboardHostTexts.Empty] = "No data",
        [DashboardEditMessages.RequiresPermission] = "Requires the {0} permission",
        [DashboardEditMessages.RequiresPermissions] = "Requires the {0} permissions",
        ["Governance"] = "Governance"
    };

    private static string? Text(string key) => Words.GetValueOrDefault(key);

    private static string ResourcePath(string file, [CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "GUIClient", "Resources", file));

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryKeyTheHostReadsResolvesIn(string file)
    {
        var declared = XDocument.Load(ResourcePath(file)).Root!
            .Elements("data")
            .Select(d => d.Attribute("name")?.Value)
            .ToHashSet(StringComparer.Ordinal);

        var missing = DashboardHostTexts.AllKeys.Where(k => !declared.Contains(k)).ToList();

        Assert.True(missing.Count == 0, $"{file} does not declare: {string.Join(", ", missing)}");
        Assert.Equal(13, DashboardHostTexts.AllKeys.Distinct().Count());
    }

    [Fact]
    public void TestTheFooterGivesTheSnapshotDayOrTheReadingTimeInTheUsersZone()
    {
        var snapshot = DashboardPanelStatus.Initial.Complete(new DashboardPanelData(true, At, new DateOnly(2026, 11, 30)));
        var read = DashboardPanelStatus.Initial.Complete(DashboardPanelData.Loaded(At));

        Assert.Equal("Snapshot of 11/30/2026", DashboardHostTexts.DataDateText(snapshot, Text, CultureInfo.InvariantCulture, MinusThree));
        Assert.Equal("Updated 12/01/2026 07:00", DashboardHostTexts.DataDateText(read, Text, CultureInfo.InvariantCulture, MinusThree));
    }

    [Fact]
    public void TestThereIsNoFooterWithoutContentOrWithoutADate()
    {
        var empty = DashboardPanelStatus.Initial.Complete(DashboardPanelData.NoData(At));
        var undated = DashboardPanelStatus.Initial.Complete(new DashboardPanelData(true));

        Assert.Null(DashboardHostTexts.DataDateText(empty, Text, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));
        Assert.Null(DashboardHostTexts.DataDateText(undated, Text, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));
        Assert.Null(DashboardHostTexts.DataDateText(DashboardPanelStatus.Initial, Text, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));
    }

    [Fact]
    public void TestTheHeaderSaysWhenTheLastLoadEnded()
    {
        Assert.Null(DashboardHostTexts.LastUpdatedText(null, Text, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));
        Assert.Equal("Last updated 12/01/2026 10:00",
            DashboardHostTexts.LastUpdatedText(At, Text, CultureInfo.InvariantCulture, TimeZoneInfo.Utc));
    }

    [Fact]
    public void TestContentAndTheSkeletonHaveNoMessageAndAnEmptyAnswerSaysSo()
    {
        var ready = DashboardPanelStatus.Initial.Complete(DashboardPanelData.Loaded(At));
        var empty = DashboardPanelStatus.Initial.Complete(DashboardPanelData.NoData(At));
        var descriptor = C.Find(C.RisksOverTime);

        Assert.Null(DashboardHostTexts.StateText(DashboardPanelStatus.Initial, descriptor, ModulesOnly(), Text, CultureInfo.InvariantCulture));
        Assert.Null(DashboardHostTexts.StateText(ready, descriptor, ModulesOnly(), Text, CultureInfo.InvariantCulture));
        Assert.Equal("No data", DashboardHostTexts.StateText(empty, descriptor, ModulesOnly(), Text, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TestTheSecurityControlsPanelNamesTheGovernancePermissionItLacks()
    {
        var text = DashboardHostTexts.StateText(DashboardPanelStatus.PermissionMissing, C.Find(C.ControlsSecurity), ModulesOnly(), Text,
            CultureInfo.InvariantCulture);

        Assert.Equal("Requires the Governance permission", text);
    }

    [Fact]
    public void TestTheTitleIsTheTypesNameOrTheStoredTypeOfAnUnknownOne()
    {
        var known = Panel("p1", C.RisksOverTime, 6, 2);
        var unknown = Panel("x1", FutureType, 4, 1);

        Assert.Equal(C.Find(C.RisksOverTime)!.NameKey, DashboardHostTexts.Title(known, C.Find(C.RisksOverTime), Text));
        Assert.Equal(FutureType, DashboardHostTexts.Title(unknown, null, Text));
        Assert.Equal("missing.key", DashboardHostTexts.Lookup(Text, "missing.key"));
    }
}
