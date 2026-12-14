using System.Collections.Generic;
using System.Linq;
using DAL.Enums;
using JetBrains.Annotations;
using Model.RiskIndex;
using ServerServices.RiskIndex;
using ServerServices.RiskIndex.Closure;
using ServerServices.RiskIndex.Engine;
using Tools.Continuity;
using Xunit;

namespace ServerServices.Tests.RiskIndex;

/// <summary>
/// T517 — the sub-process in the index: its closure, its criticality (its own, else its parent process's), its place
/// among the AME targets, its exposure (unavailable, as an activity's) and the critical-process coverage it gives.
/// </summary>
[TestSubject(typeof(EntityMap))]
public class SubProcessRiskIndexTest
{
    private const int Org = 1, UnitX = 10, Enrolment = 20, Admissions = 21, Exams = 22, Grading = 23, Check = 24;
    private const int Research = 30, Lab = 31, Stray = 40;

    private static readonly EntityMapRow[] Rows =
    [
        new(Org, "organization", null), new(UnitX, "organizationUnit", Org),
        new(Enrolment, "businessProcess", UnitX), new(Admissions, "subProcess", Enrolment),
        new(Exams, "subProcess", Enrolment), new(Grading, "subProcess", Enrolment), new(Check, "activity", Admissions),
        new(Research, "businessProcess", UnitX), new(Lab, "subProcess", Research),
        new(Stray, "subProcess", UnitX) // not where the configuration allows it: read, never trusted
    ];

    private static readonly EntityPropertyRow[] Properties =
    [
        new(Enrolment, "criticality", "5"), new(Exams, "criticality", "2"), new(Grading, "criticality", "9")
    ];

    private static EntityMap Map(bool full = false, int? enrolmentMtpd = null) => EntityMap.Build(Rows, Properties,
        new EntityChainFacts(enrolmentMtpd is { } m ? new Dictionary<int, int> { [Enrolment] = m } : new Dictionary<int, int>(),
            new HashSet<int>()), full);

    [Fact]
    public void TestAProcessClosesOverItsSubProcessesAndTheirActivities()
    {
        var map = Map();

        Assert.Equal(new[] { Enrolment, Admissions, Exams, Grading, Check }, map.Closure(Enrolment).Members.Order());
        Assert.Equal(new[] { Admissions, Check }, map.Closure(Admissions).Members.Order());
        Assert.Contains(Check, map.Closure(UnitX).Members);
    }

    [Fact]
    public void TestASubProcessWithoutAValidCriticalityReadsItsProcesss()
    {
        var map = Map();

        Assert.Equal(((int?)5, (string?)EntityMap.CriticalitySourceEntity), map.CriticalityWithSource(Admissions));
        Assert.Equal(((int?)2, (string?)EntityMap.CriticalitySourceEntity), map.CriticalityWithSource(Exams));
        // Out of range is ignored and reported, then inherited like an empty one.
        Assert.Equal(5, map.Criticality(Grading));
        Assert.Equal([Grading], map.InvalidCriticality);
    }

    [Fact]
    public void TestNothingElseInheritsAndNothingIsInventedWhenTheProcessHasNone()
    {
        var map = Map();

        Assert.Equal(((int?)null, (string?)null), map.CriticalityWithSource(Check));    // an activity never inherits
        Assert.Equal(((int?)null, (string?)null), map.CriticalityWithSource(Lab));      // its process declares none
        Assert.Equal(((int?)null, (string?)null), map.CriticalityWithSource(Stray));    // its parent is not a process
        Assert.Null(map.Criticality(Research));
    }

