using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// T458 (S61 §10.1): each <see cref="StatisticsService"/> figure, read by a caller scoped to unit A with the same data
/// planted in unit B, against the unrestricted figure. Finding: all honour scope, through the model-level filters on
/// risks, vulnerabilities, mitigations and chain links. The entity map is unscoped for reads, so
/// <c>GetEntitiesRiskValues</c> still names unit B, with the score of no risk the caller cannot see.
/// </summary>
[TestSubject(typeof(StatisticsService))]
public class StatisticsEntityScopeTest : InMemoryServiceTestBase
{
    private const int UnitA = 100, UnitB = 200;
    private const float ScoreA = 3f, ScoreB = 7f;

    private readonly IStatisticsService _statistics;

    public StatisticsEntityScopeTest()
    {
        _statistics = GetService<IStatisticsService>();

        SeedUnscoped(ctx =>
        {
            var unitA = NewEntity(UnitA, "Unit A");
            var unitB = NewEntity(UnitB, "Unit B");
            var riskA = NewRisk(1, UnitA);
            var riskB = NewRisk(2, UnitB);
            unitA.Risks.Add(riskA);
            unitB.Risks.Add(riskB);
            ctx.Entities.AddRange(unitA, unitB);

            ctx.RiskGroupings.Add(new RiskGrouping { Value = 10, Name = "Group" });
            ctx.RiskScorings.Add(new RiskScoring { Id = 1, CalculatedRisk = ScoreA, ClassicLikelihood = 2, ClassicImpact = 3 });
            ctx.RiskScorings.Add(new RiskScoring { Id = 2, CalculatedRisk = ScoreB, ClassicLikelihood = 4, ClassicImpact = 5 });

            ctx.MitigationCosts.Add(new MitigationCost { Value = 2, Name = "Low" });
            ctx.Mitigations.Add(NewMitigation(1, riskId: 1));
            ctx.Mitigations.Add(NewMitigation(2, riskId: 2));

            // Unit A's finding is verified and critical; unit B's is new and high, from another source.
            ctx.Vulnerabilities.Add(NewVulnerability(1, UnitA, severity: "4", source: "scanner-a", Model.IntStatus.Active));
            ctx.Vulnerabilities.Add(NewVulnerability(2, UnitB, severity: "3", source: "scanner-b", Model.IntStatus.New));
        });
    }

