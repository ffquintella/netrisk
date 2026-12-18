using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Context;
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
/// M71, T452 (S61 §8.1, §10) — <see cref="DashboardLayoutsService"/>: create, replace and reset; the revision a save must
/// name (stale when it is not the current one, including the loser of a simultaneous save); one user's layout invisible
/// and untouchable to another; the unknown key; and the log lines, which carry the user and the panel count, never the
/// layout. The shape rules are <see cref="DashboardLayoutValidator"/>'s and its own test's.
/// </summary>
[TestSubject(typeof(DashboardLayoutsService))]
public class DashboardLayoutsServiceInMemoryTest : InMemoryServiceTestBase
{
    private const int Alice = 7;
    private const int Bob = 8;
    private const string Main = DashboardLayoutRules.MainKey;

    private readonly IDashboardLayoutsService _svc;

    public DashboardLayoutsServiceInMemoryTest()
    {
        _svc = GetService<IDashboardLayoutsService>();

        Seed(ctx =>
        {
            ctx.Users.Add(new User { Value = Alice, Name = "Alice", Type = "local", Email = "a@example.invalid", Password = [1], Enabled = true });
            ctx.Users.Add(new User { Value = Bob, Name = "Bob", Type = "local", Email = "b@example.invalid", Password = [1], Enabled = true });
        });
    }

    private static ReadOnlyMemory<byte> Body(int? revision, params string[] types)
    {
        var panels = types.Select((t, i) =>
            "{\"id\":\"p" + (i + 1) + "\",\"type\":\"" + t + "\",\"colSpan\":6,\"rowSpan\":2,\"settings\":{\"node\":\"org\"}}");

        return Encoding.UTF8.GetBytes("{\"schema\":1,\"revision\":" + (revision?.ToString() ?? "null") + ",\"panels\":["
                                      + string.Join(",", panels) + "]}");
    }

    private List<UserDashboardLayout> Rows()
    {
        using var db = OpenContext();
        return db.UserDashboardLayouts.AsNoTracking().OrderBy(l => l.UserId).ToList();
    }

    // --- read -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestACallerWithoutALayoutReadsNone()
    {
        Assert.Null(await _svc.GetAsync(Alice, Main));
    }

