using System;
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

    /// <summary>
    /// T560 changed this deliberately: T517 read a sub-process's EXP as an activity's (unavailable) because it listed no
    /// applications. Entity configuration 2.10 gives it the process's <c>applications</c> link, so its EXP is now read as a
    /// process's — partial and "requires M39" in interim, computed in full mode — and the activity keeps its unavailable one.
    /// </summary>
    [Theory]
    [InlineData(RiskIndexMode.Interim, "requires M39", "requires M39")]
    [InlineData(RiskIndexMode.Full, null, RiskIndexDayCalculator.NoActivityAssetLinkNote)]
    public void TestASubProcessNodesExposureIsReadAsAProcesssAndAnActivitysStaysUnavailable(RiskIndexMode mode,
        string? processNote, string activityNote)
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

        Assert.Equal((false, mode == RiskIndexMode.Interim, processNote), (process.ForcedUnavailable, process.Partial, process.Note));
        Assert.Equal((process.ForcedUnavailable, process.Partial, process.Note),
            (subProcess.ForcedUnavailable, subProcess.Partial, subProcess.Note));
        Assert.Equal((true, activityNote), (activity.ForcedUnavailable, activity.Note));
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

    // ---- T560: a sub-process's application links (entity configuration 2.10) ------------------------------------------
    //
    // Admissions lists the portal 50 (module 51 under it); Enrolment and its sub-process Exams both list the ERP 52; the
    // archive 53 is listed by nobody. Every application sits at the root, so each link is an EAV link.

    private const int Portal = 50, PortalModule = 51, Erp = 52, Archive = 53;

    private static EntityMap LinkedMap(bool full = false) => EntityMap.Build(
        Rows.Concat(new EntityMapRow[]
        {
            new(Portal, "application", null), new(PortalModule, "applicationModule", Portal), new(Erp, "application", null),
            new(Archive, "application", null)
        }),
        Properties.Concat(new EntityPropertyRow[]
        {
            new(Admissions, "applications", "50"), new(Enrolment, "applications", "52"), new(Exams, "applications", "52")
        }),
        EntityChainFacts.None, full);

    [Fact]
    public void TestASubProcessClosesOverTheApplicationsItListsAndItsProcessOverThoseOfEverySubProcess()
    {
        var map = LinkedMap();

        var admissions = map.Closure(Admissions);
        Assert.Equal(new[] { Admissions, Check, Portal, PortalModule }, admissions.Members.Order());
        Assert.True(admissions.LinkedOnlyThroughEav);
        Assert.Equal(new[] { Exams, Erp }, map.Closure(Exams).Members.Order());
        Assert.Equal(new[] { Grading }, map.Closure(Grading).Members);   // lists none
        Assert.False(map.Closure(Grading).LinkedOnlyThroughEav);

        // The process holds its own links and every sub-process's; the unit above holds them through the process.
        Assert.Equal(new[] { Enrolment, Admissions, Exams, Grading, Check, Portal, PortalModule, Erp },
            map.Closure(Enrolment).Members.Order());
        Assert.Superset(new HashSet<int> { Portal, PortalModule, Erp }, map.Closure(UnitX).Members.ToHashSet());
        Assert.DoesNotContain(Portal, map.Closure(Research).Members);
    }

    /// <summary>
    /// The no-double-count rule: a link is set membership, never a weight (S39 §10.3). The ERP listed by Enrolment and by its
    /// sub-process Exams is one member and one object of Enrolment's node and of the unit's, and serves each lister once.
    /// </summary>
    [Fact]
    public void TestAnApplicationListedByAProcessAndItsSubProcessBelongsOnceToEveryNodeHoldingBoth()
    {
        var map = LinkedMap();
        ObjectAttribution Finding(int application) =>
            new(new IcrObjectKey(RiskIndexObjectKind.Application, application.ToString()), [application], null);
        var nodes = NodeMembership.Resolve(map, [Finding(Erp), Finding(Portal)],
            new HashSet<string> { "organizationUnit", "businessProcess", "subProcess" });
        int ObjectsOf(int id) => nodes.Single(n => n.Node.EntityId == id).Objects.Count;

        Assert.Equal((2, 2, 1, 1, 0), (ObjectsOf(UnitX), ObjectsOf(Enrolment), ObjectsOf(Exams), ObjectsOf(Admissions),
            ObjectsOf(Grading)));
        Assert.Equal(new[] { Enrolment, Exams }, map.Served(Erp).Processes);
        Assert.Equal(new[] { Admissions }, map.Served(Portal).Processes);
    }

    [Fact]
    public void TestAnApplicationListedOnlyByASubProcessIsNoOrphan()
    {
        // Before 2.10 the portal, listed by the sub-process alone, was counted among the orphan applications.
        Assert.Equal([Archive], LinkedMap().OrphanApplications());
    }

    [Fact]
    public void TestInFullModeAnApplicationInheritsTheCriticalityOfTheSubProcessItServes()
    {
        // The portal declares none; Admissions declares none and reads Enrolment's 5 (T517), so the portal inherits 5.
        var run = new RiskIndexObjectCollector.Run
        {
            P = new RiskIndexParameters(), Mode = RiskIndexMode.Full, Now = new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc),
            Map = LinkedMap(full: true), Enabled = RiskIndexSources.DefaultEnabled().ToHashSet(),
            Options = new RiskIndexCollectionOptions()
        };

        Assert.Equal((5, RiskIndexObjectCollector.InheritedCriticalitySource), RiskIndexObjectCollector.EntityCriticality(run, Portal));
        Assert.Equal((run.P.DefaultCriticality, "default"), RiskIndexObjectCollector.EntityCriticality(run, Archive));
    }

    [Theory]
    [InlineData(RiskIndexMode.Interim)]
    [InlineData(RiskIndexMode.Full)]
    public void TestASubProcessNodesExposureHoldsTheFindingsOfTheApplicationsItLists(RiskIndexMode mode)
    {
        var map = LinkedMap(full: mode == RiskIndexMode.Full);
        var finding = new RiskIndexObjectRow
        {
            Key = new IcrObjectKey(RiskIndexObjectKind.Application, Portal.ToString()), Category = RiskIndexCategory.Exp,
            Population = RiskIndexPopulation.Assets, Attribution = [Portal]
        };
        var set = new RiskIndexObjectSet { Map = map, Rows = [finding] };
        var node = NodeMembership.Resolve(map, [new ObjectAttribution(finding.Key, finding.Attribution, null)],
            new HashSet<string> { "subProcess" }).Single(n => n.Node.EntityId == Admissions);

        var exp = RiskIndexDayCalculator.BuildNodeInput(node, set, mode, new RiskIndexParameters
            { EnabledSources = RiskIndexSources.DefaultEnabled() }).Categories.Single(c => c.Category == RiskIndexCategory.Exp);

        Assert.False(exp.ForcedUnavailable);
        Assert.Equal(finding.Key.Ref, Assert.Single(exp.Objects).Key.Ref);
    }
}
