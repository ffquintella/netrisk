using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Contracts.Data;
using Contracts.Importers;
using DAL.Context;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using ServerServices.Plugins.Data;
using Xunit;

namespace ServerServices.Tests.Plugins;

/// <summary>
/// T611: the reader's SQL on the real MySQL provider, with no connection opened. The in-memory provider runs anything, so
/// this is where a projection that MariaDB cannot express, or that reads a column a plugin must not have, is caught. The
/// same queries against a real MariaDB need Docker.
/// </summary>
[TestSubject(typeof(PluginRecordQueries))]
public class PluginRecordQueriesMariaDbTranslationTest
{
    private static AuditableContext MariaDbContext(EntityScope scope) => new(new DbContextOptionsBuilder<NRDbContext>()
        .UseMySql("server=localhost;database=none;uid=x;pwd=x", ServerVersion.Parse("10.11.0-mariadb"))
        .Options) { EntityScope = scope };

    /// <summary>Every family with every filter set, as the reader builds it.</summary>
    private static Dictionary<string, string> Sql(AuditableContext db, bool detail)
    {
        var day = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        return new Dictionary<string, string>
        {
            ["risks"] = PluginRecordQueries.Project(db, PluginRecordQueries.Filter(db, new PluginRiskQuery
                { AfterId = 5, Status = "New", EntityId = 10, UpdatedSince = day }).Take(101), detail).ToQueryString(),
            ["vulnerabilities"] = PluginRecordQueries.Project(PluginRecordQueries.Filter(db, new PluginVulnerabilityQuery
            {
                AfterId = 5, Status = "Open", EntityId = 10, HostId = 7, DetectedSince = day, MinimumSeverity = NormalizedSeverity.High
            }).Take(101), detail).ToQueryString(),
            ["incidents"] = PluginRecordQueries.Project(PluginRecordQueries.Filter(db, new PluginIncidentQuery
                { AfterId = 5, Status = "Open", EntityId = 10, ReportedSince = day, MinimumSeverity = NormalizedSeverity.High })
                .Take(101), detail).ToQueryString(),
            ["hosts"] = PluginRecordQueries.Project(PluginRecordQueries.Filter(db, new PluginHostQuery
                { AfterId = 5, Status = "Active", EntityId = 10, VerifiedSince = day }).Take(101), detail).ToQueryString()
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryFamilyTranslatesWithTheScopeTheOrderAndTheLimit(bool detail)
    {
        using var db = MariaDbContext(EntityScope.ForEntities([10, 11]));

        foreach (var (family, sql) in Sql(db, detail))
        {
            Assert.DoesNotContain("LATERAL", sql, StringComparison.OrdinalIgnoreCase);
            Assert.True(Regex.IsMatch(sql, @"`entity_?id` IN \(10, 11\)", RegexOptions.IgnoreCase), $"{family} is not scoped:\n{sql}");
            Assert.Matches(new Regex("ORDER BY `[a-z0-9]+`.`id`", RegexOptions.IgnoreCase), sql);
            Assert.Contains("LIMIT", sql, StringComparison.Ordinal);
        }
    }

    /// <summary>The columns of the "Never" list are not read from the database at all, granted or not.</summary>
    [Fact]
    public void NoForbiddenColumnIsRead()
    {
        using var db = MariaDbContext(EntityScope.Unrestricted);
        string[] forbidden =
        [
            "notes", "comments", "comment", "details", "importhash", "importsource", "macaddress", "properties", "analystid", "owner",
            "manager", "submittedby", "reportedby", "reportedbyid", "createdbyid", "updatedbyid", "assignedtoid", "report", "teamid",
            "fixteamid"
        ];

        foreach (var (family, sql) in Sql(db, detail: true))
        {
            // The older tables spell their columns AnalystId and the newer ones analyst_id.
            var columns = Regex.Matches(sql, "`([^`]+)`").Select(m => m.Groups[1].Value.Replace("_", "").ToLowerInvariant()).ToHashSet();
            Assert.Contains("id", columns);
            Assert.Empty(columns.Intersect(forbidden).Select(c => $"{family} reads {c}"));
        }
    }

    /// <summary>A summary grant does not fetch the detail columns and then drop them: they never leave the database.</summary>
    [Theory]
    [InlineData("risks", "assessment")]
    [InlineData("vulnerabilities", "description")]
    [InlineData("incidents", "recommendations")]
    [InlineData("hosts", "ip")]
    public void ASummaryDoesNotReadTheDetailColumns(string family, string column)
    {
        using var db = MariaDbContext(EntityScope.Unrestricted);

        Assert.Matches(new Regex($"`{column}`", RegexOptions.IgnoreCase), Sql(db, detail: true)[family]);
        Assert.DoesNotMatch(new Regex($"`{column}`", RegexOptions.IgnoreCase), Sql(db, detail: false)[family]);
    }
}
