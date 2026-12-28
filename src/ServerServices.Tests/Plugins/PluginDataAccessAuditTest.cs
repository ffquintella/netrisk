using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Contracts.Data;
using Contracts.Secrets;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Plugins;
using NSubstitute;
using Serilog.Events;
using ServerServices.Plugins.Data;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T612 (S79 D3.7): one row and one log line per call, allowed or denied, with no content in either — and no read at all
/// when the row cannot be written. That the table takes no update and no delete is <c>PluginGrantRecorderTest</c>'s, and,
/// for the database's own triggers, <c>DAL.IntegrationTests/PluginEventTablesAreAppendOnlyTests</c>.
/// </summary>
[TestSubject(typeof(PluginDataAccessRecorder))]
public class PluginDataAccessAuditTest
{
    private readonly PluginDataTestKit _kit = new();

    private LogEvent[] Lines() => _kit.LogEvents
        .Where(e => e.MessageTemplate.Text.StartsWith("plugin.data.read ;", StringComparison.Ordinal)).ToArray();

    [Fact]
    public async Task AReadWhoseAuditRowFailsIsRefused()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();
        _kit.Dal.AccessRowsFail = true;

        Func<Task>[] calls =
        [
            () => query.Data.ListRisksAsync(new PluginRiskQuery()), () => query.Data.GetRiskAsync(1),
            () => query.Data.GetIncidentAsync(1), () => query.Data.GetCallerPermissionsAsync(),
            () => query.Http!.SendAsync(new PluginHttpRequest { Method = "GET", Url = "https://api.example.com/" })
        ];
        foreach (var call in calls) await Assert.ThrowsAsync<PluginDataUnavailableException>(call);

        Assert.Empty(_kit.Rows());
        Assert.Empty(_kit.Network.Requests); // an outbound request is recorded before it leaves, so it never left
        Assert.Empty(Lines());
        Assert.Equal(calls.Length, _kit.LogEvents.Count(e =>
            e.Level == LogEventLevel.Error && e.MessageTemplate.Text.StartsWith("plugin.data.unrecorded", StringComparison.Ordinal)));

