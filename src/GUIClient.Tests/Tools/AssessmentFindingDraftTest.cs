using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Tests.Agents;
using GUIClient.Tools;
using JetBrains.Annotations;
using Model;
using Tools.Security;
using Xunit;

namespace GUIClient.Tests.Tools;

/// <summary>
/// T574 (S72): a submitted assessment run raises findings only — never a risk — and each finding names its run as a
/// structured origin, keeping the importer name and the import hash it always had.
/// </summary>
[TestSubject(typeof(AssessmentFindingDraft))]
public class AssessmentFindingDraftTest
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0);

    private static AssessmentRun Run(int? hostId = 7) => new() { Id = 10, AssessmentId = 1, EntityId = 4, HostId = hostId };

    private static AssessmentAnswer Option(string? subject = "Weak VPN") => new()
    {
        Id = 5, AssessmentId = 1, QuestionId = 3, Answer = "No", RiskScore = 4f,
        RiskSubject = subject is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(subject)
    };

    [Fact]
    public void TestTheFindingNamesItsRunAsItsOrigin()
    {
        var finding = AssessmentFindingDraft.Build(Run(), "PENTEST", Option(), 2, Now);

        Assert.Equal(10, finding.AssessmentRunId);
        Assert.Equal(4, finding.EntityId);
        Assert.Equal("assessment", finding.ImportSource);
        Assert.Equal(0, finding.Id);
        Assert.Equal((ushort)IntStatus.New, finding.Status);
        Assert.Equal("Weak VPN", finding.Title);
        Assert.Equal("4", finding.Severity);
        Assert.Equal(4d, finding.Score);
        Assert.Equal(2, finding.AnalystId);
        Assert.Equal(7, finding.HostId);
        Assert.Equal(Now, finding.FirstDetection);
        Assert.Equal(Now, finding.LastDetection);
        Assert.StartsWith("Created by assessment run: 10 - PENTEST\n", finding.Description);
    }

    [Fact]
    public void TestARunWithoutAHostRaisesAHostlessFinding()
    {
        Assert.Null(AssessmentFindingDraft.Build(Run(hostId: null), "PENTEST", Option(), 2, Now).HostId);
    }

    [Fact]
    public void TestAnOptionWithoutASubjectIsTitledByItsAnswer()
    {
        Assert.Equal("No", AssessmentFindingDraft.Build(Run(), "PENTEST", Option(subject: null), 2, Now).Title);
    }

    /// <summary>
    /// The hash the viewer has always computed: the first four ids summed as numbers, then the answer, run id, score
    /// and subject appended as text. A change here would give new findings a key the existing ones do not share.
    /// </summary>
    [Fact]
    public void TestTheDedupHashIsUnchanged()
    {
        Assert.Equal(HashTool.CreateSha1("13No104Weak VPN"), AssessmentFindingDraft.Build(Run(), "PENTEST", Option(), 2, Now).ImportHash);
    }

    private static string Source(params string[] relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(new[] { directory.FullName }.Concat(relative).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }

        throw new InvalidOperationException($"Could not find {Path.Combine(relative)} walking up from {AppContext.BaseDirectory}.");
    }

    private static string SubmitRegion()
    {
        var viewer = Source("GUIClient", "ViewModels", "Assessments", "AssessmentRunViewerViewModel.cs");
        var match = Regex.Match(viewer, @"#region SUBMIT(?<body>.*?)#endregion", RegexOptions.Singleline);
        Assert.True(match.Success, "The run viewer's SUBMIT region was not found.");
        return match.Groups["body"].Value;
    }

    /// <summary>
    /// The rule this task states: submitting an assessment run creates vulnerabilities and nothing else — no risk and
    /// no pending risk. The viewer is the only code that raises findings from a run, and GUIClient.Tests cannot load it
    /// (Avalonia), so its submit is checked at the source: every finding is built here, sent to the vulnerability
    /// service, and no risk service, risk link or pending risk is touched.
    /// </summary>
    [Fact]
    public void TestSubmittingARunRaisesVulnerabilitiesOnlyNeverARisk()
    {
        var submit = SubmitRegion();

        Assert.Contains("AssessmentFindingDraft.Build(", submit);
        Assert.Contains("VulnerabilitiesService.CreateAsync(", submit);
        Assert.DoesNotContain("new VulnerabilityDto", submit);
        Assert.DoesNotMatch(new Regex(@"Risks?Service|RiskLinks|PendingRisk|CreateRisk|new\s+Risk\b|Hypothesis",
            RegexOptions.IgnoreCase), submit);
    }

    /// <summary>The db_version 135 backfill reads the run id right after the prefix this class writes.</summary>
    [Fact]
    public void TestTheBackfillReadsTheRunIdWhereTheDescriptionPutsIt()
    {
        var data = Source("ConsoleClient", "DB", "Data", "135.sql");

        Assert.Contains($"SUBSTRING(v.`Description`, {AssessmentFindingDraft.DescriptionPrefix.Length + 1})", data);
        Assert.Contains($"REGEXP '^{AssessmentFindingDraft.DescriptionPrefix}[0-9]+ - '", data);
        Assert.Contains($"v.`ImportSource` = '{AssessmentFindingDraft.ImportSource}'", data);
    }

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
