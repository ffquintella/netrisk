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
using ServerServices.RiskIndex.Engine;
using Xunit;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// T624 (S39 §3.4 rule 9, §8.2): a profile declares a discontinued source superseded by its replacement. On an object the
/// replacement reads, the discontinued source's readings and findings do not enter — value, state, SLA or source — and
/// where the replacement has not reached the object they still count. A scan reading is labelled by the finding that dates it.
/// </summary>
[TestSubject(typeof(RiskIndexObjectCollector))]
public class RiskIndexSupersededSourcesTest : RiskIndexSeedTestBase
{
    private const int Both = 301, NessusOnly = 302, DeviceAndAes = 303, ChainOnly = 304, Labels = 305;
    private readonly Vulnerability _bothNessus, _bothTenable, _onlyNessus, _chainImporter, _appNessus, _processNessus;

    public RiskIndexSupersededSourcesTest()
    {
        _bothNessus = Finding(Both, "nessus", cvss3: 9.8f, cve: "CVE-2026-3001", sla: Now.AddDays(10));
        _bothTenable = Finding(Both, TenableNormalizer.ImporterName, cvss3: 5.0f, cve: "CVE-2026-3002", sla: Now.AddDays(10));
        _onlyNessus = Finding(NessusOnly, "nessus", cvss3: 9.8f, cve: "CVE-2026-3003");
        _chainImporter = Finding(ChainOnly, "openvas", cvss3: 9.8f, cve: "CVE-2026-3004");
        _appNessus = Finding(null, "nessus", cvss3: 9.8f, cve: "CVE-2026-3005", entity: Portal);
        _processNessus = Finding(null, "nessus", cvss3: 9.8f, cve: "CVE-2026-3006", entity: Enrolment);

        SeedUnscoped(ctx =>
        {
            ctx.Hosts.AddRange(Host(Both), Host(NessusOnly), Host(DeviceAndAes, riskScore: 90), Host(ChainOnly), Host(Labels));
            ctx.Vulnerabilities.AddRange(_bothNessus, _bothTenable, _onlyNessus, _chainImporter, _appNessus, _processNessus,
                Finding(ChainOnly, TenableNormalizer.ImporterName, cvss3: 4.0f, cve: "CVE-2026-3007"),
                Finding(null, TenableNormalizer.ImporterName, cvss3: 4.0f, cve: "CVE-2026-3008", entity: Portal),
                Finding(Labels, "nessus", cvss3: 6.0f, cve: "CVE-2026-3009", lastSeen: Now.AddDays(-1)),
                Finding(Labels, TenableNormalizer.ImporterName, cvss3: 6.0f, cve: "CVE-2026-3010", lastSeen: Now.AddDays(-40)));
            ctx.VendorScores.Add(new VendorScore
            {
                Source = VendorScoreSource.TenableAes, ConnectionId = 1, HostId = DeviceAndAes, EntityId = UnitX, Value = 300,
                ScaleMax = 1000, FirstCapturedAt = Now.AddDays(-20), LastCapturedAt = Now.AddDays(-1), CreatedAt = Now.AddDays(-20)
            });
        });
    }

    private static Host Host(int id, int? riskScore = null) => new()
    {
        Id = id, HostName = $"s-{id}", Ip = $"10.3.0.{id % 250}", EntityId = UnitX, Source = "test", Status = 1, Criticality = 3,
        RiskScore = riskScore, RiskScoreUpdatedAt = riskScore is null ? null : Now.AddDays(-1), RegistrationDate = Now.AddDays(-10)
    };

    private async Task<RiskIndexObjectSet> Collect(IReadOnlyDictionary<string, string> superseded, params string[] off)
    {
        var p = new RiskIndexParameters
        {
            EnabledSources = RiskIndexSources.DefaultEnabled().Concat([RiskIndexSources.TenableVm, RiskIndexSources.TenableAes])
                .Except(off).ToList(),
            SupersededSources = superseded
        };
        await using var db = OpenContext();
        return await RiskIndexObjectCollector.CollectAsync(db, p, RiskIndexMode.Interim, Now);
    }

    private static Dictionary<string, string> Map(params (string Source, string By)[] pairs) =>
        pairs.ToDictionary(x => x.Source, x => x.By);

    private static RiskIndexObjectRow Row(RiskIndexObjectSet set, RiskIndexObjectKind kind, int id, RiskIndexCategory category) =>
        set.Rows.Single(r => r.Key == new IcrObjectKey(kind, id.ToString()) && r.Category == category);

    private static RiskIndexObjectRow Exp(RiskIndexObjectSet set, int host) =>
        Row(set, RiskIndexObjectKind.Host, host, RiskIndexCategory.Exp);