    [Fact]
    public async Task TestAnUnknownKeyIsNotFoundOnEveryOperation()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetAsync(Alice, "other"));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.SaveAsync(Alice, "other", Body(null, "risks.panel")));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.ResetAsync(Alice, "Main"));
        Assert.Empty(Rows());
    }

    // --- create and replace ---------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAFirstSaveCreatesRevision1()
    {
        var saved = await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline", "risks.panel"));

        Assert.Equal(Main, saved.Key);
        Assert.Equal(1, saved.Schema);
        Assert.Equal(1, saved.Revision);
        Assert.Equal(DateTimeKind.Utc, saved.UpdatedAtUtc.Kind);
        Assert.Equal(["icr.headline", "risks.panel"], saved.Panels.Select(p => p.Type));

        var row = Assert.Single(Rows());
        Assert.Equal((Alice, Main, 1, 1), (row.UserId, row.DashboardKey, row.SchemaVersion, row.Revision));
        Assert.Null(row.UpdatedAt);
        Assert.StartsWith("""{"schema":1,"panels":[{"id":"p1","type":"icr.headline""", row.Layout);

        var read = await _svc.GetAsync(Alice, Main);
        Assert.Equal(1, read!.Revision);
        Assert.Equal(saved.Panels.Select(p => (p.Id, p.Type, p.ColSpan, p.RowSpan, p.Settings["node"])),
            read.Panels.Select(p => (p.Id, p.Type, p.ColSpan, p.RowSpan, p.Settings["node"])));
    }

    [Fact]
    public async Task TestASaveNamingTheCurrentRevisionReplacesTheLayoutAndBumpsIt()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));

        var replaced = await _svc.SaveAsync(Alice, Main, Body(1, "vulnerabilities.sla", "risks.overtime"));

        Assert.Equal(2, replaced.Revision);
        Assert.Equal(["vulnerabilities.sla", "risks.overtime"], replaced.Panels.Select(p => p.Type));
        var row = Assert.Single(Rows());
        Assert.Equal(2, row.Revision);
        Assert.NotNull(row.UpdatedAt);
        Assert.Contains("vulnerabilities.sla", row.Layout);
        Assert.DoesNotContain("icr.headline", row.Layout);
    }

    // --- optimistic concurrency -----------------------------------------------------------------------------------

    [Fact]
    public async Task TestCreatingWhenALayoutExistsIsStaleAndWritesNothing()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveAsync(Alice, Main, Body(null, "risks.panel")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.True(ex.IsStale);
        var row = Assert.Single(Rows());
        Assert.Equal(1, row.Revision);
        Assert.Contains("icr.headline", row.Layout);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task TestASaveNamingAnotherRevisionIsStaleAndWritesNothing(int revision)
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));
        await _svc.SaveAsync(Alice, Main, Body(1, "icr.trend"));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveAsync(Alice, Main, Body(revision, "risks.panel")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        var row = Assert.Single(Rows());
        Assert.Equal(2, row.Revision);
        Assert.Contains("icr.trend", row.Layout);
    }

    [Fact]
    public async Task TestASaveNamingARevisionOfALayoutThatWasResetIsStale()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));
        await _svc.ResetAsync(Alice, Main);

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveAsync(Alice, Main, Body(1, "risks.panel")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        Assert.Empty(Rows());
    }

    /// <summary>
    /// The revision check and the write are not one statement: another session can save in between. The revision is the
    /// concurrency token, so that write updates no row and the loser is told it is stale (S61 criterion 10).
    /// </summary>
    [Fact]
    public async Task TestTheLoserOfTwoSimultaneousSavesIsStale()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));
        var dal = GetService<IDalService>();
        var racing = new DashboardLayoutsService(Substitute(), new RacingDal(dal, () =>
        {
            // The other session: reads revision 1 too, and commits first.
            using var other = dal.GetContext();
            var row = other.UserDashboardLayouts.Single(l => l.UserId == Alice);
            row.Layout = DashboardLayoutValidator.ToStoredJson([]);
            row.Revision = 2;
            other.SaveChanges();
        }));

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => racing.SaveAsync(Alice, Main, Body(1, "risks.panel")));

        Assert.Equal(DashboardLayoutRules.LayoutStale, ex.Code);
        var stored = Assert.Single(Rows());
        Assert.Equal(2, stored.Revision);
        Assert.DoesNotContain("risks.panel", stored.Layout);
    }

    // --- shape refusals -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnInvalidLayoutIsRefusedWithItsCodeAndWritesNothing()
    {
        var tooMany = Body(null, Enumerable.Repeat("icr.headline", DashboardLayoutRules.MaxPanels + 1).ToArray());

        var ex = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(() => _svc.SaveAsync(Alice, Main, tooMany));
        var invalid = await Assert.ThrowsAsync<DashboardLayoutRefusedException>(
            () => _svc.SaveAsync(Alice, Main, Encoding.UTF8.GetBytes("""{"schema":1,"panels":[],"userId":8}""")));

        Assert.Equal(DashboardLayoutRules.LayoutTooManyPanels, ex.Code);
        Assert.Equal(DashboardLayoutRules.LayoutInvalid, invalid.Code);
        Assert.Empty(Rows());
    }

    // --- isolation between users (S61 §10: no IDOR) ---------------------------------------------------------------

    [Fact]
    public async Task TestEachUserReadsWritesAndResetsOnlyTheirOwnLayout()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));

        Assert.Null(await _svc.GetAsync(Bob, Main));

        // Bob's first save is a create of his own row, not a stale write against Alice's.
        var bobs = await _svc.SaveAsync(Bob, Main, Body(null, "risks.panel"));
        Assert.Equal(1, bobs.Revision);

        await _svc.SaveAsync(Alice, Main, Body(1, "icr.trend"));
        await _svc.ResetAsync(Bob, Main);

        var alices = await _svc.GetAsync(Alice, Main);
        Assert.Equal(2, alices!.Revision);
        Assert.Equal("icr.trend", Assert.Single(alices.Panels).Type);
        Assert.Null(await _svc.GetAsync(Bob, Main));
        Assert.Equal(Alice, Assert.Single(Rows()).UserId);
    }

    // --- reset ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestResetDeletesTheLayoutAndIsIdempotent()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));

        await _svc.ResetAsync(Alice, Main);
        await _svc.ResetAsync(Alice, Main);

        Assert.Empty(Rows());
        Assert.Null(await _svc.GetAsync(Alice, Main));
        Assert.Equal(1, (await _svc.SaveAsync(Alice, Main, Body(null, "risks.panel"))).Revision);
    }

    /// <summary>A reset racing a save still leaves the user with no layout: it means "none of mine", not "that revision".</summary>
    [Fact]
    public async Task TestAResetRacingASaveStillRemovesTheLayout()
    {
        await _svc.SaveAsync(Alice, Main, Body(null, "icr.headline"));
        var dal = GetService<IDalService>();
        var racing = new DashboardLayoutsService(Substitute(), new RacingDal(dal, () =>
        {
            using var other = dal.GetContext();
            other.UserDashboardLayouts.Single(l => l.UserId == Alice).Revision = 2;
            other.SaveChanges();
        }));

        await racing.ResetAsync(Alice, Main);

        Assert.Empty(Rows());
    }

    // --- a stored row edited by hand ------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnUnreadableStoredLayoutReadsAsEmptyWithItsRevisionSoItCanBeOverwritten()
    {
        Seed(ctx => ctx.UserDashboardLayouts.Add(new UserDashboardLayout
        {
            UserId = Alice, DashboardKey = Main, SchemaVersion = 1, Revision = 5,
            Layout = """{"schema":1,"panels":[{"id":"P!","type":"x","colSpan":5,"rowSpan":1}]}""",
            CreatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        }));

        var read = await _svc.GetAsync(Alice, Main);

        Assert.Equal(5, read!.Revision);
        Assert.Empty(read.Panels);
        Assert.Equal(6, (await _svc.SaveAsync(Alice, Main, Body(5, "risks.panel"))).Revision);
    }

    // --- logging (S61 §10) ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TestSaveAndResetAreLoggedWithTheUserAndPanelCountButNeverTheLayout()
    {
        const string marker = "LayoutContentMarker";
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new Sink(events)).CreateLogger();
        var dal = GetService<IDalService>();
        var svc = new DashboardLayoutsService(logger, dal);
        var body = Encoding.UTF8.GetBytes("""
            {"schema":1,"panels":[
              {"id":"p1","type":"icr.headline","colSpan":3,"rowSpan":1,"settings":{"node":"MARKER"}},
              {"id":"p2","type":"risks.panel","colSpan":6,"rowSpan":2,"settings":{}}]}
            """.Replace("MARKER", marker));

        await svc.SaveAsync(Alice, Main, body);
        await svc.ResetAsync(Alice, Main);

        var saved = Assert.Single(events, e => e.MessageTemplate.Text.Contains("saved dashboard layout"));
        Assert.Equal(LogEventLevel.Information, saved.Level);
        Assert.Equal("7", saved.Properties["User"].ToString());
        Assert.Equal("2", saved.Properties["Panels"].ToString());

        var reset = Assert.Single(events, e => e.MessageTemplate.Text.Contains("reset dashboard layout"));
        Assert.Equal(LogEventLevel.Information, reset.Level);
        Assert.Equal("7", reset.Properties["User"].ToString());
        Assert.Equal("2", reset.Properties["Panels"].ToString());

        Assert.DoesNotContain(events, e => e.RenderMessage().Contains(marker) ||
                                           e.Properties.Values.Any(v => v.ToString().Contains(marker)));
    }

    // --- helpers --------------------------------------------------------------------------------------------------

    private static ILogger Substitute() => new LoggerConfiguration().CreateLogger();

    private sealed class Sink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            lock (events) events.Add(logEvent);
        }
    }

    /// <summary>Runs <paramref name="other"/> once, just before the service under test saves — the other session's write.</summary>
    private sealed class RacingDal(IDalService inner, Action other) : IDalService
    {
        private bool _raced;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false)
        {
            var context = inner.GetContext(withIdentity, bypassEntityScope);
            context.SavingChanges += (_, _) =>
            {
                if (_raced) return;
                _raced = true;
                other();
            };
            return context;
        }

        public EntityScope GetCurrentEntityScope() => inner.GetCurrentEntityScope();
    }
}
