using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GUIClient.Tests.Agents;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T567 (S74 Defect #3): the run viewer submits with one call — the server scores the run, raises its findings and closes it
/// in one transaction — and no form of the desktop sends a run's status, so a copy read before a submission cannot reopen
/// the run. GUIClient.Tests cannot load the view-models (Avalonia), so they are checked at the source.
/// </summary>
public class AssessmentRunViewerSubmitTest
{
    private static string Source(params string[] relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(relative).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }

        throw new InvalidOperationException($"Could not find {Path.Combine(relative)} walking up from {AppContext.BaseDirectory}.");
    }

    private static string Viewer() => Source("GUIClient", "ViewModels", "Assessments", "AssessmentRunViewerViewModel.cs");

    /// <summary>The body of one method: from its signature to the closing brace at its own indentation.</summary>
    private static string Method(string source, string signature)
    {
        var match = Regex.Match(source, @"^ {4}(private|protected|internal|public)[^\r\n]*\b" + Regex.Escape(signature) + @"\(.*?^ {4}\}", RegexOptions.Singleline | RegexOptions.Multiline);
        Assert.True(match.Success, $"{signature} was not found.");
        return match.Value;
    }

    private static string SubmitRegion()
    {
        var match = Regex.Match(Viewer(), @"#region SUBMIT(?<body>.*?)#endregion", RegexOptions.Singleline);
        Assert.True(match.Success, "The run viewer's SUBMIT region was not found.");
        return match.Groups["body"].Value;
    }

    /// <summary>
    /// The viewer builds no finding and writes no run: the submission is the server's. It never touches a risk either
    /// (T574, S72 D4).
    /// </summary>
    [Fact]
    public void TestTheViewerSubmitsWithOneCallAndWritesNothingItself()
    {
        var submit = SubmitRegion();

        Assert.Single(Regex.Matches(submit, @"AssessmentsService\.SubmitRunAsync\("));
        Assert.DoesNotMatch(new Regex(@"UpdateAssessmentRun|CreateAsync|AddActionAsync|VulnerabilityDto|NrAction"), submit);
        Assert.DoesNotContain("IVulnerabilitiesService", Viewer());
        Assert.DoesNotMatch(new Regex(@"Risks?Service|RiskLinks|PendingRisk|CreateRisk|new\s+Risk\b|Hypothesis",
            RegexOptions.IgnoreCase), submit);
    }

    /// <summary>
    /// Before the call: the drafts are saved, an agent's write is not landing, and no draft is left unsaved — the server
    /// submits what it holds, and the run is read-only after. The user is told a typed reason, never the exception's text.
    /// </summary>
    [Fact]
    public void TestTheViewerSubmitsOnlyOnceEveryDraftIsSaved()
    {
        var submit = Method(Viewer(), "SubmitAsync");
        var order = new[] { "FlushPendingAsync()", "WriteInFlight()", "HasPendingDrafts()", "SubmitRunAsync(" }
            .Select(step => submit.IndexOf(step, StringComparison.Ordinal)).ToList();

        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.Contains("AssessmentRunCowork.SubmitFailureKey(ex)", submit);
        Assert.DoesNotContain("ex.Message", submit);
    }

    /// <summary>
    /// Closing the viewer and saving the run dialog write the run's comments through the endpoint that also takes a status:
    /// both send none, or a copy read before a submission (another user's, an agent's) would reopen the run.
    /// </summary>
    [Fact]
    public void TestNoFormSendsTheRunsStatusSoAStaleCopyNeverReopensIt()
    {
        var persist = Method(Viewer(), "PersistRunStateAsync");
        Assert.Contains("dto.Status = null;", persist);
        Assert.True(persist.IndexOf("dto.Status = null;", StringComparison.Ordinal) <
                    persist.IndexOf("UpdateAssessmentRun(", StringComparison.Ordinal), "The status is cleared after the write.");

        var dialog = Source("GUIClient", "ViewModels", "Assessments", "AssessmentRunDialogViewModel.cs");
        Assert.DoesNotContain("Status = _assessmentRun.Status", dialog);
        Assert.Contains("Status = null", dialog);
    }

    /// <summary>T574 (S72): an agent reads which run raised a finding.</summary>
    [Fact]
    public async Task TestTheAgentReadsTheOriginOfAFinding()
    {
        var raised = await AgentReadRig.OverFixtures(new AgentReadFixtures { FindingAssessmentRunId = 10 })
            .CallAsync("get_finding", new JsonObject { ["finding_id"] = 1 });
        var other = await AgentReadRig.OverFixtures().CallAsync("get_finding", new JsonObject { ["finding_id"] = 1 });

        Assert.Equal(10, (int?)raised.Data!["assessment_run_id"]);
        Assert.Null(other.Data!["assessment_run_id"]);
    }
}
