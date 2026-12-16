using System;
using System.Collections.Generic;
using DAL.Entities;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;

namespace API.Tests.Mock;

/// <summary>
/// A deterministic <see cref="IAssessmentRiskLinksService"/> for <c>AssessmentRunRisksControllerTest</c> (M86, S72). The
/// run id — or, on the risk's side, the risk id — drives every branch of the error mapping: <see cref="Invalid"/> is a
/// refused <c>riskId</c>, <see cref="Missing"/> a run that does not exist, <see cref="OutsideScope"/> a write over a
/// risk the caller cannot see and <see cref="Broken"/> an unexpected failure; any other id succeeds.
/// </summary>
public static class MockedAssessmentRiskLinksService
{
    public const int Open = 10;
    public const int Invalid = 400;
    public const int Missing = 404;
    public const int OutsideScope = 409;
    public const int Broken = 500;

    /// <summary>Create-from-answer created risk <see cref="OrphanRisk"/> and then failed to link it (S72 D11).</summary>
    public const int CreatedNotLinked = 4091;

    public const int OrphanRisk = 701;

    public static Exception FailureFor(int id) => id switch
    {
        Invalid => new InvalidParameterException("riskId", AssessmentRiskLinkRules.RiskNotLinkableMessage),
        Missing => new DataNotFoundException("assessment_runs", id.ToString()),
        OutsideScope => new RuleBrokenException(AssessmentRiskLinkRules.RiskOutsideScopeMessage,
            AssessmentRiskLinkRules.RiskOutsideScopeRule),
        CreatedNotLinked => new AssessmentRiskCreatedNotLinkedException(OrphanRisk,
            new DataNotFoundException("Entity", "98")),
        _ => new InvalidOperationException("boom")
    };

    private static readonly int[] Failing = [Invalid, Missing, OutsideScope, Broken, CreatedNotLinked];

    public static AssessmentLinkedRisk Linked(int riskId) => new()
    {
        RiskId = riskId, Subject = "VPN sem MFA", Status = "New", LinkedAt = new DateTime(2026, 12, 16), LinkedById = 1
    };

    public static AssessmentRiskLinkList List() => new() { Risks = [Linked(500)], HiddenCount = 1 };

    public static IAssessmentRiskLinksService Create()
    {
        var service = Substitute.For<IAssessmentRiskLinksService>();

        service.GetRunRisksAsync(Arg.Any<int>()).Returns(_ => List());
        service.GetAnswerRisksAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(_ => List());
        service.LinkRunRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<User>())
            .Returns(call => Linked(call.ArgAt<int>(1)));
        service.LinkAnswerRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<User>())
            .Returns(call => Linked(call.ArgAt<int>(2)));
        service.CreateRiskFromAnswerAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AssessmentRiskFromAnswerRequest>(),
                Arg.Any<User>())
            .Returns(_ => Linked(700));
        service.GetRunRiskLinksAsync(Arg.Any<int>()).Returns(call => new AssessmentRunRiskLinks
        {
            RunId = call.ArgAt<int>(0), Run = List(),
            Answers = [new AssessmentAnswerRiskLinks { AnswerId = 100, QuestionId = 301, Risks = [Linked(501)] }]
        });
        service.GetRunsCitingRiskAsync(Arg.Any<int>()).Returns(call => new AssessmentRunCitationList
        {
            Runs = [new AssessmentRunCitation { RunId = Open, AssessmentId = 1, CitedByRun = true, CitingQuestionIds = [301] }],
            HiddenCount = 2
        });

        foreach (var id in Failing)
        {
            var failure = FailureFor(id);
            service.GetRunRisksAsync(id).ThrowsAsync(failure);
            service.GetAnswerRisksAsync(id, Arg.Any<int>()).ThrowsAsync(failure);
            service.LinkRunRiskAsync(id, Arg.Any<int>(), Arg.Any<User>()).ThrowsAsync(failure);
            service.UnlinkRunRiskAsync(id, Arg.Any<int>()).ThrowsAsync(failure);
            service.LinkAnswerRiskAsync(id, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<User>()).ThrowsAsync(failure);
            service.UnlinkAnswerRiskAsync(id, Arg.Any<int>(), Arg.Any<int>()).ThrowsAsync(failure);
            service.CreateRiskFromAnswerAsync(id, Arg.Any<int>(), Arg.Any<AssessmentRiskFromAnswerRequest>(), Arg.Any<User>())
                .ThrowsAsync(failure);
            service.GetRunRiskLinksAsync(id).ThrowsAsync(failure);
            service.GetRunsCitingRiskAsync(id).ThrowsAsync(failure);
        }

        return service;
    }
}
