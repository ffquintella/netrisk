using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Model.RiskIndex;
using ServerServices.Integrations.Tenable;
using ServerServices.RiskIndex;
using ServerServices.RiskIndex.Read;
using Xunit;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// T623 (S39 §8.1, §8.6; S40 §5.12): a scanner another one replaced — its last readings 45 days old, past its 30-day
/// window — is reported among "Fontes obsoletas", and listed by that item, only for the objects nothing newer reads. Where a
/// current reading of another source keeps the same object and category assessed, the old reading is superseded there,
/// exactly as it is for the row's state.
/// </summary>
[TestSubject(typeof(RiskIndexReadService))]
public class RiskIndexSupersededSourceReadTest : RiskIndexSeedTestBase
{
    private static readonly DateTime Pilot = new(2026, 9, 1, 5, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Retired = Now.AddDays(-45);

    private IRiskIndexReadService Service => GetService<IRiskIndexReadService>();

    public RiskIndexSupersededSourceReadTest()
    {
        var p = new RiskIndexParameters
        {
            EnabledSources = RiskIndexSources.DefaultEnabled().Append(RiskIndexSources.TenableVm).ToList()
        };
        SeedUnscoped(ctx =>
        {
            ctx.RiskIndexProfiles.Add(new RiskIndexProfile
            {
                Id = 1, Version = 1, Name = "Pilot", Mode = RiskIndexMode.Interim, Status = RiskIndexProfileStatus.Active,
                Parameters = RiskIndexParametersJson.Serialize(p), Justification = "pilot", SubmittedAt = Pilot.AddDays(-7),
                ApprovedAt = Pilot.AddDays(-1), CommitteeDecisionRef = "CRTI-2026-09", EffectiveFrom = Pilot,
                CreatedAt = Pilot.AddDays(-10)
            });

            // The scanner stopped 45 days ago, on every host it read — and so did the other importer on DB-02.
            foreach (var f in ctx.Vulnerabilities.Where(v => v.HostId == Db || v.ImportSource == "nessus"))
                f.LastDetection = Retired;

            // DB-02: its replacement scans it now, on the same factor (EXP.V).
            ctx.Vulnerabilities.Add(Finding(Db, TenableNormalizer.ImporterName, cvss3: 7.5f, cve: "CVE-2026-0002"));

            // ACCEPTED: a current device score, another factor of the same category (EXP.D).
            var accepted = ctx.Hosts.Single(h => h.Id == Accepted);
            accepted.RiskScore = 20;
            accepted.RiskScoreUpdatedAt = Now.AddDays(-1);
        });
    }

    private static RiskIndexCaller Committee() =>
        new(1, false, new HashSet<string>(new[] { RiskIndexPermissions.View, RiskIndexPermissions.Approve }
            .Concat(RiskIndexModulePermissions.All)));

    private void Snapshot() =>
        Assert.Equal(RiskIndexSnapshotResult.Written, GetService<IRiskIndexSnapshotService>().RunAsync(Now).GetAwaiter().GetResult().Result);

    private Task<(IReadOnlyList<RiskIndexObjectRowDto> Rows, int Total)> List(string filter) =>
        Service.GetObjectsAsync("org", null, new RiskIndexObjectQuery(filter, PageSize: 500), Committee());

    private static RiskIndexObjectRowDto Exp(IEnumerable<RiskIndexObjectRowDto> rows, int host) =>
        rows.Single(r => r.Object.Object == new RiskIndexObjectRef(RiskIndexObjectKind.Host, host.ToString()) &&
                         r.Category == RiskIndexCategory.Exp);

    [Fact]
    public async Task TestAReplacedScannerIsStaleOnlyWhereNothingNewerReadsTheObject()
    {
        Snapshot();

        var quality = await Service.GetQualityAsync("org", null, Committee());
        var reads = await List("source=" + RiskIndexSources.TenableNessus);
        var stale = await List("staleSource=" + RiskIndexSources.TenableNessus);
        var all = await List("category=Exp");

        // BKP-04 has nothing newer: the scanner is stale, dated by its freshest reading.
        var source = Assert.Single(quality.StaleSources, s => s.SourceKey == RiskIndexSources.TenableNessus);
        Assert.Equal(Retired, source.LastReadingUtc);
        var row = Assert.Single(stale.Rows);
        Assert.Equal((Bkp.ToString(), RiskIndexCategory.Exp, RiskIndexObjectState.Stale),
            (row.Object.Object.Ref, row.Category, row.State));

        // ACCEPTED: the scanner still reads it, but the current device score keeps it assessed, so it is not in the list.
        Assert.Equal(RiskIndexObjectState.Assessed, Exp(reads.Rows, Accepted).State);
        // DB-02: the replacement's finding dates the host's one EXP.V reading, which is now the replacement's.
        Assert.Equal(RiskIndexObjectState.Assessed, Exp(all.Rows, Db).State);
        Assert.Contains(RiskIndexSources.TenableVm, Exp(all.Rows, Db).Sources);
        Assert.DoesNotContain(RiskIndexSources.TenableNessus, Exp(all.Rows, Db).Sources);
    }

    [Fact]
    public async Task TestAScannerReplacedOnEveryObjectItReadIsNotStale()
    {
        SeedUnscoped(ctx =>
        {
            var bkp = ctx.Hosts.Single(h => h.Id == Bkp);
            bkp.RiskScore = 15;
            bkp.RiskScoreUpdatedAt = Now.AddDays(-1);
        });
        Snapshot();

        var quality = await Service.GetQualityAsync("org", null, Committee());
        var reads = await List("source=" + RiskIndexSources.TenableNessus);

        // Every one of its readings is stale, and every one stands beside a current reading of the same object and category.
        Assert.All(reads.Rows.Where(r => r.Category == RiskIndexCategory.Exp),
            r => Assert.Equal(RiskIndexObjectState.Assessed, r.State));
        Assert.DoesNotContain(quality.StaleSources, s => s.SourceKey == RiskIndexSources.TenableNessus);
        Assert.Empty((await List("staleSource=" + RiskIndexSources.TenableNessus)).Rows);
    }

    [Fact]
    public async Task TestAStaleSourceOutsideTheProfileIsNeverListed()
    {
        SeedUnscoped(ctx =>
        {
            var profile = ctx.RiskIndexProfiles.Single();
            profile.Parameters = RiskIndexParametersJson.Serialize(new RiskIndexParameters
            {
                EnabledSources = RiskIndexSources.DefaultEnabled().Append(RiskIndexSources.TenableVm)
                    .Where(s => s != RiskIndexSources.TenableNessus).ToList()
            });
        });
        Snapshot();

        var quality = await Service.GetQualityAsync("org", null, Committee());
        var reads = await List("source=" + RiskIndexSources.TenableNessus);

        // Switched off, the retired scanner reads nothing and is never reported, whatever its findings' age.
        Assert.DoesNotContain(quality.StaleSources, s => s.SourceKey == RiskIndexSources.TenableNessus);
        Assert.Empty(reads.Rows);
    }
}
