using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using GUIClient.Tools;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// M72 D6 (T465/T467) — what the close dialog offers as the superseding risk, the closure it builds, and the plans the
/// risk screen offers to link. The GUI is held to the same rules the server enforces in <c>RisksController.CloseRisk</c>
/// (<c>RisksControllerTest.TestSupersededByRefusesSelfMissingClosedAndOutOfScopeRisks</c>): never the risk itself,
/// never a closed risk, and only risks of the register the caller already sees.
/// </summary>
[TestSubject(typeof(RiskReviewChoices))]
public class RiskReviewChoicesTest
{
    private const string None = "(none)";

    private static Risk Row(int id, string status, string subject) => new()
    {
        Id = id, Status = status, Subject = subject, ReferenceId = $"REF-{id}"
    };

    [Fact]
    public void TestSupersedingOptionsOfferEveryOpenRiskButTheOneBeingClosed()
    {
        var register = new List<Risk>
        {
            Row(8, "New", "Phishing"),
            Row(5, "Mitigation Planned", "Leak"),
            Row(7, "Closed", "Old backup"),
            Row(6, "Mgmt Reviewed", "ERP outage")
        };

        var options = RiskReviewChoices.SupersedingOptions(register, closingRiskId: 5, None);

        Assert.Equal([null, 6, 8], options.Select(o => o.RiskId));
        Assert.Equal([None, "#6 ERP outage", "#8 Phishing"], options.Select(o => o.Label));
    }

    [Fact]
    public void TestWithoutARegisterOnlyNoneIsOffered()
    {
        var options = RiskReviewChoices.SupersedingOptions(null, closingRiskId: 5, None);

        var only = Assert.Single(options);
        Assert.Null(only.RiskId);
        Assert.Equal(None, only.Label);
    }

    /// <summary>The same risk listed twice (a refreshed row) is offered once.</summary>
    [Fact]
    public void TestARiskIsOfferedOnce()
    {
        var options = RiskReviewChoices.SupersedingOptions([Row(6, "New", "A"), Row(6, "New", "A")], 5, None);

        Assert.Equal([null, 6], options.Select(o => o.RiskId));
    }

    [Fact]
    public void TestANewClosureCarriesTheChosenSuccessorOrNone()
    {
        var successor = new SupersedingRiskOption(6, "#6 ERP outage");

        var closure = RiskReviewChoices.NewClosure(riskId: 5, userId: 2, closeReason: 1, notes: "replaced", successor);

        Assert.Equal(5, closure.RiskId);
        Assert.Equal(2, closure.UserId);
        Assert.Equal(1, closure.CloseReason);
        Assert.Equal("replaced", closure.Note);
        Assert.Equal(6, closure.SupersededByRiskId);
        Assert.Null(closure.SupersededByRisk);

        Assert.Null(RiskReviewChoices.NewClosure(5, 2, 1, "n", new SupersedingRiskOption(null, None)).SupersededByRiskId);
        var noNote = RiskReviewChoices.NewClosure(5, 2, 1, null, null);
        Assert.Null(noNote.SupersededByRiskId);
        Assert.Equal("", noNote.Note);
    }

    [Theory]
    [InlineData("superseded_by_self", true)]
    [InlineData("superseded_by_unavailable", true)]
    [InlineData("superseded_by_closed", true)]
    [InlineData("invalid_transition", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TestOnlyTheSupersedingRulesReadAsAnInvalidSuccessor(string? rule, bool expected) =>
        Assert.Equal(expected, RiskReviewChoices.IsSupersedingRefusal(rule));

    [Fact]
    public void TestLinkablePlansAreEveryReadablePlanOnceByName()
    {
        var plans = RiskReviewChoices.LinkablePlans(
        [
            new IncidentResponsePlan { Id = 3, Name = "ransomware", Description = "" },
            new IncidentResponsePlan { Id = 1, Name = "Data leak", Description = "" },
            new IncidentResponsePlan { Id = 3, Name = "ransomware", Description = "" },
            new IncidentResponsePlan { Id = 2, Name = "ERP outage", Description = "" }
        ]);

        Assert.Equal([1, 2, 3], plans.Select(p => p.Id));
        Assert.Empty(RiskReviewChoices.LinkablePlans(null));
    }
}
