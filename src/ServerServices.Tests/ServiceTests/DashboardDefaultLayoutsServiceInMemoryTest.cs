using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Exceptions;
using Model.Layouts;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ServerServices.DashboardLayouts;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M71, T460 (S61 §6.5, §7.1.1, §8.1, §10) — the organisation default in <see cref="DashboardLayoutsService"/>: set,
/// replace and remove with the revision a save must name; the unit rule; one default whoever reads it; the reach count;
/// the field-level audit trail; the log lines; and a stored row naming a unit read back without it.
/// </summary>
[TestSubject(typeof(DashboardLayoutsService))]
public class DashboardDefaultLayoutsServiceInMemoryTest : InMemoryServiceTestBase
{
    private const int Admin = 7;
    private const int Analyst = 8;
    private const int Auditor = 9;
    private const int Disabled = 10;
    private const string Main = DashboardLayoutRules.MainKey;

    private readonly IDashboardLayoutsService _svc;

    public DashboardDefaultLayoutsServiceInMemoryTest()
    {
        _svc = GetService<IDashboardLayoutsService>();

        Seed(ctx =>
        {
            ctx.Users.Add(NewUser(Admin, true));
            ctx.Users.Add(NewUser(Analyst, true));
            ctx.Users.Add(NewUser(Auditor, true));
            ctx.Users.Add(NewUser(Disabled, false));
        });
    }

    private static User NewUser(int id, bool enabled) => new()
    {
        Value = id, Name = $"User {id}", Type = "local", Email = $"u{id}@example.invalid", Password = [1], Enabled = enabled
    };

    private static ReadOnlyMemory<byte> BodyWithNode(int? revision, string node, params string[] types)
    {
        var panels = types.Select((t, i) =>
            "{\"id\":\"p" + (i + 1) + "\",\"type\":\"" + t + "\",\"colSpan\":6,\"rowSpan\":2,\"settings\":{\"node\":\"" + node + "\"}}");

        return Encoding.UTF8.GetBytes("{\"schema\":1,\"revision\":" + (revision?.ToString() ?? "null") + ",\"panels\":["
                                      + string.Join(",", panels) + "]}");
    }

    private static ReadOnlyMemory<byte> Body(int? revision, params string[] types) => BodyWithNode(revision, "org", types);

    private List<DashboardDefaultLayout> Defaults()
    {
        using var db = OpenContext();
        return db.DashboardDefaultLayouts.AsNoTracking().ToList();
    }

    // --- read -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutADefaultTheReadIsNone()
    {
        Assert.Null(await _svc.GetDefaultAsync(Main));
    }