    private static Entity NewEntity(int id, string name)
    {
        var entity = new Entity
        {
            Id = id, DefinitionName = "organizationUnit", DefinitionVersion = "1", Status = "active",
            Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1)
        };
        entity.EntitiesProperties.Add(new EntitiesProperty { Id = id, Entity = id, Type = "name", Name = "name", Value = name, OldValue = "" });
        return entity;
    }

    private static Risk NewRisk(int id, int entityId) => new()
    {
        Id = id, Status = "New", Subject = $"R{id}", ReferenceId = $"R{id}", Assessment = "", Notes = "",
        RiskCatalogMapping = "", ThreatCatalogMapping = "", Category = 10, MitigationId = id, EntityId = entityId,
        SubmissionDate = DateTime.Now.AddDays(-1), LastUpdate = DateTime.Now.AddDays(-1)
    };

    private static Mitigation NewMitigation(int id, int riskId) => new()
    {
        Id = id, RiskId = riskId, MitigationCost = 2, CurrentSolution = "", SecurityRequirements = "",
        SecurityRecommendations = "", SubmissionDate = DateTime.Now, LastUpdate = DateTime.Now,
        PlanningDate = new DateOnly(2026, 1, 1)
    };

    private static Vulnerability NewVulnerability(int id, int entityId, string severity, string source, Model.IntStatus status) => new()
    {
        Id = id, Title = $"V{id}", Status = (ushort)status, Severity = severity, ImportSource = source, Score = 5,
        EntityId = entityId, FirstDetection = new DateTime(2026, 1, 1), LastDetection = new DateTime(2026, 1, 2),
        DetectionCount = 1
    };

    // --- vulnerabilities ------------------------------------------------------------------------------------------

    [Fact]
    public void TestTheDistributionCountsOnlyTheCallersFindings()
    {
        ScopeTo(UnitA);
        Assert.Equal(1, Assert.Single(_statistics.GetVulnerabilitiesDistribution()).Value);

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetVulnerabilitiesDistribution().Sum(v => v.Value));
    }

    [Fact]
    public void TestTheSourcesNameOnlyTheCallersFindings()
    {
        ScopeTo(UnitA);
        Assert.Equal("scanner-a", Assert.Single(_statistics.GetVulnerabilitySources()).Name);

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetVulnerabilitySources().Count);
    }

    [Fact]
    public void TestTheVerifiedPercentageIsOverTheCallersFindings()
    {
        ScopeTo(UnitA);
        Assert.Equal(100f, _statistics.GetVulnerabilitiesVerifiedPercentage());

        ScopeToEverything();
        Assert.Equal(50f, _statistics.GetVulnerabilitiesVerifiedPercentage());
    }

    [Fact]
    public void TestTheNumbersCountOnlyTheCallersFindings()
    {
        ScopeTo(UnitA);
        var scoped = _statistics.GetVulnerabilityNumbers();
        Assert.Equal((1, 1, 0), (scoped.Total, scoped.Critical, scoped.High));

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetVulnerabilityNumbers().Total);
    }

    [Fact]
    public void TestTheNumbersByStatusCountOnlyTheCallersFindings()
    {
        ScopeTo(UnitA);
        var scoped = Assert.Single(_statistics.GetVulnerabilitiesNumbersByStatus().NumbersByStatus);
        Assert.Equal(((int)Model.IntStatus.Active, 1), (scoped.Key, scoped.Value.Total));

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetVulnerabilitiesNumbersByStatus().NumbersByStatus.Values.Sum(n => n.Total));
    }

    [Fact]
    public async Task TestTheNumbersByTimeCountOnlyTheCallersFindings()
    {
        ScopeTo(UnitA);
        Assert.Equal(1, (await _statistics.GetVulnerabilitiesNumbersByTimeAsync(30)).Open.Values.Max(n => n.Total));

        ScopeToEverything();
        Assert.Equal(2, (await _statistics.GetVulnerabilitiesNumbersByTimeAsync(30)).Open.Values.Max(n => n.Total));
    }

    [Fact]
    public async Task TestTheSeverityByImportCountsOnlyTheCallersFindings()
    {
        ScopeTo(UnitA);
        var scoped = Assert.Single(await _statistics.GetVulnerabilitiesServerityByImportAsync());
        Assert.Equal((1, 4d), (scoped.ItemCount, scoped.CriticalityLevel));

        ScopeToEverything();
        Assert.Equal(2, (await _statistics.GetVulnerabilitiesServerityByImportAsync()).Sum(i => i.ItemCount));
    }

    // --- risks ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestTheRiskNumbersCountOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        Assert.Equal(1, (await _statistics.GetRisksNumbersAsync()).General.Total);

        ScopeToEverything();
        Assert.Equal(2, (await _statistics.GetRisksNumbersAsync()).General.Total);
    }

    [Fact]
    public async Task TestTheTopRisksAndGroupsHoldOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        Assert.Equal("R1", Assert.Single(await _statistics.GetRisksTopAsync()).Name);
        var group = Assert.Single(await _statistics.GetRisksTopGroupsAsync());
        Assert.Equal((1, ScoreA), (group.ItemCount, group.Score));

        ScopeToEverything();
        Assert.Equal(2, (await _statistics.GetRisksTopAsync()).Count);
        Assert.Equal(ScoreA + ScoreB, Assert.Single(await _statistics.GetRisksTopGroupsAsync()).Score);
    }

    [Fact]
    public async Task TestTheTopEntitiesSumOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        var scoped = Assert.Single(await _statistics.GetRisksTopEntities());
        Assert.Equal((UnitA, ScoreA), (scoped.EntityId, scoped.TotalCalculatedRisk));

        ScopeToEverything();
        Assert.Equal(2, (await _statistics.GetRisksTopEntities()).Count);
    }

    [Fact]
    public void TestTheEntityValuesSumOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        var scoped = _statistics.GetEntitiesRiskValues().ToDictionary(v => v.Name, v => v.Value);
        Assert.Equal(ScoreA, scoped["Unit A"]);
        Assert.Equal(0f, scoped["Unit B"]);

        ScopeToEverything();
        Assert.Equal(ScoreB, _statistics.GetEntitiesRiskValues().Single(v => v.Name == "Unit B").Value);
    }

    [Fact]
    public void TestTheCostScatterPlotsOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        Assert.Equal("R-1", Assert.Single(_statistics.GetRisksVsCosts(0, 10)).Label);

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetRisksVsCosts(0, 10).Count);
    }

    [Fact]
    public void TestTheImpactScatterPlotsOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        Assert.StartsWith("R-1 ", Assert.Single(_statistics.GetRisksImpactVsProbability(0, 10)).Label);

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetRisksImpactVsProbability(0, 10).Count);
    }

    [Fact]
    public void TestTheSeriesOverTimeCountsOnlyTheCallersRisks()
    {
        ScopeTo(UnitA);
        var scoped = _statistics.GetRisksOverTime(10);
        Assert.Equal((1, ScoreA), (scoped.Sum(d => d.RisksCreated), scoped.Sum(d => d.TotalRiskValue)));

        ScopeToEverything();
        Assert.Equal(2, _statistics.GetRisksOverTime(10).Sum(d => d.RisksCreated));
    }

    // --- deny by default ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAUserWithNoEntityAssignmentCountsNothing()
    {
        ScopeToNothing();

        Assert.Equal(0, _statistics.GetVulnerabilityNumbers().Total);
        Assert.Empty(_statistics.GetVulnerabilitySources());
        Assert.Equal(0, (await _statistics.GetRisksNumbersAsync()).General.Total);
        Assert.Empty(await _statistics.GetRisksTopAsync());
        Assert.Empty(_statistics.GetRisksVsCosts(0, 10));
        Assert.All(_statistics.GetEntitiesRiskValues(), v => Assert.Equal(0f, v.Value));
    }
}
