using System.Linq;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Risks.Chain;
using ServerServices.Governance;
using Tools.Risks;
using Xunit;

namespace ServerServices.Tests.Track9;

/// <summary>
/// T517 — the sub-process in the linkage chain, through <see cref="RiskChainService"/> on the in-memory model.
/// Process 10 (criticality 5, lists the CRM 40) holds sub-process 70 (criticality 5, activity 71 under it) and activity
/// 72. T560: the sub-process lists the Admissions portal 80, and the CRM its process lists too.
/// </summary>
[TestSubject(typeof(RiskChainService))]
public class RiskChainSubProcessTest : RiskChainTestBase
{
    private const int SubProcess = 70, ActivityUnderSub = 71, ActivityUnderProcess = 72, AdmissionsPortal = 80;

    public RiskChainSubProcessTest()
    {
        SeedUnscoped(ctx =>
        {
            AddEntity(ctx, SubProcess, "subProcess", "Admissions", ("criticality", "5"), ("isActive", "True"),
                ("applications", AdmissionsPortal.ToString()), ("applications", Crm.ToString()));
            AddEntity(ctx, AdmissionsPortal, "application", "Admissions portal");
            AddEntity(ctx, ActivityUnderSub, "activity", "Check documents", ("isActive", "True"));
            AddEntity(ctx, ActivityUnderProcess, "activity", "Publish results", ("isActive", "True"));

            ctx.Entities.Local.Single(e => e.Id == SubProcess).Parent = Process;
            ctx.Entities.Local.Single(e => e.Id == ActivityUnderSub).Parent = SubProcess;
            ctx.Entities.Local.Single(e => e.Id == ActivityUnderProcess).Parent = Process;
        });
    }

    [Fact]
    public async Task TestALinkToASubProcessIsDeclaredAtTheProcessLevel()
    {
        AddRisk(1, UnitA);

        var result = await Chain.AddLinkAsync(1, new RiskChainLinkCreateDto { EntityId = SubProcess }, Author, RiskManager());

        Assert.True(result.Created);
        Assert.Equal((RiskChainLevel.Process, "subProcess", "Admissions"),
            (result.Link.Level, result.Link.TargetType, result.Link.TargetName));
        Assert.Equal(RiskChainLevel.Process, Assert.Single(LinksOf(1)).ChainLevel);
    }

    [Fact]
    public async Task TestARiskOnAnActivityOfASubProcessIsInferredOntoTheSubProcessAndTheProcess()
    {
        AddRisk(1, UnitA);
        AddLink(1, ActivityUnderSub);

        var onSub = Assert.Single(await Chain.GetRisksByEntityAsync(SubProcess, inferred: true));
        Assert.True(onSub.Inferred);
        Assert.Equal((ActivityUnderSub, RiskChainLevel.Process), (onSub.ViaEntityId, onSub.ViaLevel));

        var onProcess = Assert.Single(await Chain.GetRisksByEntityAsync(Process, inferred: true));
        Assert.True(onProcess.Inferred);
        Assert.Equal(ActivityUnderSub, onProcess.ViaEntityId);
    }

    [Fact]
    public async Task TestACriticalProcessIsCoveredThroughItsSubProcessWhichAddsNoRowOfItsOwn()
    {
        AddRisk(1, UnitA);
        AddLink(1, ActivityUnderSub);

        var coverage = await Chain.GetCriticalProcessCoverageAsync();

        var row = coverage.Rows.Single(r => r.ProcessId == Process);
        Assert.True(row.Covered);
        Assert.Equal((0, 1), (row.DirectOpenRiskCount, row.InferredOpenRiskCount));
        Assert.DoesNotContain(coverage.Rows, r => r.ProcessId == SubProcess);
    }

    [Fact]
    public async Task TestAnActivityDirectlyUnderTheProcessStillServesIt()
    {
        AddRisk(1, UnitA);
        AddLink(1, ActivityUnderProcess);

        var match = Assert.Single(await Chain.GetRisksByEntityAsync(Process, inferred: true));

        Assert.Equal(ActivityUnderProcess, match.ViaEntityId);
        Assert.Empty(await Chain.GetRisksByEntityAsync(SubProcess, inferred: true));
    }

    // ---- T560: the sub-process's own application links (the Admissions portal, and the CRM its process lists too) -------

    [Fact]
    public async Task TestARiskOnAnApplicationOfASubProcessIsInferredOntoTheSubProcessAndCoversItsProcess()
    {
        // Under 2.9 the sub-process could list no application, so a risk on one reached neither it nor the process.
        AddRisk(1, UnitA);
        AddLink(1, AdmissionsPortal);

        var onSub = Assert.Single(await Chain.GetRisksByEntityAsync(SubProcess, inferred: true));
        Assert.Equal((true, AdmissionsPortal, RiskChainLevel.Asset), (onSub.Inferred, onSub.ViaEntityId, onSub.ViaLevel));
        Assert.Equal(AdmissionsPortal, Assert.Single(await Chain.GetRisksByEntityAsync(Process, inferred: true)).ViaEntityId);

        var row = (await Chain.GetCriticalProcessCoverageAsync()).Rows.Single(r => r.ProcessId == Process);
        Assert.Equal((true, 0, 1), (row.Covered, row.DirectOpenRiskCount, row.InferredOpenRiskCount));
    }

    [Fact]
    public async Task TestAnApplicationListedByTheProcessAndItsSubProcessCountsOnce()
    {
        // The process lists the CRM (base fixture); its sub-process lists it too. One risk on the CRM is one risk for the
        // process — reported once, through the shorter path — never one per link.
        AddRisk(1, UnitA);
        AddLink(1, Crm);

        var match = Assert.Single(await Chain.GetRisksByEntityAsync(Process, inferred: true));
        Assert.Equal(Crm, match.ViaEntityId);

        var row = (await Chain.GetCriticalProcessCoverageAsync()).Rows.Single(r => r.ProcessId == Process);
        Assert.Equal((0, 1), (row.DirectOpenRiskCount, row.InferredOpenRiskCount));
        Assert.Contains(RiskChainSchema.Edges, e => e is
            { OwnerDefinition: RiskChainSchema.SubProcessDefinition, Property: "applications", OwnerIsLower: false });
    }
}
