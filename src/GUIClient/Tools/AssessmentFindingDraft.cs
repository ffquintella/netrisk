using System;
using System.Globalization;
using System.Text;
using DAL.Entities;
using DAL.EntitiesDto;
using Model;
using Tools.Security;

namespace GUIClient.Tools;

/// <summary>
/// T574 (S72): the finding a submitted assessment run raises for one scored choice. A submission creates findings
/// only — never a risk; a risk comes from an answer only by hand (M86). The finding names its run in
/// <see cref="Vulnerability.AssessmentRunId"/> and keeps the <see cref="ImportSource"/> and import hash it always had.
/// </summary>
public static class AssessmentFindingDraft
{
    /// <summary>The importer name every assessment-raised finding has carried; reports and the risk index read it.</summary>
    public const string ImportSource = "assessment";

    /// <summary>The prefix of the description, which the db_version 135 backfill reads the run id from.</summary>
    public const string DescriptionPrefix = "Created by assessment run: ";

    /// <summary>The option's risk subject when it has one, else its answer text.</summary>
    public static string Subject(AssessmentAnswer option) =>
        option.RiskSubject is { Length: > 0 } ? Encoding.UTF8.GetString(option.RiskSubject) : option.Answer;

    /// <summary>
    /// The import hash, computed exactly as it has been since assessments first raised findings, so the key already
    /// stored on existing findings keeps its meaning. The first four ids are summed as numbers before the text is
    /// appended, as the original expression did.
    /// </summary>
    public static string Hash(AssessmentRun run, AssessmentAnswer option) =>
        HashTool.CreateSha1(option.Id + option.AssessmentId + option.QuestionId + run.EntityId + option.Answer + run.Id +
                            option.RiskScore + Subject(option));

    /// <summary>The finding for <paramref name="option"/>, chosen in <paramref name="run"/>, raised by <paramref name="analystId"/>.</summary>
    public static VulnerabilityDto Build(AssessmentRun run, string? assessmentName, AssessmentAnswer option, int? analystId,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(option);

        var subject = Subject(option);
        var finding = new VulnerabilityDto
        {
            Id = 0,
            Status = (ushort)IntStatus.New,
            LastDetection = now,
            DetectionCount = 1,
            Title = subject,
            FirstDetection = now,
            Severity = Math.Round(option.RiskScore, 0).ToString(CultureInfo.InvariantCulture),
            Score = option.RiskScore,
            Description = DescriptionPrefix + run.Id + " - " + assessmentName + "\n" +
                          "Answer: " + option.Answer + "\n" +
                          "Risk: " + option.RiskScore + "\n" +
                          "Subject: " + subject,
            ImportSource = ImportSource,
            AssessmentRunId = run.Id,
            // The run's entity: the vulnerability scope filter reads entity_id, so a finding without one is invisible to
            // every reader who has no global scope.
            EntityId = run.EntityId,
            AnalystId = analystId,
            ImportHash = Hash(run, option)
        };

        if (run.HostId != null) finding.HostId = run.HostId.Value;
        return finding;
    }
}