    private static bool Scores(RiskIndexObjectRow row, Vulnerability finding) => row.Signals.Any(s => s.Id == $"finding:{finding.Id}");

    [Fact]
    public async Task TestASupersededSourceLeavesOnlyTheHostsItsReplacementReads()
    {
        var set = await Collect(Map((RiskIndexSources.TenableNessus, RiskIndexSources.TenableVm)));

        var both = Exp(set, Both);
        Assert.False(Scores(both, _bothNessus));
        Assert.True(Scores(both, _bothTenable));
        Assert.False(RiskIndexSourceBits.Has(both.SourceMask, RiskIndexSources.TenableNessus));
        var gov = Row(set, RiskIndexObjectKind.Host, Both, RiskIndexCategory.Gov);
        Assert.False(RiskIndexSourceBits.Has(gov.SourceMask, RiskIndexSources.TenableNessus));
        Assert.True(RiskIndexSourceBits.Has(gov.SourceMask, RiskIndexSources.TenableVm));

        // Where the replacement has not reached the host, the discontinued scanner still counts.
        var nessusOnly = Exp(set, NessusOnly);
        Assert.True(Scores(nessusOnly, _onlyNessus));
        Assert.Equal(RiskIndexSources.TenableNessus, Assert.Single(nessusOnly.Factors).Source);
    }

    [Fact]
    public async Task TestASupersessionIsInertWhileTheReplacementIsSwitchedOff()
    {
        var set = await Collect(Map((RiskIndexSources.TenableNessus, RiskIndexSources.TenableVm)), RiskIndexSources.TenableVm);

        Assert.True(Scores(Exp(set, Both), _bothNessus));
        Assert.True(RiskIndexSourceBits.Has(Exp(set, Both).SourceMask, RiskIndexSources.TenableNessus));
    }

    [Fact]
    public async Task TestNothingIsSupersededWithoutADeclaration()
    {
        var set = await Collect(Map());

        Assert.True(Scores(Exp(set, Both), _bothNessus));
        Assert.True(Scores(Exp(set, ChainOnly), _chainImporter));
    }

    [Fact]
    public async Task TestAChainSupersedesThroughTheReplacementsReplacement()
    {
        var set = await Collect(Map((RiskIndexSources.Importers, RiskIndexSources.TenableNessus),
            (RiskIndexSources.TenableNessus, RiskIndexSources.TenableVm)));

        // The host has no Nessus finding, but the source that replaced Nessus reads it.
        Assert.False(Scores(Exp(set, ChainOnly), _chainImporter));
        Assert.True(Scores(Exp(set, NessusOnly), _onlyNessus));
    }

    [Fact]
    public async Task TestADeviceScoreSupersededByTheExposureScoreLeavesTheHostsItCovers()
    {
        var set = await Collect(Map((RiskIndexSources.V1Device, RiskIndexSources.TenableAes)));

        var aes = Assert.Single(Exp(set, DeviceAndAes).Factors);
        Assert.Equal((RiskIndexFactors.ExpDevice, RiskIndexSources.TenableAes), (aes.Factor, aes.Source));
        Assert.Contains(Exp(set, Srv).Factors, f => f.Source == RiskIndexSources.V1Device);
    }

    [Fact]
    public async Task TestAnApplicationsSupersededFindingsLeaveItWhereItsReplacementReadsIt()
    {
        var set = await Collect(Map((RiskIndexSources.TenableNessus, RiskIndexSources.TenableVm)));

        var portal = Row(set, RiskIndexObjectKind.Application, Portal, RiskIndexCategory.Exp);
        Assert.False(Scores(portal, _appNessus));
        Assert.Contains(portal.Signals, s => s.Id.StartsWith("finding:", StringComparison.Ordinal));
        Assert.True(Scores(Row(set, RiskIndexObjectKind.Application, Enrolment, RiskIndexCategory.Exp), _processNessus));
    }

    /// <summary>
    /// T624: a host's one scan reading is dated by its freshest detection and is now labelled by that detection's source —
    /// before, the label went to Tenable VM whenever it had any finding, so a reading Nessus dated read as Tenable's.
    /// </summary>
    [Fact]
    public async Task TestAScanReadingIsLabelledByTheFindingThatDatesIt()
    {
        var set = await Collect(Map());

        var reading = Assert.Single(Exp(set, Labels).Factors);
        Assert.Equal((RiskIndexSources.TenableNessus, (DateTime?)Now.AddDays(-1)), (reading.Source, reading.ReadAt));
    }
}
