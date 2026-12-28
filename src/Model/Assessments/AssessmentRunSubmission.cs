using System;
using System.Collections.Generic;

namespace Model.Assessments;

/// <summary>What a caller may ask of <c>POST /Assessments/runs/{runId}/submit</c> (M88, T567). The body is optional.</summary>
public sealed class AssessmentRunSubmissionRequest
{
    /// <summary>The most options a request may name: more is refused before anything is read.</summary>
    public const int MaxExpectedOptions = 5000;

    /// <summary>
    /// The options the caller was shown as raising a finding, in any order; null when it was shown none. When given, a run
    /// that would now raise another set is refused (<see cref="AssessmentRunSubmissionRules.FindingsChanged"/>) and nothing
    /// is written, so what is created is what somebody approved.
    /// </summary>
    public List<int>? ExpectedOptionIds { get; set; }
}

/// <summary>What a submission did (M88, T567): ids, counts and the score — never an answer.</summary>
public sealed class AssessmentRunSubmission
{
    public int RunId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime SubmittedAt { get; set; }

    /// <summary>The run's score in [0, 1]; null when nothing scorable was answered (<see cref="AssessmentRunScore"/>).</summary>
    public double? Score { get; set; }

    /// <summary>The findings this submission created.</summary>
    public List<int> FindingIds { get; set; } = [];

    /// <summary>How many findings the run already had for its answers, by import hash: not created again.</summary>
    public int ExistingFindings { get; set; }
}

/// <summary>The rules a submission breaks, answered 409 by the API and named by the clients.</summary>
public static class AssessmentRunSubmissionRules
{
    /// <summary>The run is submitted already: it is submitted once, and its answers are read-only.</summary>
    public const string RunSubmitted = "run_submitted";

    /// <summary>The run is cancelled.</summary>
    public const string RunCancelled = "run_cancelled";

    /// <summary>The findings the run would raise are not those the caller was shown.</summary>
    public const string FindingsChanged = "findings_changed";

    /// <summary>The run's entity is outside the caller's entity scope, so its findings cannot be created.</summary>
    public const string EntityOutsideScope = "entity_outside_scope";
}