        // The refusal is of the read, not of the plugin: the next one that can be recorded is served.
        _kit.Dal.AccessRowsFail = false;
        Assert.NotNull(await query.Data.GetRiskAsync(1));
        Assert.Single(_kit.Rows());
    }

    /// <summary>A denial stays a denial when it cannot be recorded.</summary>
    [Fact]
    public async Task ADeniedReadWhoseRowFailsIsStillDenied()
    {
        await _kit.GrantAsync((PluginCapabilityIds.HostsRead, null));
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();
        _kit.Dal.AccessRowsFail = true;

        await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetRiskAsync(1));
    }

    [Fact]
    public async Task EveryCallLeavesOneRowAndOneLine()
    {
        await _kit.GrantAsync((PluginCapabilityIds.HostsRead, null), (PluginCapabilityIds.IncidentsRead, null),
            (PluginCapabilityIds.VulnerabilitiesRead, null), (PluginCapabilityIds.PermissionsRead, null));
        _kit.FaceId.IsFaceIDPluginEnabled().Returns(true);
        _kit.ActAsGlobalUser("hosts", "incident_management");
        var before = DateTime.UtcNow;
        await using (var query = await _kit.OpenAsync(limits: new PluginDataLimits { Calls = 6 }))
        {
            await query.Data.ListHostsAsync(new PluginHostQuery { Status = "Active" });
            await query.Data.GetHostAsync(99);
            await query.Data.GetCallerPermissionsAsync();
            await Assert.ThrowsAsync<PluginCapabilityDeniedException>(() => query.Data.GetRiskAsync(1));
            await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => query.Data.GetVulnerabilityAsync(1));
            await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => query.Data.GetIncidentAsync(1));
            await Assert.ThrowsAsync<PluginBudgetExceededException>(() => query.Data.GetHostAsync(1));
        }

        var rows = _kit.Rows();
        Assert.Equal(
        [
            ("data.hosts.read", PluginDataAccessOperation.List, PluginDataAccessOutcome.Allowed, 4),
            ("data.hosts.read", PluginDataAccessOperation.Get, PluginDataAccessOutcome.Allowed, 0),
            ("data.permissions.read", PluginDataAccessOperation.CallerPermissions, PluginDataAccessOutcome.Allowed, 0),
            ("data.risks.read", PluginDataAccessOperation.Get, PluginDataAccessOutcome.DeniedGrant, 0),
            ("data.vulnerabilities.read", PluginDataAccessOperation.Get, PluginDataAccessOutcome.DeniedPermission, 0),
            ("data.incidents.read", PluginDataAccessOperation.Get, PluginDataAccessOutcome.DeniedFaceId, 0),
            ("data.hosts.read", PluginDataAccessOperation.Get, PluginDataAccessOutcome.BudgetExceeded, 0)
        ], rows.Select(r => (r.Capability, r.Operation, r.Outcome, r.RowCount)));

        Assert.All(rows, r =>
        {
            Assert.Equal((_kit.InstallationId, 1, "everything", null), (r.PluginInstallationId, r.UserId, r.SourceId, r.TargetHost));
            Assert.InRange(r.CreatedAt, before, DateTime.UtcNow);
        });
        Assert.Matches("^[0-9a-f]{32}$", Assert.Single(rows.Select(r => r.CorrelationId).Distinct())!);

        Assert.Equal(rows.Length, Lines().Length);
        Assert.All(Lines(), l => Assert.Equal(LogEventLevel.Information, l.Level));
        Assert.Equal("plugin.data.read ; plugin=\"example.reader\" user=1 capability=\"data.hosts.read\" rows=4 outcome=Allowed",
            Lines()[0].RenderMessage());
    }

    /// <summary>Two queries of one user are told apart by the correlation id.</summary>
    [Fact]
    public async Task EachQueryHasItsOwnCorrelationId()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using (var one = await _kit.OpenAsync()) await one.Data.GetHostAsync(1);
        await using (var two = await _kit.OpenAsync()) await two.Data.GetHostAsync(1);

        Assert.Equal(2, _kit.Rows().Select(r => r.CorrelationId).Distinct().Count());
    }

    /// <summary>
    /// What was read, what was asked and where a request went stay out of the row, out of the log and out of the generic
    /// audit trail that every save also writes to.
    /// </summary>
    [Fact]
    public async Task NoContentReachesTheTrail()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var db = _kit.Dal.GetContext(withIdentity: false, bypassEntityScope: true);
        var seeded = await db.AuditLogs.MaxAsync(a => a.Id); // the seed's own saves are in the trail, with their content
        await using var query = await _kit.OpenAsync();

        await query.Data.ListRisksAsync(new PluginRiskQuery { Status = "FILTER-VALUE" });
        await query.Data.ListRisksAsync(new PluginRiskQuery());
        await query.Data.GetRiskAsync(1);
        await query.Http!.SendAsync(new PluginHttpRequest
        {
            Method = "POST", Url = "https://api.example.com/PATH-VALUE?q=QUERY-VALUE", Body = "BODY-VALUE",
            Headers = { ["Authorization"] = "HEADER-VALUE" }
        });

        var trail = JsonSerializer.Serialize(_kit.Rows()) +
                    JsonSerializer.Serialize(await db.AuditLogs.AsNoTracking().Where(a => a.Id > seeded).ToListAsync()) +
                    string.Join('\n', _kit.LogEvents.Select(e => e.RenderMessage()));
        Assert.Contains("api.example.com", trail);
        foreach (var content in (string[])["FILTER-VALUE", "PATH-VALUE", "QUERY-VALUE", "BODY-VALUE", "HEADER-VALUE", "Risk 1", "REF-1", "an assessment"])
            Assert.DoesNotContain(content, trail);
    }

    /// <summary>A read the host cannot serve says so to the operator, and to the plugin only that it failed.</summary>
    [Fact]
    public async Task AFailedReadIsRecordedAndItsCauseStaysWithTheHost()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser(PluginDataTestKit.AllDataPermissions);
        await using var query = await _kit.OpenAsync();
        _kit.FaceId.IsFaceIDPluginEnabled().Returns<bool>(_ => throw new InvalidOperationException("server=db.example.com;pwd=x"));

        var refused = await Assert.ThrowsAsync<PluginDataUnavailableException>(() => query.Data.GetIncidentAsync(1));

        Assert.Null(refused.InnerException);
        Assert.DoesNotContain("db.example.com", refused.ToString());
        Assert.Equal(PluginDataAccessOutcome.Failed, Assert.Single(_kit.Rows()).Outcome);
        Assert.Single(_kit.LogEvents, e => e.Exception is InvalidOperationException);
    }

    // --- the administrator's log ---------------------------------------------------------------------

    [Fact]
    public async Task TheAccessLogIsPagedNewestFirstAndOnlyThatPlugins()
    {
        await _kit.GrantEverythingAsync();
        _kit.ActAsGlobalUser("hosts");
        await using (var query = await _kit.OpenAsync())
        {
            await query.Data.ListHostsAsync(new PluginHostQuery());
            await Assert.ThrowsAsync<PluginPermissionDeniedException>(() => query.Data.GetRiskAsync(1));
            await query.Http!.SendAsync(new PluginHttpRequest { Method = "GET", Url = "https://api.example.com/" });
        }

        var first = await _kit.Approvals.GetAccessLogAsync(PluginDataTestKit.PluginKey, 1, 2);
        var second = await _kit.Approvals.GetAccessLogAsync(PluginDataTestKit.PluginKey, 2, 2);

        Assert.Equal((1, 2, 3), (first.Page, first.PageSize, first.Total));
        Assert.Equal([PluginDataAccessOperation.OutboundHttp, PluginDataAccessOperation.Get], first.Items.Select(i => i.Operation));
        Assert.Equal(("api.example.com", "1.0.0", 1, "Example Person"),
            (first.Items[0].TargetHost, first.Items[0].PluginVersion, first.Items[0].UserId, first.Items[0].UserName));
        var oldest = Assert.Single(second.Items);
        Assert.Equal(("data.hosts.read", "everything", 4, PluginDataAccessOutcome.Allowed),
            (oldest.Capability, oldest.SourceId, oldest.RowCount, oldest.Outcome));

        Assert.Empty((await _kit.Approvals.GetAccessLogAsync("example.other", 1, 50)).Items);
    }

    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-3, 9999, 1, 200)]
    public async Task TheAccessLogBoundsItsPage(int page, int pageSize, int expectedPage, int expectedSize)
    {
        var log = await _kit.Approvals.GetAccessLogAsync(PluginDataTestKit.PluginKey, page, pageSize);
        Assert.Equal((expectedPage, expectedSize), (log.Page, log.PageSize));
    }
}
