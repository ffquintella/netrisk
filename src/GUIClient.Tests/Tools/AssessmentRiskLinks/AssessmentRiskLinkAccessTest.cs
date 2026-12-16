using GUIClient.Tools.AssessmentRiskLinks;
using JetBrains.Annotations;
using Model.Authentication;
using Model.DecisionCycle;
using Xunit;

namespace GUIClient.Tests.Tools.AssessmentRiskLinks;

/// <summary>
/// M86 (T546, T547, S72 D9): who sees the risk-link buttons — the mirror of <c>AssessmentRunRisksController</c>'s
/// policies (the class-level <c>RequireAssessmentAccess</c>, plus <c>RequireRiskmanagement</c> on a link write and
/// <c>RequireSubmitRisk</c> on create) and of <c>RisksController.GetAssessmentRunsCitingRisk</c>. A button the server
/// would answer 403 is not shown; the third line never sees a write.
/// </summary>
[TestSubject(typeof(AssessmentRiskLinkAccess))]
public class AssessmentRiskLinkAccessTest
{
    private static AuthenticatedUserInfo User(string role = "Analyst", params string[] permissions) =>
        new() { UserRole = role, UserPermissions = [.. permissions] };

    [Fact]
    public void TestLinkingNeedsTheAssessmentsPermissionAndTheRiskAudience()
    {
        Assert.True(AssessmentRiskLinkAccess.CanLink(User("Analyst", "assessments", "riskmanagement")));
        Assert.True(AssessmentRiskLinkAccess.CanLink(User("Administrator", "assessments")));

        Assert.False(AssessmentRiskLinkAccess.CanLink(User("Analyst", "assessments")));
        Assert.False(AssessmentRiskLinkAccess.CanLink(User("Analyst", "riskmanagement")));
        Assert.False(AssessmentRiskLinkAccess.CanLink(User("Administrator")));
    }

    /// <summary>The Admin claim is not the <c>Administrator</c> role: RequireRiskmanagement does not accept it.</summary>
    [Fact]
    public void TestTheAdminClaimDoesNotAdmitALink()
    {
        var admin = User("Admin", "assessments");
        admin.IsAdmin = true;

        Assert.False(AssessmentRiskLinkAccess.CanLink(admin));
    }

    [Fact]
    public void TestCreatingFromAnAnswerNeedsTheAssessmentsAndSubmitPermissions()
    {
        Assert.True(AssessmentRiskLinkAccess.CanCreateFromAnswer(User("Analyst", "assessments", "submit_risks")));
        Assert.False(AssessmentRiskLinkAccess.CanCreateFromAnswer(User("Analyst", "assessments", "riskmanagement")));
        Assert.False(AssessmentRiskLinkAccess.CanCreateFromAnswer(User("Administrator", "assessments")));
        Assert.False(AssessmentRiskLinkAccess.CanCreateFromAnswer(User("Analyst", "submit_risks")));
    }

    [Fact]
    public void TestCreatingForTheRunNeedsBothTheEditorAndTheLinkPermissions()
    {
        Assert.True(AssessmentRiskLinkAccess.CanCreateForRun(User("Analyst", "assessments", "riskmanagement", "submit_risks")));
        Assert.False(AssessmentRiskLinkAccess.CanCreateForRun(User("Analyst", "assessments", "riskmanagement")));
        Assert.False(AssessmentRiskLinkAccess.CanCreateForRun(User("Analyst", "assessments", "submit_risks")));
    }

    [Fact]
    public void TestTheThirdLineSeesNoWriteButReadsTheCitations()
    {
        var auditor = User("Administrator", "assessments", "riskmanagement", "submit_risks", ThirdLineAssurance.PermissionKey);

        Assert.False(AssessmentRiskLinkAccess.CanLink(auditor));
        Assert.False(AssessmentRiskLinkAccess.CanCreateFromAnswer(auditor));
        Assert.False(AssessmentRiskLinkAccess.CanCreateForRun(auditor));
        Assert.True(AssessmentRiskLinkAccess.CanReadCitations(auditor));
        Assert.True(AssessmentRiskLinkAccess.CanOpenRun(auditor));
    }

    /// <summary>
    /// Security (S72 D14): the citing runs are assessment data, so the risk screen's panel needs the risk audience AND the
    /// <c>assessments</c> permission — the server's two policies; either alone hides it.
    /// </summary>
    [Fact]
    public void TestTheCitationsNeedBothTheRiskAudienceAndTheAssessmentsPermission()
    {
        Assert.True(AssessmentRiskLinkAccess.CanReadCitations(User("Analyst", "riskmanagement", "assessments")));
        Assert.True(AssessmentRiskLinkAccess.CanReadCitations(User("Administrator", "assessments")));

        Assert.False(AssessmentRiskLinkAccess.CanReadCitations(User("Analyst", "riskmanagement")));
        Assert.False(AssessmentRiskLinkAccess.CanReadCitations(User("Administrator")));
        Assert.False(AssessmentRiskLinkAccess.CanReadCitations(User("Analyst", "assessments")));
    }

    [Fact]
    public void TestOpeningARunFollowsTheAssessmentsPermission()
    {
        Assert.True(AssessmentRiskLinkAccess.CanOpenRun(User("Analyst", "assessments")));
        Assert.False(AssessmentRiskLinkAccess.CanOpenRun(User("Administrator", "riskmanagement")));
    }

    [Fact]
    public void TestNoUserOrNoPermissionListIsNo()
    {
        Assert.False(AssessmentRiskLinkAccess.CanLink(null));
        Assert.False(AssessmentRiskLinkAccess.CanCreateFromAnswer(null));
        Assert.False(AssessmentRiskLinkAccess.CanCreateForRun(null));
        Assert.False(AssessmentRiskLinkAccess.CanReadCitations(null));
        Assert.False(AssessmentRiskLinkAccess.CanOpenRun(null));

        var empty = new AuthenticatedUserInfo { UserRole = "Analyst", UserPermissions = null };
        Assert.False(AssessmentRiskLinkAccess.CanLink(empty));
        Assert.False(AssessmentRiskLinkAccess.CanReadCitations(empty));
        Assert.False(AssessmentRiskLinkAccess.CanOpenRun(empty));
    }
}
