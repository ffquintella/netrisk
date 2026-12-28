using System;
using System.Collections.Generic;
using System.Linq;
using DAL.Entities;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;

namespace API.Tests.Mock;

/// <summary>
/// A deterministic <see cref="IAssessmentRunSubmissionService"/> for <c>AssessmentRunSubmissionControllerTest</c> (M88,
/// T567): the run id drives every branch of the error mapping; any other id is submitted.
/// </summary>
public static class MockedAssessmentRunSubmissionService
{
    public const int Open = 10;
    public const int NoPermission = 403;
    public const int Missing = 404;
    public const int Broken = 500;

    /// <summary>One run id per rule of <see cref="AssessmentRunSubmissionRules"/>.</summary>
    public static IReadOnlyDictionary<int, string> RuleRuns { get; } = new[]
    {
        AssessmentRunSubmissionRules.RunSubmitted, AssessmentRunSubmissionRules.RunCancelled,
        AssessmentRunSubmissionRules.FindingsChanged, AssessmentRunSubmissionRules.EntityOutsideScope
    }.Select((rule, i) => (rule, id: 4090 + i)).ToDictionary(x => x.id, x => x.rule);

    public static IAssessmentRunSubmissionService Create()
    {
        var service = Substitute.For<IAssessmentRunSubmissionService>();
        service.SubmitAsync(Arg.Any<int>(), Arg.Any<User>(), Arg.Any<bool>(), Arg.Any<IReadOnlyCollection<int>?>())
            .Returns(call => new AssessmentRunSubmission
            {
                RunId = call.ArgAt<int>(0), SubmittedAt = new DateTime(2026, 12, 28), Score = 0.5, FindingIds = [71, 72]
            });

        Refuse(NoPermission, new PermissionInvalidException("vulnerabilities_create", 1, "submit an assessment run"));
        Refuse(Missing, new DataNotFoundException("assessment_runs", "404"));
        Refuse(Broken, new InvalidOperationException("internal detail"));
        foreach (var (id, rule) in RuleRuns) Refuse(id, new RuleBrokenException("refused", rule));
        return service;

        void Refuse(int runId, Exception failure) =>
            service.SubmitAsync(runId, Arg.Any<User>(), Arg.Any<bool>(), Arg.Any<IReadOnlyCollection<int>?>()).ThrowsAsync(failure);
    }
}