    [Fact]
    public void TestInFullModeASubProcessInheritsItsProcesssBiaCriticality()
    {
        var bia = ProcessCriticality.FromMtpd(1_440);
        var interim = Map(full: false, enrolmentMtpd: 1_440);
        var full = Map(full: true, enrolmentMtpd: 1_440);

        Assert.Equal(((int?)5, (string?)EntityMap.CriticalitySourceEntity), interim.CriticalityWithSource(Admissions));
        Assert.Equal(((int?)bia, (string?)EntityMap.CriticalitySourceBia), full.CriticalityWithSource(Admissions));
        Assert.Equal(((int?)2, (string?)EntityMap.CriticalitySourceEntity), full.CriticalityWithSource(Exams));
    }

    [Fact]
    public void TestASubProcessIsAnAmeTargetAndComputedOnDemandLikeAnActivity()
    {
        Assert.Contains(RiskIndexEntityTypes.SubProcess, RiskIndexEntityTypes.TargetTypes);
        Assert.Contains(RiskIndexEntityTypes.Activity, RiskIndexEntityTypes.TargetTypes);
        Assert.DoesNotContain(RiskIndexEntityTypes.SubProcess, RiskIndexEntityTypes.PrecomputedNodeTypes);
        Assert.Equal(Tools.Risks.RiskChainSchema.SubProcessDefinition, RiskIndexEntityTypes.SubProcess);
    }

    private static NodeMembers Members(EntityMap map, int id) => new()
    {
        Node = new RiskIndexNodeDefinition
        {
            ScopeKind = RiskIndexScopeKind.Entity, ScopeRef = id.ToString(), EntityId = id, EntityType = map.DefinitionOf(id)
        },
        Closure = map.Closure(id).Members
    };

    [Theory]
    [InlineData(RiskIndexMode.Interim, "requires M39")]
    [InlineData(RiskIndexMode.Full, RiskIndexDayCalculator.NoActivityAssetLinkNote)]
    public void TestASubProcessNodesExposureIsUnavailableAsAnActivitys(RiskIndexMode mode, string note)
    {
        var map = Map(full: mode == RiskIndexMode.Full);
        var set = new RiskIndexObjectSet { Map = map };
        var p = new RiskIndexParameters { EnabledSources = RiskIndexSources.DefaultEnabled() };

        var subProcess = RiskIndexDayCalculator.BuildNodeInput(Members(map, Admissions), set, mode, p)
            .Categories.Single(c => c.Category == RiskIndexCategory.Exp);
        var activity = RiskIndexDayCalculator.BuildNodeInput(Members(map, Check), set, mode, p)
            .Categories.Single(c => c.Category == RiskIndexCategory.Exp);
        var process = RiskIndexDayCalculator.BuildNodeInput(Members(map, Enrolment), set, mode, p)
            .Categories.Single(c => c.Category == RiskIndexCategory.Exp);

        Assert.Equal((true, note), (subProcess.ForcedUnavailable, subProcess.Note));
        Assert.Equal((activity.ForcedUnavailable, activity.Note), (subProcess.ForcedUnavailable, subProcess.Note));
        Assert.False(process.ForcedUnavailable);
    }

    [Fact]
    public void TestAScenarioOnASubProcessCoversItsCriticalProcessWhoseWeightIsTheProcesssAlone()
    {
        var map = Map();
        var scenario = new RiskIndexObjectRow
        {
            Key = new IcrObjectKey(RiskIndexObjectKind.Scenario, "1"), Category = RiskIndexCategory.Reg,
            Population = RiskIndexPopulation.Scenarios, Attribution = [Admissions]
        };
        var set = new RiskIndexObjectSet { Map = map, Rows = [scenario] };
        var p = new RiskIndexParameters { EnabledSources = RiskIndexSources.DefaultEnabled() };

        var input = RiskIndexDayCalculator.BuildNodeInput(Members(map, UnitX), set, RiskIndexMode.Interim, p);

        // Enrolment (5) is the one critical process: its sub-processes, however critical, are part of it.
        Assert.Equal(IcrMath.Modulator(5, p.MA), input.CriticalProcessWeight, 6);
        Assert.Equal(input.CriticalProcessWeight, input.CriticalProcessWeightCovered, 6);
    }
}
