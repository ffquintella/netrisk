using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DAL.Entities;
using JetBrains.Annotations;
using Model;
using ServerServices.Assessments;
using Tools.Security;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T574 (S72): the finding a submitted assessment run raises names its run as a structured origin and keeps the importer
/// name and the import hash it always had — built by the server since T567 (M88).
/// </summary>
[TestSubject(typeof(AssessmentFindingDraft))]
public class AssessmentFindingDraftTest
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private static AssessmentRun Run(int? hostId = 7) => new() { Id = 10, AssessmentId = 1, EntityId = 4, HostId = hostId };

    private static AssessmentAnswer Option(string? subject = "Weak VPN", float score = 4f) => new()
    {
        Id = 5, AssessmentId = 1, QuestionId = 3, Answer = "No", RiskScore = score,
        RiskSubject = subject is null ? [] : Encoding.UTF8.GetBytes(subject)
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
        Assert.Equal(1, finding.DetectionCount);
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
    /// The hash computed since assessments first raised findings: the first four ids summed as numbers, then the answer, run
    /// id, score and subject appended as text. A change here would give new findings a key the existing ones do not share.
    /// </summary>
    [Fact]
    public void TestTheDedupHashIsUnchanged()
    {
        Assert.Equal(HashTool.CreateSha1("13No104Weak VPN"), AssessmentFindingDraft.Build(Run(), "PENTEST", Option(), 2, Now).ImportHash);
    }

    /// <summary>
    /// The desktop wrote a fractional score in its own culture, the server writes it one way: the same key whatever the
    /// server's culture, and a finding raised by a comma-decimal desktop is still recognised.
    /// </summary>
    [Fact]
    public void TestAFractionalScoreHasOneHashAndTheDesktopsCommaIsStillKnown()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
            var finding = AssessmentFindingDraft.Build(Run(), "PENTEST", Option(score: 4.5f), 2, Now);

            Assert.Equal(HashTool.CreateSha1("13No104.5Weak VPN"), finding.ImportHash);
            Assert.Contains("Risk: 4.5\n", finding.Description);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        Assert.Equal(new[] { HashTool.CreateSha1("13No104.5Weak VPN"), HashTool.CreateSha1("13No104,5Weak VPN") }.Order(),
            AssessmentFindingDraft.KnownHashes(Run(), Option(score: 4.5f)).Order());
        Assert.Single(AssessmentFindingDraft.KnownHashes(Run(), Option()));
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

    /// <summary>The db_version 135 backfill reads the run id right after the prefix this class writes.</summary>
    [Fact]
    public void TestTheBackfillReadsTheRunIdWhereTheDescriptionPutsIt()
    {
        var data = Source("ConsoleClient", "DB", "Data", "135.sql");

        Assert.Contains($"SUBSTRING(v.`Description`, {AssessmentFindingDraft.DescriptionPrefix.Length + 1})", data);
        Assert.Contains($"REGEXP '^{AssessmentFindingDraft.DescriptionPrefix}[0-9]+ - '", data);
        Assert.Contains($"v.`ImportSource` = '{AssessmentFindingDraft.ImportSource}'", data);
    }
}
