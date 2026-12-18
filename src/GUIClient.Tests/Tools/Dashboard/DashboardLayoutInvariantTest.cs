using System.Collections.Generic;
using System.Linq;
using GUIClient.Models.Dashboard;
using GUIClient.Tools.Dashboard;
using Model.Authentication;
using Xunit;
using static GUIClient.Tests.Tools.Dashboard.DashboardTestSupport;
using C = GUIClient.Tools.Dashboard.DashboardPanelCatalog;

namespace GUIClient.Tests.Tools.Dashboard;

/// <summary>
/// T453 (S61 §6.2, §7.3): long random edit sessions — add, remove, move, resize, configure, undo, restore default —
/// never produce a layout the server or the catalogue would refuse, a refusal never changes the layout, and an entry of
/// an unknown type is only ever taken out by removing it. Seeded, so a failure is reproducible.
/// </summary>
public class DashboardLayoutInvariantTest
{
    private static readonly string[] SettingValues =
        ["org", "e:4", "scope", "e:x", "", " org", "30", "90", "365", "45", "icr", "exp", "all", "devices", "1", "2", "07", "-1"];

    private static readonly string[] SettingKeys = ["node", "windowDays", "series", "class", "connection", "filter"];

    /// <summary>Half the additions pick one of these, so the per-type limit of four is reached often.</summary>
    private static readonly string[] Multi = [C.IcrHeadline, C.IcrTrend, C.IcrCategories, C.VendorV1Cri];

    public static TheoryData<string, int> Sessions()
    {
        var data = new TheoryData<string, int>();
        foreach (var user in new[] { "admin", "everything", "modules", "index", "nothing" })
        foreach (var seed in new[] { 11, 23, 47 })
            data.Add(user, seed);
        return data;
    }

    private static AuthenticatedUserInfo UserNamed(string name) => name switch
    {
        "admin" => Admin(),
        "everything" => Everything(),
        "modules" => ModulesOnly(),
        "index" => User(IndexView),
        _ => User()
    };

    [Theory]
    [MemberData(nameof(Sessions))]
    public void TestARandomEditSessionAlwaysKeepsTheLayoutValid(string userName, int seed)
    {
        var user = UserNamed(userName);
        var context = Global(user, connection: "2");
        var future = Panel("zz", FutureType, 8, 3, ("knob", "11"));
        var start = DefaultDashboardLayout.Resolve(null, context);
        start = start with { Panels = start.Panels.Append(future).ToList() };
        var session = new DashboardLayoutEditSession(start, user);
        var random = new DashboardFlowLayoutTest.Lcg(seed);
        var history = new Stack<DashboardLayout>();
        var futurePresent = true;

        for (var step = 0; step < 400; step++)
        {
            var before = session.Current;
            var ids = before.Panels.Select(p => p.Id).Append("missing").ToList();
            var id = ids[random.Next(ids.Count)];
            var operation = random.Next(10);
            var result = operation switch
            {
                0 or 1 => session.Add(random.Next(8) == 0 ? FutureType : random.Next(2) == 0 ? Pick(random, Multi) : C.All[random.Next(C.All.Count)].Key,
                    random.Next(3) == 0 ? new Dictionary<string, string> { [Pick(random, SettingKeys)] = Pick(random, SettingValues) } : null,
                    random.Next(4) == 0 ? random.Next(before.Count + 3) - 1 : null),
                2 => session.Remove(id),
                3 => session.MoveBy(id, random.Next(5) - 2),
                4 => session.MoveTo(id, random.Next(before.Count + 2) - 1),
                5 => session.MoveToInsertionPoint(id, random.Next(before.Count + 3) - 1),
                6 => session.StepSize(id, random.Next(5) - 2),
                7 => session.Resize(id, new DashboardPanelSize(DashboardLayoutRules.ColSpans[random.Next(5)], 1 + random.Next(4))),
                8 => session.Configure(id, Pick(random, SettingKeys), random.Next(6) == 0 ? null : Pick(random, SettingValues)),
                _ => session.Undo()
            };

            if (operation == 9)
            {
                Assert.Equal(history.Count > 0 ? DashboardEditOutcome.Changed : DashboardEditOutcome.Unchanged, result.Outcome);
                if (history.Count > 0) Assert.Equal(history.Pop(), session.Current);
            }
            else if (result.IsChanged)
                history.Push(before);
            else
                Assert.Same(before, session.Current);

            if (operation == 2 && id == "zz" && result.IsChanged) futurePresent = false;
            if (operation == 9 && session.Current.Find("zz") is not null) futurePresent = true;

            var layout = session.Current;
            Assert.True(DashboardLayoutRules.IsValid(layout),
                $"step {step}: {string.Join(", ", DashboardLayoutRules.Violations(layout))}");
            Assert.Same(layout, result.Layout);
            Assert.Equal(futurePresent, layout.Find("zz") is not null);
            if (futurePresent) Assert.Equal(future, layout.Find("zz"));
            if (result.FocusPanelId is not null) Assert.NotNull(layout.Find(result.FocusPanelId));
            Assert.All(layout.Panels.Where(p => p.Type != FutureType && !before.Panels.Contains(p) && operation is 0 or 1),
                p => Assert.True(DashboardPanelAccess.CanRead(C.Find(p.Type)!, user)));

            if (random.Next(100) == 0)
            {
                session.Reset(DefaultDashboardLayout.Resolve(null, context));
                history.Clear();
                futurePresent = false;
                Assert.True(DashboardLayoutRules.IsValid(session.Current));
            }
        }
    }

    private static string Pick(DashboardFlowLayoutTest.Lcg random, IReadOnlyList<string> values) => values[random.Next(values.Count)];
}