    [Fact]
    public async Task TestAnUnknownKeyIsNotFoundOnEveryOperation()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetDefaultAsync("other"));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.SaveDefaultAsync(Admin, "Main", Body(null, "risks.panel")));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.ResetDefaultAsync(Admin, "other"));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetDefaultReachAsync("other"));
        Assert.Empty(Defaults());
    }

    // --- set and replace ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAFirstSetCreatesRevision1AndRecordsWhoSetIt()
    {
        var saved = await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline", "risks.panel"));

        Assert.Equal((Main, 1, 1), (saved.Key, saved.Schema, saved.Revision));
        Assert.Equal(DateTimeKind.Utc, saved.UpdatedAtUtc.Kind);
        Assert.Equal(["icr.headline", "risks.panel"], saved.Panels.Select(p => p.Type));

        var row = Assert.Single(Defaults());
        Assert.Equal((Main, 1, 1, (int?)Admin), (row.DashboardKey, row.SchemaVersion, row.Revision, row.UpdatedById));
        Assert.Null(row.UpdatedAt);
        Assert.StartsWith("""{"schema":1,"panels":[{"id":"p1","type":"icr.headline""", row.Layout);
    }

    /// <summary>One default for the organisation (S61 §6.5): every user reads the same one, the one who set it included.</summary>
    [Fact]
    public async Task TestEveryUserReadsTheSameDefault()
    {
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.trend"));

        var read = await _svc.GetDefaultAsync(Main);

        Assert.Equal(1, read!.Revision);
        Assert.Equal("icr.trend", Assert.Single(read.Panels).Type);
        Assert.Equal("org", read.Panels[0].Settings["node"]);
    }

    [Fact]
    public async Task TestASetNamingTheCurrentRevisionReplacesItAndRecordsTheNewAuthor()
    {
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));

        var replaced = await _svc.SaveDefaultAsync(Analyst, Main, Body(1, "vulnerabilities.sla"));

        Assert.Equal(2, replaced.Revision);
        var row = Assert.Single(Defaults());
        Assert.Equal((2, (int?)Analyst), (row.Revision, row.UpdatedById));
        Assert.NotNull(row.UpdatedAt);
        Assert.DoesNotContain("icr.headline", row.Layout);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task TestASetNamingAnotherRevisionIsStaleAndWritesNothing(int? revision)
    {
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));
        await _svc.SaveDefaultAsync(Admin, Main, Body(1, "icr.trend"));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveDefaultAsync(Admin, Main, Body(revision, "risks.panel")));

        Assert.True(ex.IsStale);
        var row = Assert.Single(Defaults());
        Assert.Equal(2, row.Revision);
        Assert.Contains("icr.trend", row.Layout);
    }

    [Fact]
    public async Task TestASetNamingARevisionOfARemovedDefaultIsStale()
    {
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));
        await _svc.ResetDefaultAsync(Admin, Main);

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveDefaultAsync(Admin, Main, Body(1, "risks.panel")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.Empty(Defaults());
    }

    // --- the unit rule (S61 §6.5, §10) ----------------------------------------------------------------------------

    [Theory]
    [InlineData("e:12")]
    [InlineData("scope")]
    public async Task TestADefaultNamingAUnitIsRefusedAndWritesNothing(string node)
    {
        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveDefaultAsync(Admin, Main, BodyWithNode(null, node, "icr.headline")));

        Assert.Equal(DashboardLayoutRules.DefaultLayoutNodeNotAllowed, ex.Code);
        Assert.False(ex.IsStale);
        Assert.Empty(Defaults());
    }

    /// <summary>Only a row edited by hand can name a unit; every user reads the default, so the read withholds it.</summary>
    [Fact]
    public async Task TestAStoredDefaultNamingAUnitIsReadWithoutIt()
    {
        Seed(ctx => ctx.DashboardDefaultLayouts.Add(new DashboardDefaultLayout
        {
            DashboardKey = Main, SchemaVersion = 1, Revision = 4,
            Layout = """{"schema":1,"panels":[{"id":"p1","type":"icr.trend","colSpan":6,"rowSpan":1,"settings":{"node":"e:4711","windowDays":"90"}}]}""",
            CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        }));

        var read = await _svc.GetDefaultAsync(Main);

        var panel = Assert.Single(read!.Panels);
        Assert.Equal(4, read.Revision);
        Assert.False(panel.Settings.ContainsKey("node"));
        Assert.Equal("90", panel.Settings["windowDays"]);
    }

    [Fact]
    public async Task TestAnUnreadableStoredDefaultReadsAsEmptyWithItsRevisionSoItCanBeReplaced()
    {
        Seed(ctx => ctx.DashboardDefaultLayouts.Add(new DashboardDefaultLayout
        {
            DashboardKey = Main, SchemaVersion = 1, Revision = 5, Layout = "not json",
            CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        }));

        var read = await _svc.GetDefaultAsync(Main);

        Assert.Equal(5, read!.Revision);
        Assert.Empty(read.Panels);
        Assert.Equal(6, (await _svc.SaveDefaultAsync(Admin, Main, Body(5, "risks.panel"))).Revision);
    }

    // --- remove ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestRemoveDeletesTheDefaultAndIsIdempotent()
    {
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));

        await _svc.ResetDefaultAsync(Admin, Main);
        await _svc.ResetDefaultAsync(Admin, Main);

        Assert.Empty(Defaults());
        Assert.Null(await _svc.GetDefaultAsync(Main));
        Assert.Equal(1, (await _svc.SaveDefaultAsync(Admin, Main, Body(null, "risks.panel"))).Revision);
    }

    /// <summary>The default and the users' own layouts are separate rows: neither write touches the other (§6.5).</summary>
    [Fact]
    public async Task TestTheDefaultNeverTouchesAUsersOwnLayout()
    {
        await _svc.SaveAsync(Analyst, Main, Encoding.UTF8.GetBytes(
            """{"schema":1,"panels":[{"id":"p1","type":"icr.trend","colSpan":6,"rowSpan":1,"settings":{"node":"e:12"}}]}"""));

        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "risks.panel"));
        Assert.Equal("icr.trend", Assert.Single((await _svc.GetAsync(Analyst, Main))!.Panels).Type);
        Assert.Null(await _svc.GetAsync(Admin, Main));

        await _svc.ResetDefaultAsync(Admin, Main);
        Assert.Equal("e:12", Assert.Single((await _svc.GetAsync(Analyst, Main))!.Panels).Settings["node"]);

        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "risks.panel"));
        await _svc.ResetAsync(Analyst, Main);
        Assert.Single(Defaults());
    }

    // --- reach (S61 §6.2) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheReachCountsEnabledUsersWithoutALayoutOfTheirOwn()
    {
        Assert.Equal(3, (await _svc.GetDefaultReachAsync(Main)).UsersWithoutOwnLayout);

        await _svc.SaveAsync(Analyst, Main, Body(null, "risks.panel"));
        await _svc.SaveAsync(Disabled, Main, Body(null, "risks.panel"));
        Assert.Equal(2, (await _svc.GetDefaultReachAsync(Main)).UsersWithoutOwnLayout);

        // The default itself is no user's layout: setting it does not change who it reaches.
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));
        Assert.Equal(2, (await _svc.GetDefaultReachAsync(Main)).UsersWithoutOwnLayout);

        await _svc.ResetAsync(Analyst, Main);
        Assert.Equal(3, (await _svc.GetDefaultReachAsync(Main)).UsersWithoutOwnLayout);
    }

    // --- audit (S61 §7.1.1, §10) ----------------------------------------------------------------------------------

    /// <summary>
    /// Configuration, so every write is in the field-level trail: the create with the layout and who set it, the
    /// replacement's changed columns, and the removal with the layout it removed.
    /// </summary>
    [Fact]
    public async Task TestEverySetAndRemoveIsInTheAuditTrail()
    {
        await _svc.SaveDefaultAsync(Admin, Main, Body(null, "icr.headline"));
        await _svc.SaveDefaultAsync(Analyst, Main, Body(1, "risks.panel"));
        await _svc.ResetDefaultAsync(Admin, Main);

        using var db = OpenContext();
        var trail = db.Audits.AsNoTracking().Where(a => a.TableName == nameof(DashboardDefaultLayout)).OrderBy(a => a.Id).ToList();

        Assert.Equal(["Create", "Update", "Delete"], trail.Select(a => a.Type));
        Assert.Contains("icr.headline", trail[0].NewValues);
        Assert.Contains(nameof(DashboardDefaultLayout.UpdatedById), trail[0].NewValues);
        Assert.Contains(nameof(DashboardDefaultLayout.Layout), trail[1].AffectedColumns);
        Assert.Contains(nameof(DashboardDefaultLayout.UpdatedById), trail[1].AffectedColumns);
        Assert.Contains("icr.headline", trail[1].OldValues);
        Assert.Contains("risks.panel", trail[1].NewValues);
        Assert.Contains("risks.panel", trail[2].OldValues);
    }

    // --- logging (S61 §10) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSetAndRemoveAreLoggedWithTheUserAndPanelCountButNeverTheLayout()
    {
        const string marker = "LayoutContentMarker";
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Sink(events)).CreateLogger();
        var svc = new DashboardLayoutsService(logger, GetService<IDalService>());
        var body = Encoding.UTF8.GetBytes("""
            {"schema":1,"panels":[
              {"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"settings":{"node":"org","series":"MARKER"}},
              {"id":"p2","type":"risks.panel","colSpan":6,"rowSpan":2,"settings":{}}]}
            """.Replace("MARKER", marker));

        await svc.SaveDefaultAsync(Admin, Main, body);
        await svc.ResetDefaultAsync(Admin, Main);

        var set = Assert.Single(events, e => e.MessageTemplate.Text.Contains("set the organisation default"));
        Assert.Equal(LogEventLevel.Information, set.Level);
        Assert.Equal("7", set.Properties["User"].ToString());
        Assert.Equal("2", set.Properties["Panels"].ToString());

        var removed = Assert.Single(events, e => e.MessageTemplate.Text.Contains("removed the organisation default"));
        Assert.Equal(LogEventLevel.Information, removed.Level);
        Assert.Equal("2", removed.Properties["Panels"].ToString());

        Assert.DoesNotContain(events, e => e.RenderMessage().Contains(marker) ||
                                           e.Properties.Values.Any(v => v.ToString().Contains(marker)));
    }

    private sealed class Sink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }
}
