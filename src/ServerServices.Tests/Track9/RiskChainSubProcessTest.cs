using System.Linq;
using System.Threading.Tasks;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Risks.Chain;
using ServerServices.Governance;
using Xunit;

namespace ServerServices.Tests.Track9;

/// <summary>
/// T517 — the sub-process in the linkage chain, through <see cref="RiskChainService"/> on the in-memory model.
/// Process 10 (criticality 5) holds sub-process 70 (criticality 5, activity 71 under it) and activity 72.
/// </summary>
[TestSubject(typeof(RiskChainService))]
public class RiskChainSubProcessTest : RiskChainTestBase
{
    private const int SubProcess = 70, ActivityUnderSub = 71, ActivityUnderProcess = 72;

    public RiskChainSubProcessTest()
    {
        SeedUnscoped(ctx =>
        {
            AddEntity(ctx, SubProcess, "subProcess", "Admissions", ("criticality", "5"), ("isActive", "True"));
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
}
