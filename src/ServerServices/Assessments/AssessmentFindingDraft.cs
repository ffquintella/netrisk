using System.Globalization;
using System.Text;
using DAL.Entities;
using Model;
using Model.Assessments;
using Tools.Security;

namespace ServerServices.Assessments;

/// <summary>
/// T574 (S72), moved to the server by T567 (M88): the finding a submitted assessment run raises for one scored choice. A
/// submission creates findings only — never a risk; a risk comes from an answer only by hand (M86). The finding names its
/// run in <see cref="Vulnerability.AssessmentRunId"/> and keeps the <see cref="ImportSource"/> and import hash it always had.
/// </summary>
public static class AssessmentFindingDraft
{
    /// <summary>The importer name every assessment-raised finding has carried; reports and the risk index read it.</summary>
    public const string ImportSource = AssessmentRunFindings.ImportSource;

    /// <summary>The prefix of the description, which the db_version 135 backfill reads the run id from.</summary>
    public const string DescriptionPrefix = "Created by assessment run: ";

    /// <summary>The start of the description of every finding <paramref name="runId"/> raised, before it named its run in a column.</summary>
    public static string DescriptionStart(int runId) => DescriptionPrefix + runId.ToString(CultureInfo.InvariantCulture) + " - ";

    /// <summary>The option's risk subject when it has one, else its answer text.</summary>
    public static string Subject(AssessmentAnswer option) =>
        option.RiskSubject is { Length: > 0 } ? Encoding.UTF8.GetString(option.RiskSubject) : option.Answer;

    /// <summary>
    /// The import hash, computed exactly as it has been since assessments first raised findings, so the key already
    /// stored on existing findings keeps its meaning. The first four ids are summed as numbers before the text is
    /// appended, as the original expression did.
    /// </summary>
    public static string Hash(AssessmentRun run, AssessmentAnswer option) => Hash(run, option, option.RiskScore.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Every hash a finding already raised for the option may carry: today's, and — the desktop raised findings until T567,
    /// writing the score in its own culture — the one with a comma as the decimal mark. They differ only for a fractional score.
    /// </summary>
    public static IReadOnlyCollection<string> KnownHashes(AssessmentRun run, AssessmentAnswer option)
    {
        var score = option.RiskScore.ToString(CultureInfo.InvariantCulture);
        return new HashSet<string> { Hash(run, option, score), Hash(run, option, score.Replace('.', ',')) };
    }

    private static string Hash(AssessmentRun run, AssessmentAnswer option, string score) =>
        HashTool.CreateSha1((option.Id + option.AssessmentId + option.QuestionId + run.EntityId).ToString(CultureInfo.InvariantCulture) +
                            option.Answer + run.Id.ToString(CultureInfo.InvariantCulture) + score + Subject(option));

    /// <summary>The finding for <paramref name="option"/>, chosen in <paramref name="run"/>, raised by <paramref name="analystId"/>.</summary>
    public static Vulnerability Build(AssessmentRun run, string? assessmentName, AssessmentAnswer option, int? analystId,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(option);

        var subject = Subject(option);
        return new Vulnerability
        {
            Status = (ushort)IntStatus.New,
            FirstDetection = now,
            LastDetection = now,
            DetectionCount = 1,
            Title = subject,
            Severity = Math.Round(option.RiskScore, 0).ToString(CultureInfo.InvariantCulture),
            Score = option.RiskScore,
            Description = DescriptionStart(run.Id) + assessmentName + "\n" +
                          "Answer: " + option.Answer + "\n" +
                          "Risk: " + option.RiskScore.ToString(CultureInfo.InvariantCulture) + "\n" +
                          "Subject: " + subject,
            ImportSource = ImportSource,
            AssessmentRunId = run.Id,
            // The run's entity: the vulnerability scope filter reads entity_id, so a finding without one is invisible to
            // every reader who has no global scope.
            EntityId = run.EntityId,
            HostId = run.HostId,
            AnalystId = analystId,
            ImportHash = Hash(run, option)
        };
    }
}
