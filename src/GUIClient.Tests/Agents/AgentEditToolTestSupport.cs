using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DTO;
using Model.Entities;
using Model.Exceptions;
using Model.ExploitationSignals;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// One editable item of every kind, id 1, behind substituted ClientServices that record every write. The item text
/// carries what must never travel back to the agent (a vault reference, an injection), so a test can check the edit
/// result echoes none of it.
/// </summary>
internal sealed class AgentEditFixtures
{
    public Risk Risk { get; } = new()
    {
        Id = 1, Subject = "Ransomware on payroll", Status = "New", Notes = "Old notes " + AgentReadFixtures.Vault,
        ScenarioCause = "Phishing", LastUpdate = new DateTime(2026, 2, 1), SubmissionDate = new DateTime(2026, 1, 1)
    };

    /// <summary>
    /// M72 D3: the risks' scores and their associated entity (<c>GET /Risks/{id}/Entity</c>), served by the substitute and
    /// covered by the risk version. A risk missing here has no score / no entity (404).
    /// </summary>
    public Dictionary<int, RiskScoring> Scorings { get; } = new()
    {
        [1] = new RiskScoring { Id = 1, ScoringMethod = 1, ClassicLikelihood = 2, ClassicImpact = 3, CalculatedRisk = 4.5f }
    };

    public Dictionary<int, int> RiskEntities { get; } = new() { [1] = 1 };

    /// <summary>The risk's version as get_risk hands it out now.</summary>
    public string RiskVersion(Risk risk) =>
        AgentVersions.Risk(risk, Scorings.GetValueOrDefault(risk.Id), RiskEntities.TryGetValue(risk.Id, out var e) ? e : null);

    public Vulnerability Finding { get; } = new()
    {
        Id = 1, Title = "OpenSSL " + AgentReadFixtures.Injection, Severity = "High", Status = 1,
        LifecycleStatus = FindingStatus.Active, FixTeamId = 2, LastDetection = new DateTime(2026, 3, 1)
    };

    /// <summary>T667, T668: a second finding for the batch tools — active, fixed by team Red (3), no risk linked.</summary>
    public Vulnerability SecondFinding { get; } = new()
    {
        Id = 2, Title = "Weak TLS on the portal", Severity = "Medium", Status = 1,
        LifecycleStatus = FindingStatus.Active, FixTeamId = 3, LastDetection = new DateTime(2026, 3, 2)
    };

    /// <summary>T635: per finding, its triage history, its technique links and its fix requests (the list read alone carries these).</summary>
    public Dictionary<int, List<FindingStatusHistory>> FindingHistory { get; } = new();
    public Dictionary<int, List<AttackTechniqueDto>> FindingTechniques { get; } = new();
    public Dictionary<int, List<FixRequest>> FindingFixRequests { get; } = new();

    /// <summary>T635: the findings DELETE /Vulnerabilities/{id} removed; a read of one answers 404 from then on.</summary>
    public List<int> DeletedFindings { get; } = new();

    /// <summary>T635: what the delete throws; with <see cref="FindingDeleteLands"/> the finding goes all the same.</summary>
    public Exception? FindingDeleteFailure { get; set; }
    public bool? FindingDeleteLands { get; set; }

    /// <summary>T635: what delete_finding must be told: everything that goes with the finding.</summary>
    public int FindingDependantCount(int id) => FindingOf(id).Risks.Count + FindingOf(id).Actions.Count +
        (FindingHistory.GetValueOrDefault(id)?.Count ?? 0) + (FindingTechniques.GetValueOrDefault(id)?.Count ?? 0) +
        (FindingFixRequests.GetValueOrDefault(id)?.Count ?? 0);

    /// <summary>T636: GET /Technologies, the list a finding's technology comes from; null leaves the service out.</summary>
    public ITechnologiesService? Technologies { get; set; } = Substitute.For<ITechnologiesService>();
    public List<Technology> TechnologyList { get; } = new() { new Technology { Value = 1, Name = "Not Specified" }, new Technology { Value = 2, Name = "Web" } };

    /// <summary>T636: what create_finding made, listed and read back after findings 1 and 2.</summary>
    public List<Vulnerability> CreatedFindings { get; } = new();

    /// <summary>T636: what reached POST and PUT /Vulnerabilities, a copy each, in order; and the filters the list was asked.</summary>
    public List<Vulnerability> FindingWrites { get; } = new();
    public List<string> FindingFilters { get; } = new();

    /// <summary>T636: a read of finding 1 or 2 is a row of its own, so what a tool sets on it reaches NetRisk by the PUT alone.</summary>
    public bool FindingReadsAreCopies { get; set; }

    /// <summary>T636: what a finding's POST or PUT throws; with <see cref="FindingWriteLands"/> it is saved all the same.</summary>
    public Exception? FindingWriteFailure { get; set; }
    public bool? FindingWriteLands { get; set; }

    /// <summary>The finding the substitutes hold under <paramref name="id"/>: 1, 2 or one create_finding made.</summary>
    public Vulnerability FindingOf(int id) =>
        CreatedFindings.FirstOrDefault(v => v.Id == id) ?? (id == SecondFinding.Id ? SecondFinding : Finding);

    /// <summary>A row of its own with the same columns and the same linked records, as a read over HTTP gives one.</summary>
    public static Vulnerability CopyOf(Vulnerability v)
    {
        var copy = new Vulnerability();
        foreach (var column in typeof(Vulnerability).GetProperties().Where(p => p.CanWrite)) column.SetValue(copy, column.GetValue(v));
        return copy;
    }

    public List<Team> Teams { get; } = new() { new Team { Value = 2, Name = "Blue" }, new Team { Value = 3, Name = "Red" } };

    public Incident Incident { get; } = new()
    {
        Id = 1, Name = "2026-7", Description = "Phishing wave", Impact = "Low", LastUpdate = new DateTime(2026, 4, 2)
    };

    /// <summary>M88: an open run (status 0, <c>AssessmentStatus.Open</c>) — the run tools refuse a submitted one (1).</summary>
    public AssessmentRun Run { get; } = new() { Id = 1, AssessmentId = 1, EntityId = 1, Status = 0, Comments = "Old comment" };

    /// <summary>M88 (T562): the run's answers as the run viewer saved them (<c>GET runs/{runId}/answers/draft</c>).</summary>
    public List<AssessmentRunAnswer> DraftAnswers { get; } = new();

    /// <summary>M88 (T563): the runs <c>create_assessment_run</c> opened, listed after <see cref="Run"/>.</summary>
    public List<AssessmentRun> CreatedRuns { get; } = new();

    /// <summary>M88 (T563): what reached <c>POST /Assessments/{id}/runs</c>, in order.</summary>
    public List<AssessmentRunDto> RunCreations { get; } = new();

    /// <summary>M88: the creation times out — after the run landed (true) or before (false); null answers normally.</summary>
    public bool? RunCreationTimesOutAfterLanding { get; set; }

    /// <summary>M88 (T568): what reached <c>POST /Assessments/runs/{runId}/submit</c>, in order: the run and the options shown.</summary>
    public List<(int Run, IReadOnlyCollection<int>? Expected)> Submissions { get; } = new();

    /// <summary>M88 (T568): the submission is refused or fails with this; nothing is written.</summary>
    public Exception? SubmissionFailure { get; set; }

    /// <summary>M88 (T568): the submission times out — after it landed (true) or before (false); null answers normally.</summary>
    public bool? SubmissionTimesOutAfterLanding { get; set; }

    /// <summary>M88 (T568): how many of the findings the run had before it was submitted (not created again).</summary>
    public int FindingsBeforeSubmission { get; set; }

    /// <summary>M88: the run's evidence files, read for the answers version's evidence counts (D7).</summary>
    public List<Model.Assessments.AssessmentAnswerEvidence> RunEvidence { get; } = new();

    /// <summary>M108 (T661): the evidence files DELETE took away, in order (run, question, unique name).</summary>
    public List<(int Run, int Question, string UniqueName)> DeletedEvidence { get; } = new();

    /// <summary>M108 (T661): when set, the evidence DELETE fails with it.</summary>
    public Exception? EvidenceDeleteFailure { get; set; }

    /// <summary>M108 (T661): an evidence file of run 1, attached by <paramref name="owner"/> (the signed-in user by default).</summary>
    public Model.Assessments.AssessmentAnswerEvidence AddEvidence(int id, int questionId = 1, string name = "report.pdf", int? owner = null)
    {
        var file = new Model.Assessments.AssessmentAnswerEvidence
        {
            Id = id, Name = name, UniqueName = "ev-unique-" + id, Size = 2048, QuestionId = questionId, OwnerId = owner ?? AgentRig.UserId,
            AssessmentRunAnswerId = 900 + questionId, Type = "application/pdf", Timestamp = new DateTime(2026, 12, 16, 9, 30, 0)
        };
        RunEvidence.Add(file);
        return file;
    }

    /// <summary>
    /// M108 (T662): each incident's recorded timeline (GET /Incidents/{id}/Timeline): incident 1's entry 61 is the signed-in
    /// user's, 62 someone else's.
    /// </summary>
    public Dictionary<int, List<IncidentTimelineEntryDto>> Timelines { get; } = new()
    {
        [1] = new()
        {
            new() { Id = 61, IncidentId = 1, At = new DateTime(2026, 12, 14, 10, 5, 0), UserId = AgentRig.UserId, Text = "Gateway rule added" },
            new() { Id = 62, IncidentId = 1, At = new DateTime(2026, 12, 14, 11, 0, 0), UserId = 4, Text = "Users warned" }
        }
    };

    public IncidentTimelineEntryDto TimelineEntryOf(int id) => Timelines.Values.SelectMany(t => t).Single(t => t.Id == id);

    /// <summary>M108 (T662): what reached PUT and DELETE /Incidents/{id}/Timeline/{entryId}, in order.</summary>
    public List<(int Incident, int Entry, string Text)> TimelineUpdates { get; } = new();
    public List<(int Incident, int Entry)> DeletedTimelineEntries { get; } = new();

    /// <summary>M108 (T662): when set, the PUT or the DELETE of an entry fails with it — after it landed when <see cref="TimelineUpdateLands"/>.</summary>
    public Exception? TimelineUpdateFailure { get; set; }
    public bool TimelineUpdateLands { get; set; }
    public Exception? TimelineDeleteFailure { get; set; }

    private static IncidentTimelineEntryDto CopyEntry(IncidentTimelineEntryDto e) =>
        new() { Id = e.Id, IncidentId = e.IncidentId, At = e.At, UserId = e.UserId, Text = e.Text };

    public IAssessmentEvidenceService Evidence { get; } = Substitute.For<IAssessmentEvidenceService>();

    /// <summary>M88 (T565): <c>GET /Files/Types</c>, which lists a PDF row unless a test removes it.</summary>
    public IFilesService Files { get; } = Substitute.For<IFilesService>();

    public List<FileType> FileTypes { get; } = new() { new FileType { Value = 19, Name = "application/pdf" } };

    /// <summary>M88 (T565): each evidence file's content (<c>GET /Files/{name}</c>, in memory).</summary>
    public Dictionary<string, byte[]> EvidenceContents { get; } = new(StringComparer.Ordinal);

    /// <summary>M88 (T565): what reached the evidence upload, in order (run, question, name, bytes).</summary>
    public List<(int Run, int Question, string Name, byte[] Content)> EvidenceUploads { get; } = new();

    /// <summary>M88 (T565): the evidence upload times out — after it landed (true) or before (false); null answers normally.</summary>
    public bool? EvidenceUploadTimesOutAfterLanding { get; set; }

    /// <summary>M88 (T564): question ids whose comment save the server refuses (the PUT fails, nothing stored).</summary>
    public HashSet<int> FailingComments { get; } = new();

    /// <summary>M88 (T564): question ids whose answer save fails with no answer from the server (nothing stored).</summary>
    public HashSet<int> FailingAnswers { get; } = new();

    /// <summary>M88 (T564): the entity options the server offers per question of run 1 (<c>GET …/entity-options</c>).</summary>
    public Dictionary<int, List<Model.Assessments.AssessmentEntityOption>> EntityOptions { get; } = new();

    public Entity Entity { get; } = new()
    {
        Id = 1, DefinitionName = "application", Status = "Active", Updated = new DateTime(2026, 5, 1),
        EntitiesProperties = new List<EntitiesProperty>
        {
            new() { Id = 10, Type = "name", Name = "name-1", Value = "Payroll" },
            new() { Id = 11, Type = "description", Name = "description-1", Value = "Runs payroll" },
            new() { Id = 12, Type = "criticality", Name = "criticality-1", Value = "4" },
            new() { Id = 13, Type = "apiKey", Name = "apiKey-1", Value = "AKIA-literal-api-key" }
        }
    };

    public Entity Person { get; } = new()
    {
        Id = 3, DefinitionName = "person", Status = "Active",
        EntitiesProperties = new List<EntitiesProperty>
        {
            new() { Id = 30, Type = "name", Name = "name-3", Value = "Ana" },
            // M78: the address a started plan e-mails her report link to; never shown to the user or the agent.
            new() { Id = 31, Type = "email", Name = "email-3", Value = "ana@example.test" }
        }
    };

    public Host Host { get; } = new() { Id = 1, HostName = "web01", Ip = "10.0.0.1", Source = "scan", Comment = "old", Os = "Linux" };

    /// <summary>
    /// M91 (T597–T599): a host a person entered (source manual), on team Blue under Payroll — the one update_host and
    /// delete_host change by default. <see cref="Host"/> came from a scan, so the import keeps its name and addresses.
    /// </summary>
    public Host ManualHost { get; } = new()
    {
        Id = 2, HostName = "app-01", Ip = "203.0.113.10", Fqdn = "app-01.example.com", Source = "manual", Status = 42,
        TeamId = 2, EntityId = 1, Os = "Linux", RegistrationDate = new DateTime(2026, 6, 1)
    };

    /// <summary>M91: every host GET /Hosts answers, by id or by filter; what create_host made lands here.</summary>
    public List<Host> HostMap { get; } = new();

    /// <summary>M91 (T599): GET /Hosts/{id}/VulnerabilitySummary per host; a host missing here has no finding.</summary>
    public Dictionary<int, HostVulnerabilitySummaryDto> HostSummaries { get; } = new();

    /// <summary>M91 (T599): GET /Hosts/{id}/Services per host; a host missing here has none.</summary>
    public Dictionary<int, List<HostsService>> HostServices { get; } = new();

    /// <summary>M91 (T597): what reached POST /Hosts, in order.</summary>
    public List<Host> HostCreations { get; } = new();

    /// <summary>M91: the filters GET /Hosts was asked, in order.</summary>
    public List<string?> HostFilters { get; } = new();

    /// <summary>The run's answers as the server holds them now; question 2 is answered, question 1 is not.</summary>
    public List<AssessmentRunsAnswer> RunAnswers { get; } = new() { new() { Id = 1, RunId = 1, QuestionId = 2, AnswerId = 3 } };

    /// <summary>What the create tools made (T354): the server's rows, read back by the tools' fresh reads.</summary>
    public List<Risk> CreatedRisks { get; } = new();
    public List<Incident> CreatedIncidents { get; } = new();

    /// <summary>The next incident number the server hands out now.</summary>
    public int NextIncidentSequence { get; set; } = 5;

    /// <summary>An entity the server files a new item under (Track 2 scope), or null.</summary>
    public int? FiledUnderEntity { get; set; }

    // ---- M72: what the risk-review tools read ------------------------------------------------------------------------

    /// <summary>Other risks of the register: an open one (a valid successor) and a closed one.</summary>
    public Risk OpenRisk { get; } = new()
    {
        Id = 2, Subject = "Payroll fraud", Status = "New", LastUpdate = new DateTime(2026, 2, 2), SubmissionDate = new DateTime(2026, 1, 2)
    };

    public Risk ClosedRisk { get; } = new()
    {
        Id = 3, Subject = "Old payroll risk", Status = "Closed", CloseId = 30, LastUpdate = new DateTime(2026, 2, 3),
        SubmissionDate = new DateTime(2026, 1, 3)
    };

    /// <summary>Another entity the risk may be filed under.</summary>
    public Entity Billing { get; } = new()
    {
        Id = 2, DefinitionName = "application", Status = "Active", Updated = new DateTime(2026, 5, 1),
        EntitiesProperties = new List<EntitiesProperty> { new() { Id = 20, Type = "name", Name = "name-2", Value = "Billing" } }
    };

    // ---- M89 (T576–T578, S76): what the risk-link tools read and write -------------------------------------------------

    /// <summary>The run-answer row (<c>assessment_run_answers.id</c>) question 2 of run 1 holds once answered in the viewer.</summary>
    public const int LinkedAnswerId = 760;

    /// <summary>
    /// The risk links of the runs, as the S72 tables hold them: (run, answer row or null for the run's own, risk). Risk 2 is
    /// linked to run 1 and to its answer to question 2; risk 1 to neither.
    /// </summary>
    public List<(int Run, int? Answer, int Risk)> RiskLinks { get; } = new() { (1, null, 2), (1, LinkedAnswerId, 2) };

    /// <summary>Every risk-link write the substitutes received, in order: "LINK run 1 risk 1", "UNLINK answer 760 risk 2"...</summary>
    public List<string> LinkWrites { get; } = new();

    /// <summary>Question 2 of run 1 answered in the run viewer, so its answer row can hold a risk link (made on first use).</summary>
    public void AnswerQuestionTwo()
    {
        if (DraftAnswers.All(a => a.Id != LinkedAnswerId))
            DraftAnswers.Add(new AssessmentRunAnswer
            {
                Id = LinkedAnswerId, AssessmentRunId = 1, AssessmentQuestionId = 2,
                AnswerContentJson = Model.Assessments.AssessmentAnswerValue.Encode("Yes")
            });
    }

    /// <summary>Risk 2 linked to finding 1, as the finding read returns it (made on first use).</summary>
    public void LinkOpenRiskToTheFinding()
    {
        if (Finding.Risks.All(r => r.Id != OpenRisk.Id)) Finding.Risks.Add(OpenRisk);
    }

    private Model.Assessments.AssessmentRunRiskLinks RunRiskLinks(int runId)
    {
        Model.Assessments.AssessmentLinkedRisk Linked(int riskId) => new()
        {
            RiskId = riskId, Subject = new[] { Risk, OpenRisk, ClosedRisk }.FirstOrDefault(r => r.Id == riskId)?.Subject ?? ""
        };
        return new Model.Assessments.AssessmentRunRiskLinks
        {
            RunId = runId,
            Run = new Model.Assessments.AssessmentRiskLinkList
            {
                Risks = RiskLinks.Where(l => l.Run == runId && l.Answer is null).Select(l => Linked(l.Risk)).ToList()
            },
            Answers = RiskLinks.Where(l => l.Run == runId && l.Answer is not null).GroupBy(l => l.Answer!.Value)
                .Select(g => new Model.Assessments.AssessmentAnswerRiskLinks
                {
                    AnswerId = g.Key, QuestionId = DraftAnswers.FirstOrDefault(a => a.Id == g.Key)?.AssessmentQuestionId ?? 0,
                    Risks = g.Select(l => Linked(l.Risk)).ToList()
                }).ToList()
        };
    }

    /// <summary>GET /Users/Listings: id, display name and the login, which no agent ever sees.</summary>
    public List<UserListing> Assignees { get; } = new()
    {
        new() { Id = 4, Name = "Ana Lima", Username = "ana.login" }, new() { Id = 5, Name = "Bruno Reis", Username = "bruno.login" }
    };

    public List<CloseReason> CloseReasons { get; } = new() { new() { Value = 1, Name = "Fully mitigated" }, new() { Value = 2, Name = "Superseded" } };

    public List<Likelihood> Likelihoods { get; } = new[] { "Rare", "Unlikely", "Possible", "Likely", "Almost certain" }
        .Select((name, i) => new Likelihood { Value = i + 1, Name = name }).ToList();

    public List<Impact> Impacts { get; } = new[] { "Insignificant", "Minor", "Moderate", "Major", "Extreme" }
        .Select((name, i) => new Impact { Value = i + 1, Name = name }).ToList();

    /// <summary>
    /// The plans this user can read. Id 8 exists but the server refuses it; any other id does not exist. M78: plans 1 and 2
    /// are approved, plan 3 is a draft awaiting approval.
    /// </summary>
    public List<IncidentResponsePlan> PlansList { get; } = new()
    {
        new()
        {
            Id = 1, Name = "Ransomware playbook", Description = "Contain and recover", Status = 51, HasBeenApproved = true,
            HasBeenUpdated = false, LastUpdate = new DateTime(2026, 6, 1)
        },
        new()
        {
            Id = 2, Name = "Payroll fraud playbook", Description = "Stop the payments", Status = 51, HasBeenApproved = true,
            LastUpdate = new DateTime(2026, 6, 2)
        },
        new()
        {
            Id = 3, Name = "Draft playbook", Description = "Not approved yet", Notes = "Old notes", Status = 28,
            HasBeenApproved = false, LastUpdate = new DateTime(2026, 6, 3)
        }
    };

    /// <summary>Risk 1's mitigation (null: none) and management reviews, and whether Gate A holds on it.</summary>
    public Mitigation? Mitigation { get; set; }

    /// <summary>When set, reading the mitigation fails with it (a 500 or a 403 through the REST client).</summary>
    public Exception? MitigationReadFailure { get; set; }
    public List<MgmtReview> Reviews { get; } = new();
    public bool GateAHolds { get; set; }

    /// <summary>The closures the server received, in order.</summary>
    public List<Closure> Closures { get; } = new();

    // ---- M72: the risk's ATT&CK techniques and the loaded catalogue ----------------------------------------------------

    /// <summary>Whether a catalogue run was applied (Attack/Status.Loaded), and its version.</summary>
    public bool CatalogueLoaded { get; set; } = true;
    public string CatalogueVersion { get; set; } = "17.1";

    /// <summary>The catalogue by technique id: T1086 is revoked (replaced by T1059.001), T1003 deprecated.</summary>
    public Dictionary<string, AttackCatalogueTechniqueDto> Catalogue { get; } = new[]
    {
        Technique("T1566", "Phishing"), Technique("T1078", "Valid Accounts"), Technique("T1059", "Command and Scripting Interpreter"),
        Technique("T1059.001", "PowerShell"), Technique("T1003", "OS Credential Dumping", deprecated: true),
        Technique("T1110", "Brute Force"), Technique("T1190", "Exploit Public-Facing Application"),
        Technique("T1086", "PowerShell (old)", revokedBy: "T1059.001")
    }.ToDictionary(t => t.TechniqueId, StringComparer.Ordinal);

    public static AttackCatalogueTechniqueDto Technique(string id, string name, bool deprecated = false, string? revokedBy = null) =>
        new()
        {
            TechniqueId = id, Name = name, Tactics = new List<string> { "initial-access" }, IsSubtechnique = id.Contains('.'),
            Deprecated = deprecated, Revoked = revokedBy is not null, RevokedByTechniqueId = revokedBy, AttackVersion = "17.1"
        };

    /// <summary>Each risk's links as GET …/Risks/{id}/Techniques answers them: risk 1 holds T1566 and T1078.</summary>
    public Dictionary<int, List<AttackTechniqueDto>> RiskTechniques { get; } = new()
    {
        [1] = new List<AttackTechniqueDto>
        {
            new() { Id = 1, TechniqueId = "T1566", TechniqueName = "Phishing" },
            new() { Id = 2, TechniqueId = "T1078", TechniqueName = "Valid Accounts" }
        }
    };

    /// <summary>Technique ids whose POST (or association ids whose DELETE) the server fails, for partial writes.</summary>
    public HashSet<string> FailingAdds { get; } = new(StringComparer.Ordinal);
    public HashSet<int> FailingDeletes { get; } = new();

    /// <summary>What the server received, in order: "POST T1059" / "DELETE 1".</summary>
    public List<string> TechniqueWrites { get; } = new();

    private int _nextAssociation = 10;

    /// <summary>The risk's techniques_version as get_risk_techniques hands it out now.</summary>
    public string TechniquesVersion(int riskId = 1) =>
        AgentVersions.RiskTechniques(riskId, RiskTechniques.GetValueOrDefault(riskId) ?? new List<AttackTechniqueDto>());

    public IExploitationSignalsService Signals { get; } = Substitute.For<IExploitationSignalsService>();

    // ---- M77: a risk's mitigation plan and its gate state ------------------------------------------------------------

    /// <summary>
    /// The open risk's (risk 2's) mitigation, which update_risk_mitigation changes; risk 1 has none (<see cref="Mitigation"/>
    /// null) until plan_risk_mitigation creates one.
    /// </summary>
    public Mitigation OpenRiskMitigation { get; } = new()
    {
        Id = 21, RiskId = 2, SubmissionDate = new DateTime(2026, 3, 1), LastUpdate = new DateTime(2026, 3, 2),
        PlanningStrategy = 1, MitigationEffort = 1, MitigationCost = 2, MitigationOwner = 4, SubmittedBy = 4,
        CurrentSolution = "Manual reconciliation " + AgentReadFixtures.Vault, SecurityRequirements = "Dual control",
        SecurityRecommendations = "", PlanningDate = new DateOnly(2027, 1, 31), MitigationPercent = 40
    };

    public List<PlanningStrategy> Strategies { get; } = new() { new() { Value = 1, Name = "Mitigate" }, new() { Value = 2, Name = "Transfer" } };
    public List<MitigationEffort> Efforts { get; } = new() { new() { Value = 1, Name = "Minor" }, new() { Value = 2, Name = "Considerable" } };
    public List<MitigationCost> Costs { get; } = new() { new() { Value = 1, Name = "Low" }, new() { Value = 2, Name = "High" } };

    /// <summary>What reached POST /Mitigations and PUT /Mitigations/{id}, in order.</summary>
    public List<MitigationDto> CreatedMitigations { get; } = new();
    public List<MitigationDto> SavedMitigations { get; } = new();

    /// <summary>Each risk's flags as GET /RiskFlags/Risks/{id} answers them (every flag clear unless a test sets one).</summary>
    public Dictionary<int, List<Model.RiskFlags.RiskFlagStateDto>> FlagRows { get; } = new();

    /// <summary>The declarations PUT /RiskFlags/Risks/{id}/Flags/{code} received: (risk, code, reason).</summary>
    public List<(int Risk, RiskFlagCode Code, string Reason)> Declarations { get; } = new();

    /// <summary>M108 (T663): the withdrawals DELETE /RiskFlags/Risks/{id}/Flags/{code} received: (risk, code, reason).</summary>
    public List<(int Risk, RiskFlagCode Code, string Reason)> Withdrawals { get; } = new();

    /// <summary>M108 (T663): when set, the withdrawal fails with it — after it landed when <see cref="WithdrawalLands"/>.</summary>
    public Exception? WithdrawalFailure { get; set; }
    public bool WithdrawalLands { get; set; }

    /// <summary>M108 (T663): flag <paramref name="code"/> declared on a risk by someone else, with a note; derived too when asked.</summary>
    public void Declare(RiskFlagCode code, int riskId = 1, bool derived = false)
    {
        FlagsState(riskId);
        var row = FlagRows[riskId].Single(r => r.Code == code);
        (row.Declared, row.DeclaredReason, row.DeclaredAt, row.DeclaredById) =
            (true, "Declared at the annual review", new DateTime(2026, 10, 1), 4);
        if (derived) (row.Derived, row.DerivedBasis) = (true, "A basis NetRisk computed");
    }

    /// <summary>The review requests POST /Risks/{id}/RequestReview received: (risk, reason).</summary>
    public List<(int Risk, string Reason)> ReviewRequests { get; } = new();

    /// <summary>The <c>X-NetRisk-Agent</c> scope each write call ran in (AgentCallContext.Current), by the call's name.</summary>
    public List<(string Call, string? Agent)> WriteScopes { get; } = new();

    public IRiskGovernanceService Governance { get; } = Substitute.For<IRiskGovernanceService>();

    // ---- M97 (T627, T628, S80): what goes with a deleted risk, and the mitigation tasks an agent may cancel -----------

    /// <summary>
    /// GET /Risks/{id}/MitigationTasks per risk: risk 2's plan (21) holds an open task, a completed one with its evidence
    /// and a cancelled one. A risk missing here has none.
    /// </summary>
    public Dictionary<int, List<MitigationTask>> RiskTasks { get; } = new()
    {
        [2] = new List<MitigationTask>
        {
            new() { Id = 31, MitigationId = 21, Title = "Enable MFA on the payroll portal", Status = MitigationTaskStatus.Open,
                OwnerId = 4, DueDate = new DateTime(2027, 1, 15), Description = "Phase 1", AcceptanceCriterion = "All admins enrolled" },
            new() { Id = 32, MitigationId = 21, Title = "Write the runbook", Status = MitigationTaskStatus.Completed,
                CompletedAt = new DateTime(2026, 11, 2), CompletionEvidence = "Runbook v1 approved" },
            new() { Id = 33, MitigationId = 21, Title = "Buy a token vault", Status = MitigationTaskStatus.Cancelled }
        }
    };

    /// <summary>A task of <see cref="RiskTasks"/> by id, as the server holds it now.</summary>
    public MitigationTask RiskTaskOf(int id) => RiskTasks.Values.SelectMany(t => t).Single(t => t.Id == id);

    /// <summary>What reached PUT /MitigationTasks/{id}, in order.</summary>
    public List<Model.Governance.MitigationTaskRequest> TaskUpdates { get; } = new();

    /// <summary>GET /Risks/{id}/Acceptances and the risk's decisions (GET /RiskFlags/Risks/{id}/Decisions) per risk.</summary>
    public Dictionary<int, List<RiskAcceptance>> RiskAcceptances { get; } = new();
    public Dictionary<int, List<Model.RiskFlags.RiskDecisionDto>> RiskDecisions { get; } = new();

    /// <summary>
    /// T658: every DELETE's answer is lost on the way back (a dropped connection) when set — true: the deletion landed all the
    /// same, false: it never reached the server. Null: every one is answered.
    /// </summary>
    public bool? LostDeleteLands { get; set; }

    /// <summary>T658: <see cref="LostDeleteLands"/> for every fake that answers a DELETE, whichever tool sends it.</summary>
    public void LoseEveryDeleteAnswer(bool lands)
    {
        LostDeleteLands = lands;
        var lost = new RestComunicationException("Error deleting", new System.Net.Http.HttpRequestException("timed out"));
        (FindingDeleteLands, FindingDeleteFailure) = (lands, lost);
        (lands ? Structure.FailAfter : Structure.LostBefore).Add("DELETE assessment 1");
        if (lands) Register.LostAnswer = lost;
        else Register.Refusal = lost;
    }

    /// <summary>A DELETE that answers <paramref name="failure"/> with nothing deleted, or lands as <see cref="LostDeleteLands"/> says.</summary>
    private Task AnswerDelete(Exception? failure, Action land)
    {
        if (failure is not null) return Task.FromException(failure);
        if (LostDeleteLands != false) land();
        return LostDeleteLands is null
            ? Task.CompletedTask
            : Task.FromException(new RestComunicationException("Error deleting", new System.Net.Http.HttpRequestException("timed out")));
    }

    /// <summary>The risks DELETE /Risks/{id} removed, in order: gone from the register afterwards.</summary>
    public List<int> DeletedRisks { get; } = new();

    /// <summary>When set, DELETE /Risks/{id} fails with it (Gate A's 422, a 403, a dropped connection).</summary>
    public Exception? RiskDeleteFailure { get; set; }

    /// <summary>
    /// What delete_risk counts for a risk now — its reviews (the substitute answers <see cref="Reviews"/> for any risk), its
    /// plan and tasks, acceptances, decisions, declared flags, technique links, linked findings and its entity — computed
    /// from the fixtures, as get_risk's total_dependants.
    /// </summary>
    public int DependantCount(int riskId) =>
        Reviews.Count + (MitigationOf(riskId) is null ? 0 : 1) + (RiskTasks.GetValueOrDefault(riskId)?.Count ?? 0)
        + (RiskAcceptances.GetValueOrDefault(riskId)?.Count ?? 0) + (RiskDecisions.GetValueOrDefault(riskId)?.Count ?? 0)
        + FlagsState(riskId).Flags.Append(FlagsState(riskId).NoLegitimateAcceptance).Count(f => f.Declared)
        + (RiskTechniques.GetValueOrDefault(riskId)?.Count ?? 0) + LinkedFindings(riskId).Count
        + (RiskEntities.ContainsKey(riskId) ? 1 : 0);

    /// <summary>GET /Risks/{id}/Vulnerabilities: the fixture findings linked to the risk.</summary>
    public List<Vulnerability> LinkedFindings(int riskId) =>
        new[] { Finding, SecondFinding }.Where(f => f.Risks.Any(r => r.Id == riskId)).ToList();

    /// <summary>The risk's flags_version as get_risk_flags hands it out now.</summary>
    public string FlagsVersion(int riskId = 1) => AgentVersions.RiskFlags(riskId, FlagsState(riskId));

    /// <summary>GET /RiskFlags/Risks/{id} now: a fresh copy each time, Gate A holding when a condition is set or GateAHolds.</summary>
    public Model.RiskFlags.RiskFlagsStateDto FlagsState(int riskId)
    {
        if (!FlagRows.TryGetValue(riskId, out var rows))
            FlagRows[riskId] = rows = Model.RiskFlags.RiskFlagCatalogue.All.Select(d => new Model.RiskFlags.RiskFlagStateDto
            {
                Code = d.Code, Number = d.Number, Name = d.Name, Derivation = d.Derivation, NonDiscretionary = d.NonDiscretionary
            }).ToList();
        var copies = rows.Select(r => new Model.RiskFlags.RiskFlagStateDto
        {
            Code = r.Code, Number = r.Number, Name = r.Name, Derivation = r.Derivation, NonDiscretionary = r.NonDiscretionary,
            IsSet = r.Declared || r.Derived, Declared = r.Declared, DeclaredReason = r.DeclaredReason, DeclaredAt = r.DeclaredAt,
            DeclaredById = r.DeclaredById, Derived = r.Derived, DerivedBasis = r.DerivedBasis, DerivedChangedAt = r.DerivedChangedAt
        }).ToList();
        var conditions = copies.Where(r => r.IsSet && r.NonDiscretionary).Select(r => r.Code).ToList();
        return new Model.RiskFlags.RiskFlagsStateDto
        {
            RiskId = riskId,
            Flags = copies.Where(r => r.Code != RiskFlagCode.NoLegitimateAcceptance).ToList(),
            NoLegitimateAcceptance = copies.Single(r => r.Code == RiskFlagCode.NoLegitimateAcceptance),
            GateA = new Model.RiskFlags.GateAEvaluationDto { Holds = GateAHolds || conditions.Count > 0, Conditions = conditions }
        };
    }

    // ---- M78: incident response plans, their tasks and the incidents they are started for -----------------------------

    /// <summary>Each plan's tasks as GET /IncidentResponsePlans/{id}/Tasks answers them (a fresh copy on every read).</summary>
    public Dictionary<int, List<IncidentResponsePlanTask>> PlanTasks { get; } = new()
    {
        [1] = new() { PlanTask(11, 1, "Isolate the hosts", 1), PlanTask(12, 1, "Restore from backup", 2) },
        [2] = new() { PlanTask(21, 2, "Freeze payments", 1) },
        [3] = new()
    };

    /// <summary>The dependency edges (a task waits on another): plan 1's restore waits on the isolation.</summary>
    public List<Model.IncidentResponsePlan.IrpTaskDependency> Edges { get; } = new()
    {
        new() { Id = 1, TaskId = 12, DependsOnTaskId = 11 }
    };

    /// <summary>Each incident's linked — started — plans (GET /Incidents/{id}/IncidentResponsePlans).</summary>
    public Dictionary<int, List<int>> IncidentPlans { get; } = new();

    /// <summary>What reached the plan routes and the incident's plan link, in order.</summary>
    public List<IncidentResponsePlan> CreatedPlans { get; } = new();
    public List<IncidentResponsePlan> SavedPlans { get; } = new();
    public List<IncidentResponsePlanTask> CreatedTasks { get; } = new();
    public List<IncidentResponsePlanTask> SavedTasks { get; } = new();
    public List<string> DependencyWrites { get; } = new();
    public List<(int Incident, List<int> Plans)> PlanStarts { get; } = new();

    // ---- M98 (T629–T631, S80): what goes with a deleted incident, plan or task, and what the deletes removed ---------

    /// <summary>GET /Incidents/{id}/Attachments, GET /IncidentResponsePlans/{id}/Attachments and …/Tasks/{taskId}/Attachments
    /// counts (none unless a test sets one).</summary>
    public Dictionary<int, int> IncidentAttachments { get; } = new();
    public Dictionary<int, int> PlanAttachments { get; } = new();
    public Dictionary<int, int> TaskAttachments { get; } = new();

    /// <summary>Each plan's executions (GET /IncidentResponsePlans/{id}/Executions): none unless a test adds one.</summary>
    public Dictionary<int, List<IncidentResponsePlanExecution>> PlanExecutions { get; } = new();

    /// <summary>What DELETE /Incidents/{id}, /IncidentResponsePlans/{id} and /{id}/Tasks/{taskId} removed, in order.</summary>
    public List<int> DeletedIncidents { get; } = new();
    public List<int> DeletedPlans { get; } = new();
    public List<(int Plan, int Task)> DeletedPlanTasks { get; } = new();

    /// <summary>When set, the matching DELETE fails with it (a 403, a 500 from a restricting key, a dropped connection).</summary>
    public Exception? IncidentDeleteFailure { get; set; }
    public Exception? PlanDeleteFailure { get; set; }

    /// <summary>delete_response_plan's count for a plan now: its tasks and its executions, as get_response_plan answers it.</summary>
    public int PlanDependantCount(int planId) =>
        (PlanTasks.GetValueOrDefault(planId)?.Count ?? 0) + (PlanExecutions.GetValueOrDefault(planId)?.Count ?? 0);

    /// <summary>delete_response_plan_task's count for a task now: the dependency edges it is on, either end.</summary>
    public int TaskDependantCount(int taskId) => Edges.Count(e => e.TaskId == taskId || e.DependsOnTaskId == taskId);

    // ---- M100 (T637–T639): an assessment created, an assessment or a run deleted -------------------------------------

    /// <summary>What DELETE /Assessments/{id}/runs/{runId} removed, in order (the assessment deletions are Structure.Writes).</summary>
    public List<(int Assessment, int Run)> DeletedRuns { get; } = new();

    /// <summary>T658: the runs a landed DELETE took off the assessment's list; a test that needs one again clears it.</summary>
    public HashSet<int> GoneRuns { get; } = new();

    /// <summary>When set, the run DELETE fails with it (a 403, a 404 for a run another assessment holds, a dropped connection).</summary>
    public Exception? RunDeleteFailure { get; set; }

    /// <summary>delete_assessment's count for assessment 1 now: its questions, their options and its runs.</summary>
    public int AssessmentDependantCount() =>
        Structure.QuestionsOf(1).Count() + Structure.QuestionsOf(1).Sum(q => q.AssessmentAnswers.Count) + 1 + CreatedRuns.Count;

    /// <summary>delete_assessment_run's count for run 1 now: its answer rows, legacy rows, evidence files and risk links.</summary>
    public int RunDependantCount() =>
        DraftAnswers.Count(a => a.AssessmentRunId == 1) + RunAnswers.Count + RunEvidence.Count + RiskLinks.Count(l => l.Run == 1);

    /// <summary>Tasks a dependency on which the server refuses (its cycle rule), or fails to save.</summary>
    public HashSet<int> CycleOnTheServer { get; } = new();
    public HashSet<int> FailingDependencyAdds { get; } = new();

    public static IncidentResponsePlanTask PlanTask(int id, int planId, string name, int order) => new()
    {
        Id = id, PlanId = planId, Name = name, Description = name + ", step by step", ExecutionOrder = order, Priority = 1,
        TaskType = "mitigation", AssignedToId = 3, EstimatedDuration = TimeSpan.FromMinutes(60), SuccessCriteria = "Done",
        FailureCriteria = "Not done in time", CompletionCriteria = "Checked by the lead", Status = 28, IsOptional = false,
        IsParallel = false, IsSequential = true, LastUpdate = new DateTime(2026, 6, 1)
    };

    public static IncidentResponsePlan CopyPlan(IncidentResponsePlan p) => new()
    {
        Id = p.Id, Name = p.Name, Description = p.Description, Notes = p.Notes, Status = p.Status, CreationDate = p.CreationDate,
        CreatedById = p.CreatedById, LastUpdate = p.LastUpdate, UpdatedById = p.UpdatedById, HasBeenApproved = p.HasBeenApproved,
        HasBeenTested = p.HasBeenTested, HasBeenUpdated = p.HasBeenUpdated, HasBeenExercised = p.HasBeenExercised,
        HasBeenReviewed = p.HasBeenReviewed, ApprovalDate = p.ApprovalDate, ApprovedById = p.ApprovedById,
        // T634: the people a plan names, which a person's deletion reads.
        LastTestedById = p.LastTestedById, LastExercisedById = p.LastExercisedById, LastReviewedById = p.LastReviewedById
    };

    public static IncidentResponsePlanTask CopyTask(IncidentResponsePlanTask t) => new()
    {
        Id = t.Id, PlanId = t.PlanId, Name = t.Name, Description = t.Description, Notes = t.Notes, Status = t.Status,
        ExecutionOrder = t.ExecutionOrder, Priority = t.Priority, TaskType = t.TaskType, IsOptional = t.IsOptional,
        IsParallel = t.IsParallel, IsSequential = t.IsSequential, EstimatedDuration = t.EstimatedDuration,
        AssignedToId = t.AssignedToId, SuccessCriteria = t.SuccessCriteria, FailureCriteria = t.FailureCriteria,
        CompletionCriteria = t.CompletionCriteria, VerificationCriteria = t.VerificationCriteria,
        ConditionToProceed = t.ConditionToProceed, ConditionToSkip = t.ConditionToSkip, CreationDate = t.CreationDate,
        CreatedById = t.CreatedById, LastUpdate = t.LastUpdate, UpdatedById = t.UpdatedById, HasBeenTested = t.HasBeenTested,
        LastTestedById = t.LastTestedById
    };

    public IncidentResponsePlan PlanOf(int id) => PlansList.Single(p => p.Id == id);

    private static List<FileListing> Listing(Dictionary<int, int> counts, int id) =>
        Enumerable.Range(1, counts.GetValueOrDefault(id)).Select(i => new FileListing { Name = "file-" + i }).ToList();

    public IncidentResponsePlanTask TaskOf(int id) => PlanTasks.Values.SelectMany(t => t).Single(t => t.Id == id);

    /// <summary>A task's version as list_response_plan_tasks hands it out now.</summary>
    public string TaskVersion(int id) => AgentVersions.ResponsePlanTask(TaskOf(id),
        Edges.Where(e => e.TaskId == id).Select(e => e.DependsOnTaskId));

    public IRisksService Risks { get; } = Substitute.For<IRisksService>();
    public IVulnerabilitiesService Findings { get; } = Substitute.For<IVulnerabilitiesService>();
    public ITeamsService TeamsService { get; } = Substitute.For<ITeamsService>();
    public IIncidentsService Incidents { get; } = Substitute.For<IIncidentsService>();
    public IAssessmentsService Assessments { get; } = Substitute.For<IAssessmentsService>();
    public IEntitiesService Entities { get; } = Substitute.For<IEntitiesService>();
    public IHostsService Hosts { get; } = Substitute.For<IHostsService>();
    public IMitigationService Mitigations { get; } = Substitute.For<IMitigationService>();
    public IIncidentResponsePlansService Plans { get; } = Substitute.For<IIncidentResponsePlansService>();
    public IUsersService Users { get; } = Substitute.For<IUsersService>();
    public IRiskFlagsService RiskFlags { get; } = Substitute.For<IRiskFlagsService>();

    // ---- M79 (T506–T508): the entity structure tools -----------------------------------------------------------------

    /// <summary>An organization unit the new processes and applications go under.</summary>
    public Entity Finance { get; } = new()
    {
        Id = 4, DefinitionName = "organizationUnit", Status = "active", Updated = new DateTime(2026, 5, 2),
        EntitiesProperties = new List<EntitiesProperty> { new() { Id = 40, Type = "name", Name = "name-4", Value = "Finance" } }
    };

    /// <summary>
    /// T521: a business process under Finance, the one type that carries documents. T559: with the required properties the
    /// screen saves, so the server would accept its PUT, and one application link — to Payroll (1).
    /// </summary>
    public Entity Process { get; } = new()
    {
        Id = 5, DefinitionName = "businessProcess", Status = "active", Parent = 4, Updated = new DateTime(2026, 5, 4),
        EntitiesProperties = new List<EntitiesProperty>
        {
            new() { Id = 50, Type = "name", Name = "name-5", Value = "Month-end close" },
            new() { Id = 51, Type = "description", Name = "description-5", Value = "" },
            new() { Id = 52, Type = "objective", Name = "objective-5", Value = "" },
            new() { Id = 53, Type = "isActive", Name = "isActive-5", Value = "True" },
            new() { Id = 54, Type = "organizationUnit", Name = "organizationUnit-5", Value = "4" },
            new() { Id = 55, Type = "applications", Name = "applications-5-1", Value = "1" }
        }
    };

    // ---- T521: the documents of a process ----------------------------------------------------------------------------

    public IAgentEntityDocumentStore Documents { get; } = Substitute.For<IAgentEntityDocumentStore>();

    /// <summary>The intake folder the tool reads; the shared one unless a test gives it its own.</summary>
    public AgentIntakeFolder Intake { get; set; } = AgentTestIntake.Shared;

    /// <summary>T522 review: the PDF check the tool runs, when a test replaces it.</summary>
    public Func<byte[], System.Threading.CancellationToken, AgentPdfReport>? InspectPdf { get; set; }

    /// <summary>What GET /Entities/{id}/Documents lists, with each document's content (GET /Files/{name}).</summary>
    public List<EntityDocument> AttachedDocuments { get; } = new();
    public Dictionary<string, byte[]> DocumentContents { get; } = new(StringComparer.Ordinal);

    /// <summary>M108 (T660): the documents the store's delete took away, in order (entity, document id).</summary>
    public List<(int Entity, int Document)> DeletedDocuments { get; } = new();

    /// <summary>M108 (T660): when set, the document's DELETE fails with it.</summary>
    public Exception? DocumentDeleteFailure { get; set; }

    /// <summary>M108 (T660): a document already attached to a process, with its content on the server.</summary>
    public EntityDocument AddDocument(int id, int entityId = 5, string name = "Close manual.pdf")
    {
        var document = new EntityDocument
        {
            Id = id, Name = name, UniqueName = "doc-unique-" + id, Size = 1536, EntityId = entityId, Type = "19",
            Timestamp = new DateTime(2026, 12, 14, 8, 15, 0)
        };
        AttachedDocuments.Add(document);
        DocumentContents[document.UniqueName] = "%PDF-secret-content"u8.ToArray();
        return document;
    }

    /// <summary>Every upload: the entity, the name and the exact bytes sent.</summary>
    public List<(int Entity, string Name, byte[] Content)> Uploads { get; } = new();

    /// <summary>The upload times out — after the document landed (true) or before (false); null answers normally.</summary>
    public bool? UploadTimesOutAfterLanding { get; set; }

    /// <summary>The entity map GET /Entities answers: every entity above, plus what a test adds or a tool creates.</summary>
    public List<Entity> EntityMap { get; } = new();

    /// <summary>A subset of the real EntitiesConfiguration.yaml: the types, their allowed children and required properties.</summary>
    public EntitiesConfiguration Configuration { get; } = new()
    {
        Version = "1.0",
        Definitions = new Dictionary<string, EntityDefinition>
        {
            ["organizationUnit"] = new()
            {
                // T575: a person's record goes under a unit, as in configuration 2.10.
                AllowedChildren = new List<string> { "businessProcess", "application", "person" },
                Properties = new Dictionary<string, EntityType>
                {
                    ["name"] = Text(false),
                    // T573: the unit's responsible people, multi-valued and nullable as in configuration 2.10.
                    ["responsible"] = new() { Type = "Definition(person)", Multiple = true, Nullable = true, DefaultValue = "", MaxSize = 250 }
                }
            },
            ["businessProcess"] = new()
            {
                IsRoot = true, AllowedChildren = new List<string> { "activity" },
                Properties = new Dictionary<string, EntityType>
                {
                    ["name"] = Text(false), ["description"] = Text(false), ["objective"] = Text(false),
                    ["isActive"] = new() { Type = "Boolean", Nullable = false, DefaultValue = "True", MaxSize = -1 },
                    ["organizationUnit"] = new() { Type = "Definition(organizationUnit)", Nullable = false, DefaultValue = "", MaxSize = -1 },
                    ["criticality"] = new() { Type = "Integer", Nullable = true, DefaultValue = "", MaxSize = -1 },
                    // T559: the process's application links, multi-valued as in the real configuration.
                    ["applications"] = new()
                    {
                        Type = "Definition(application)", Multiple = true, Nullable = true, DefaultValue = "", MaxSize = 250
                    }
                }
            },
            ["activity"] = new()
            {
                Properties = new Dictionary<string, EntityType>
                {
                    ["name"] = Text(false), ["description"] = Text(true),
                    ["isActive"] = new() { Type = "Boolean", Nullable = false, DefaultValue = "True", MaxSize = -1 }
                }
            },
            ["application"] = new()
            {
                AllowedChildren = new List<string> { "applicationModule" },
                Properties = new Dictionary<string, EntityType>
                {
                    ["name"] = Text(false), ["description"] = Text(true), ["technology"] = Text(true),
                    ["criticality"] = new() { Type = "Integer", Nullable = true, DefaultValue = "", MaxSize = -1 }
                }
            },
            ["applicationModule"] = new()
            {
                Properties = new Dictionary<string, EntityType>
                {
                    ["name"] = Text(false), ["technology"] = Text(true),
                    ["parentApplication"] = new() { Type = "Definition(application)", Nullable = true, DefaultValue = "Parent", MaxSize = 250 }
                }
            },
            // T633: the contact fields of configuration 2.10, nullable.
            ["person"] = new()
            {
                IsRoot = true,
                Properties = new Dictionary<string, EntityType> { ["name"] = Text(false), ["email"] = Text(true), ["phoneNumber"] = Text(true) }
            }
        }
    };

    private static EntityType Text(bool nullable) => new() { Type = "String", Nullable = nullable, DefaultValue = "", MaxSize = 250 };

    /// <summary>Every POST /Entities body and DELETE /Entities/{id} id, in order.</summary>
    public List<EntityDto> CreatedEntities { get; } = new();
    public List<int> DeletedEntities { get; } = new();

    /// <summary>Entity names whose creation the server refuses (500), and entity ids whose deletion it refuses.</summary>
    public HashSet<string> FailingCreations { get; } = new(StringComparer.Ordinal);
    public HashSet<int> FailingEntityDeletes { get; } = new();

    /// <summary>M79 review: creations and deletions that time out — a raw TaskCanceledException, as HttpClient throws it.</summary>
    public HashSet<string> TimingOutCreations { get; } = new(StringComparer.Ordinal);
    public HashSet<int> TimingOutEntityDeletes { get; } = new();
    private int _nextEntity = 100;

    // ---- M87 (T551–T553): the structure of assessment 1 -------------------------------------------------------------

    /// <summary>
    /// Assessment 1's structure behind the awaited structure calls: question 10 (a choice: Sim, Não) shows question 11
    /// when Sim; page 2 holds a number question (12) and an entity question (13) filtered under the Finance unit. Three
    /// runs; question 12 has two answers with a file and a risk link; option 101 (Não) was chosen once.
    /// </summary>
    public AgentStructureFake Structure { get; private set; } = null!;

    /// <summary>M102 (S80): the risk-level registers — correlations, indicators, reassessment events, archives, backtests.</summary>
    public AgentRegisterFake Register { get; private set; } = null!;

    private void SeedStructure()
    {
        Structure = new AgentStructureFake(Assessments, WriteScopes);
        Structure.Assessments[1] = new Assessment { Id = 1, Name = "Pentest - external", EntityId = 1, Created = new DateTime(2026, 1, 5) };
        Structure.Questions.AddRange(new[]
        {
            AgentStructureFake.Question(10, 1, 1, 0, "Was a pentest done?", AssessmentAnswerType.MultipleChoice, null,
                AgentStructureFake.Option(100, "Sim", 0, "", 0), AgentStructureFake.Option(101, "Não", 7, "No pentest done", 1)),
            AgentStructureFake.Question(11, 1, 1, 1, "Which scope was tested?", AssessmentAnswerType.Text,
                AgentStructureFake.Rule(10, "equals", "Sim")),
            AgentStructureFake.Question(12, 1, 2, 0, "How many hosts were tested?", AssessmentAnswerType.Number),
            AgentStructureFake.Question(13, 1, 2, 1, "Which systems were tested?", AssessmentAnswerType.Entity)
        });
        Structure.QuestionOf(12).MaxValue = 1000;
        Structure.QuestionOf(12).MinValue = 0;
        Structure.QuestionOf(13).EntityFilterJson = "{\"rootEntityId\":4,\"types\":[\"application\"]}";
        Structure.Runs[1] = new Model.Assessments.AssessmentRunTotals { Total = 3, Open = 1, Submitted = 2 };
        Structure.QuestionUsage[12] = new Model.Assessments.AssessmentQuestionUsage
        {
            QuestionId = 12, Answers = 2, Runs = 2, SubmittedRuns = 1, EvidenceFiles = 1, RiskLinks = 1
        };
        Structure.OptionUsage[101] = new Model.Assessments.AssessmentOptionUsage { OptionId = 101, Chosen = 1, Runs = 1, SubmittedRuns = 1 };
    }

    /// <summary>
    /// T573: the Finance unit (4) and Ana (3) at their current versions; with <paramref name="responsibleNow"/> Finance first
    /// holds Ana as responsible (row 41), as the Entities screen saves a multi-select value.
    /// </summary>
    public JsonObject ResponsibleArguments(bool responsibleNow, params int[] people)
    {
        if (responsibleNow && Finance.EntitiesProperties.All(p => p.Type != "responsible"))
            Finance.EntitiesProperties.Add(new EntitiesProperty { Id = 41, Type = "responsible", Name = "responsible-4-3", Value = "3" });
        return new JsonObject
        {
            ["entity_id"] = 4, ["version"] = AgentVersions.Entity(Finance),
            ["person_ids"] = new JsonArray((people.Length == 0 ? new[] { 3 } : people).Select(p => (JsonNode?)p).ToArray())
        };
    }

    /// <summary>A fresh entity of the map at <paramref name="id"/>'s current state, as the server would answer it.</summary>
    public Entity EntityOf(int id) => EntityMap.Single(e => e.Id == id);

    public Entity AddEntity(int id, string definition, string name, int? parent)
    {
        var entity = new Entity
        {
            Id = id, DefinitionName = definition, Status = "active", Parent = parent, Updated = new DateTime(2026, 5, 3),
            EntitiesProperties = new List<EntitiesProperty> { new() { Id = id * 10, Type = "name", Name = "name-" + id, Value = name } }
        };
        EntityMap.Add(entity);
        return entity;
    }

    public AgentEditFixtures()
    {
        SeedStructure();
        Register = new AgentRegisterFake(id => new[] { Risk, OpenRisk, ClosedRisk }.Concat(CreatedRisks).Single(r => r.Id == id),
            RiskVersion, WriteScopes);
        Risks.GetAllRisksAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<Risk> { Risk, OpenRisk, ClosedRisk }
            .Concat(CreatedRisks).Where(r => !DeletedRisks.Contains(r.Id)).ToList()));
        Risks.GetRiskCloseReasons().Returns(_ => CloseReasons.ToList());
        Risks.GetProbabilitiesAsync().Returns(_ => Task.FromResult<List<Likelihood>?>(Likelihoods.ToList()));
        Risks.GetImpactsAsync().Returns(_ => Task.FromResult<List<Impact>?>(Impacts.ToList()));
        Risks.GetRiskScore(Arg.Any<int>(), Arg.Any<int>()).Returns(c => c.ArgAt<int>(0) * c.ArgAt<int>(1) * 1.0f);
        Risks.GetRiskMgmtReviews(Arg.Any<int>()).Returns(_ => Reviews.ToList());
        Risks.When(r => r.CloseRisk(Arg.Any<Closure>())).Do(c => Closures.Add(c.Arg<Closure>()));
        Mitigations.GetByRiskIdAsync(Arg.Any<int>()).Returns(c => Task.FromResult(MitigationOf(c.Arg<int>())));
        // The strict read close_risk decides on: null only for "the risk has no mitigation" (404); a failed read throws.
        Mitigations.GetByRiskIdOrThrowAsync(Arg.Any<int>()).Returns(c => MitigationReadFailure is { } failure
            ? Task.FromException<Mitigation?>(failure)
            : Task.FromResult(MitigationOf(c.Arg<int>())));
        // M77: the lists, and the two mitigation writes as MitigationsService does them (Create also moves the risk to
        // Mitigation Planned and links the mitigation; Save copies the whole record).
        Mitigations.GetStrategiesAsync().Returns(_ => Task.FromResult<List<PlanningStrategy>?>(Strategies.ToList()));
        Mitigations.GetEffortsAsync().Returns(_ => Task.FromResult<List<MitigationEffort>?>(Efforts.ToList()));
        Mitigations.GetCostsAsync().Returns(_ => Task.FromResult<List<MitigationCost>?>(Costs.ToList()));
        Mitigations.Create(Arg.Any<MitigationDto>()).Returns(c =>
        {
            var sent = c.Arg<MitigationDto>();
            WriteScopes.Add((nameof(IMitigationService.Create), ClientServices.Http.AgentCallContext.Current));
            CreatedMitigations.Add(sent);
            var created = new Mitigation
            {
                Id = 50 + CreatedMitigations.Count, RiskId = sent.RiskId, SubmissionDate = sent.SubmissionDate,
                LastUpdate = sent.LastUpdate, PlanningStrategy = sent.PlanningStrategy, MitigationEffort = sent.MitigationEffort,
                MitigationCost = sent.MitigationCost, MitigationOwner = sent.MitigationOwner, SubmittedBy = sent.SubmittedBy,
                CurrentSolution = sent.CurrentSolution ?? "", SecurityRequirements = sent.SecurityRequirements ?? "",
                SecurityRecommendations = sent.SecurityRecommendations ?? "", PlanningDate = sent.PlanningDate,
                MitigationPercent = sent.MitigationPercent
            };
            var risk = new[] { Risk, OpenRisk, ClosedRisk }.Single(r => r.Id == sent.RiskId);
            if (risk.Id == 1) Mitigation = created;
            (risk.MitigationId, risk.Status) = (created.Id, "Mitigation Planned");
            return created;
        });
        Mitigations.When(m => m.Save(Arg.Any<MitigationDto>())).Do(c =>
        {
            var sent = c.Arg<MitigationDto>();
            WriteScopes.Add((nameof(IMitigationService.Save), ClientServices.Http.AgentCallContext.Current));
            SavedMitigations.Add(sent);
            var target = MitigationOf(sent.RiskId)!;
            (target.PlanningStrategy, target.MitigationEffort, target.MitigationCost, target.MitigationOwner) =
                (sent.PlanningStrategy, sent.MitigationEffort, sent.MitigationCost, sent.MitigationOwner);
            (target.CurrentSolution, target.SecurityRequirements, target.SecurityRecommendations) =
                (sent.CurrentSolution!, sent.SecurityRequirements!, sent.SecurityRecommendations!);
            (target.PlanningDate, target.MitigationPercent, target.LastUpdate, target.SubmittedBy) =
                (sent.PlanningDate, sent.MitigationPercent, sent.LastUpdate, sent.SubmittedBy);
        });
        Users.GetAllAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Assignees.ToList()));
        RiskFlags.GetRiskFlagsAsync(Arg.Any<int>()).Returns(c => Task.FromResult(FlagsState(c.Arg<int>())));
        // M77: PUT /RiskFlags/Risks/{id}/Flags/{code} as RiskFlagsService.DeclareAsync answers it — the new state; a Gate A
        // onset also marks the risk for review (DetectOnset).
        RiskFlags.DeclareAsync(Arg.Any<int>(), Arg.Any<RiskFlagCode>(), Arg.Any<string>()).Returns(c =>
        {
            var (riskId, code, reason) = (c.ArgAt<int>(0), c.ArgAt<RiskFlagCode>(1), c.ArgAt<string>(2));
            WriteScopes.Add((nameof(IRiskFlagsService.DeclareAsync), ClientServices.Http.AgentCallContext.Current));
            Declarations.Add((riskId, code, reason));
            var before = FlagsState(riskId).GateA.Holds;
            var row = FlagRows[riskId].Single(r => r.Code == code);
            (row.Declared, row.DeclaredReason, row.DeclaredAt, row.DeclaredById) = (true, reason, new DateTime(2026, 12, 11), AgentRig.UserId);
            if (!before && row.NonDiscretionary && riskId == 1) Risk.ReviewRequested = true;
            return Task.FromResult(FlagsState(riskId));
        });
        // M108: DELETE /RiskFlags/Risks/{id}/Flags/{code} as RiskFlagsService.WithdrawAsync answers it: the declaration goes, the
        // reason takes the note's place, a derived half stays.
        RiskFlags.WithdrawAsync(Arg.Any<int>(), Arg.Any<RiskFlagCode>(), Arg.Any<string>()).Returns(c =>
        {
            var (riskId, code, reason) = (c.ArgAt<int>(0), c.ArgAt<RiskFlagCode>(1), c.ArgAt<string>(2));
            WriteScopes.Add((nameof(IRiskFlagsService.WithdrawAsync), ClientServices.Http.AgentCallContext.Current));
            if (WithdrawalFailure is null || WithdrawalLands)
            {
                Withdrawals.Add((riskId, code, reason));
                var row = FlagRows[riskId].Single(r => r.Code == code);
                (row.Declared, row.DeclaredReason) = (false, reason);
            }
            return WithdrawalFailure is { } failure
                ? Task.FromException<Model.RiskFlags.RiskFlagsStateDto>(failure)
                : Task.FromResult(FlagsState(riskId));
        });
        // M77: POST /Risks/{id}/RequestReview as RisksService.RequestReviewAsync does it (the first reason is kept).
        Governance.RequestReviewAsync(Arg.Any<int>(), Arg.Any<string>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IRiskGovernanceService.RequestReviewAsync), ClientServices.Http.AgentCallContext.Current));
            ReviewRequests.Add((c.ArgAt<int>(0), c.ArgAt<string>(1)));
            var risk = new[] { Risk, OpenRisk, ClosedRisk }.Single(r => r.Id == c.ArgAt<int>(0));
            if (!risk.ReviewRequested) (risk.ReviewRequested, risk.ReviewRequestedReason) = (true, c.ArgAt<string>(1));
            return Task.CompletedTask;
        });
        // M97 (T627, T628): what goes with a risk, read as the screens read it (fresh copies), and the two writes.
        Governance.GetTasksByRiskAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            (RiskTasks.GetValueOrDefault(c.Arg<int>()) ?? new List<MitigationTask>()).Select(CopyTask).ToList()));
        Governance.GetAcceptancesAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            (RiskAcceptances.GetValueOrDefault(c.Arg<int>()) ?? new List<RiskAcceptance>()).ToList()));
        RiskFlags.GetDecisionsAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            (RiskDecisions.GetValueOrDefault(c.Arg<int>()) ?? new List<Model.RiskFlags.RiskDecisionDto>()).ToList()));
        Risks.GetVulnerabilitiesAsync(Arg.Any<int>()).Returns(c => Task.FromResult(LinkedFindings(c.Arg<int>())));
        Risks.DeleteRiskAsync(Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IRisksService.DeleteRiskAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(RiskDeleteFailure, () => DeletedRisks.Add(c.Arg<int>()));
        });
        // PUT /MitigationTasks/{id} as MitigationTasksService.UpdateAsync applies it: null criterion and evidence keep theirs.
        Governance.UpdateTaskAsync(Arg.Any<Model.Governance.MitigationTaskRequest>()).Returns(c =>
        {
            var sent = c.Arg<Model.Governance.MitigationTaskRequest>();
            WriteScopes.Add((nameof(IRiskGovernanceService.UpdateTaskAsync), ClientServices.Http.AgentCallContext.Current));
            TaskUpdates.Add(sent);
            var task = RiskTaskOf(sent.Id);
            if (!string.IsNullOrWhiteSpace(sent.Title)) task.Title = sent.Title;
            (task.Description, task.OwnerId, task.DueDate) = (sent.Description, sent.OwnerId, sent.DueDate);
            if (sent.AcceptanceCriterion is not null) task.AcceptanceCriterion = sent.AcceptanceCriterion;
            if (sent.CompletionEvidence is not null) task.CompletionEvidence = sent.CompletionEvidence;
            if (sent.Status is { } status && status != task.Status)
                (task.Status, task.CompletedAt) = (status, status == MitigationTaskStatus.Completed ? new DateTime(2026, 12, 22) : null);
            task.UpdatedAt = new DateTime(2026, 12, 22, 10, 0, 0);
            return Task.FromResult(CopyTask(task));
        });
        Plans.GetByIdAsync(Arg.Any<int>(), Arg.Any<bool>()).Returns(c =>
        {
            var id = c.ArgAt<int>(0);
            if (id == 8) throw new System.Net.Http.HttpRequestException("Forbidden", null, System.Net.HttpStatusCode.Forbidden);
            // M78: a copy, as the REST client deserializes one on every read.
            return Task.FromResult(CopyPlan(PlansList.FirstOrDefault(p => p.Id == id)
                                   ?? throw new System.Net.Http.HttpRequestException("Not found", null, System.Net.HttpStatusCode.NotFound)));
        });
        // M78: the plan, task and dependency routes and the incident's plan link, as the server answers them.
        Plans.GetAllApprovedAsync().Returns(_ =>
            Task.FromResult(PlansList.Where(p => p.HasBeenApproved == true).Select(CopyPlan).ToList()));
        Plans.GetTasksByPlanIdAsync(Arg.Any<int>()).Returns(c =>
            Task.FromResult((PlanTasks.GetValueOrDefault(c.Arg<int>()) ?? new List<IncidentResponsePlanTask>()).Select(CopyTask).ToList()));
        Plans.GetDependenciesAsync(Arg.Any<int>()).Returns(c =>
        {
            var ids = (PlanTasks.GetValueOrDefault(c.Arg<int>()) ?? new List<IncidentResponsePlanTask>()).Select(t => t.Id).ToHashSet();
            return Task.FromResult(Edges.Where(e => ids.Contains(e.TaskId)).Select(e => new Model.IncidentResponsePlan.IrpTaskDependency
            {
                Id = e.Id, TaskId = e.TaskId, DependsOnTaskId = e.DependsOnTaskId
            }).ToList());
        });
        Plans.CreateAsync(Arg.Any<IncidentResponsePlan>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IIncidentResponsePlansService.CreateAsync), ClientServices.Http.AgentCallContext.Current));
            CreatedPlans.Add(CopyPlan(c.Arg<IncidentResponsePlan>()));
            var created = CopyPlan(c.Arg<IncidentResponsePlan>());
            (created.Id, created.Status) = (100 + CreatedPlans.Count, 28); // IncidentResponsePlansService: awaiting approval
            PlansList.Add(created);
            PlanTasks[created.Id] = new List<IncidentResponsePlanTask>();
            return Task.FromResult(CopyPlan(created));
        });
        Plans.UpdateAsync(Arg.Any<IncidentResponsePlan>()).Returns(c =>
        {
            var sent = c.Arg<IncidentResponsePlan>();
            WriteScopes.Add((nameof(IIncidentResponsePlansService.UpdateAsync), ClientServices.Http.AgentCallContext.Current));
            SavedPlans.Add(CopyPlan(sent));
            var stored = PlanOf(sent.Id);
            // IncidentResponsePlansService.UpdateAsync: the body adapted onto the row, then stamped as updated by the caller.
            (stored.Name, stored.Description, stored.Notes, stored.Status, stored.HasBeenApproved) =
                (sent.Name, sent.Description, sent.Notes, sent.Status, sent.HasBeenApproved);
            (stored.HasBeenUpdated, stored.UpdatedById, stored.LastUpdate) = (true, AgentRig.UserId, new DateTime(2026, 12, 11));
            return Task.FromResult(CopyPlan(stored));
        });
        Plans.CreateTaskAsync(Arg.Any<IncidentResponsePlanTask>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IIncidentResponsePlansService.CreateTaskAsync), ClientServices.Http.AgentCallContext.Current));
            CreatedTasks.Add(CopyTask(c.Arg<IncidentResponsePlanTask>()));
            var created = CopyTask(c.Arg<IncidentResponsePlanTask>());
            (created.Id, created.Status) = (100 + CreatedTasks.Count, 28);
            PlanTasks[created.PlanId].Add(created);
            return Task.FromResult(CopyTask(created));
        });
        Plans.UpdateTaskAsync(Arg.Any<IncidentResponsePlanTask>()).Returns(c =>
        {
            var sent = CopyTask(c.Arg<IncidentResponsePlanTask>());
            WriteScopes.Add((nameof(IIncidentResponsePlansService.UpdateTaskAsync), ClientServices.Http.AgentCallContext.Current));
            SavedTasks.Add(sent);
            var list = PlanTasks[sent.PlanId];
            sent.LastUpdate = new DateTime(2026, 12, 11);
            list[list.FindIndex(t => t.Id == sent.Id)] = sent;
            return Task.FromResult(CopyTask(sent));
        });
        Plans.AddDependencyAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (taskId, dependsOn) = (c.ArgAt<int>(1), c.ArgAt<int>(2));
            WriteScopes.Add((nameof(IIncidentResponsePlansService.AddDependencyAsync), ClientServices.Http.AgentCallContext.Current));
            DependencyWrites.Add($"ADD {taskId}->{dependsOn}");
            if (CycleOnTheServer.Contains(dependsOn))
                throw new RuleBrokenException("'Restore' cannot wait on 'Isolate': server text vault:v1:9:c2VjcmV0", "DependsOnTaskId");
            if (FailingDependencyAdds.Contains(dependsOn)) throw new RestComunicationException("Error adding the dependency");
            var edge = new Model.IncidentResponsePlan.IrpTaskDependency { Id = 100 + Edges.Count, TaskId = taskId, DependsOnTaskId = dependsOn };
            Edges.Add(edge);
            return Task.FromResult(edge);
        });
        Plans.RemoveDependencyAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (taskId, dependsOn) = (c.ArgAt<int>(1), c.ArgAt<int>(2));
            WriteScopes.Add((nameof(IIncidentResponsePlansService.RemoveDependencyAsync), ClientServices.Http.AgentCallContext.Current));
            DependencyWrites.Add($"REMOVE {taskId}->{dependsOn}");
            Edges.RemoveAll(e => e.TaskId == taskId && e.DependsOnTaskId == dependsOn);
            return Task.CompletedTask;
        });
        // M98 (T629–T631): the attachments and executions the deletions read, and the three deletes.
        Incidents.GetAttachmentsAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Listing(IncidentAttachments, c.Arg<int>())));
        Plans.GetAttachmentsAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Listing(PlanAttachments, c.Arg<int>())));
        Plans.GetTaskAttachmentsAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns(c => Task.FromResult(Listing(TaskAttachments, c.ArgAt<int>(1))));
        Plans.GetExecutionsByPlanIdAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            (PlanExecutions.GetValueOrDefault(c.Arg<int>()) ?? new List<IncidentResponsePlanExecution>())
            .Select(e => new IncidentResponsePlanExecution { Id = e.Id, PlanId = e.PlanId, Status = e.Status, ExecutedById = e.ExecutedById })
            .ToList()));
        // T634: every plan, as the Risks screen's plan list reads them (copies, as the REST client deserializes them).
        Plans.GetAllAsync().Returns(_ => Task.FromResult(PlansList.Select(CopyPlan).ToList()));
        Incidents.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IIncidentsService.DeleteAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(IncidentDeleteFailure, () => DeletedIncidents.Add(c.Arg<int>()));
        });
        Plans.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IIncidentResponsePlansService.DeleteAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(PlanDeleteFailure, () =>
            {
                DeletedPlans.Add(c.Arg<int>());
                PlansList.RemoveAll(p => p.Id == c.Arg<int>());
            });
        });
        Plans.DeleteTaskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IIncidentResponsePlansService.DeleteTaskAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(null, () =>
            {
                DeletedPlanTasks.Add((c.ArgAt<int>(0), c.ArgAt<int>(1)));
                foreach (var tasks in PlanTasks.Values) tasks.RemoveAll(t => t.Id == c.ArgAt<int>(1));
                Edges.RemoveAll(e => e.TaskId == c.ArgAt<int>(1) || e.DependsOnTaskId == c.ArgAt<int>(1));
            });
        });
        // T639: DELETE /Assessments/{id}/runs/{runId} as the awaited client meets it (a 404 for a run of another assessment).
        Assessments.DeleteRunAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IAssessmentsService.DeleteRunAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(RunDeleteFailure, () =>
            {
                DeletedRuns.Add((c.ArgAt<int>(0), c.ArgAt<int>(1)));
                GoneRuns.Add(c.ArgAt<int>(1));
            });
        });
        Incidents.GetIncidentResponsPlanIdsByIdAsync(Arg.Any<int>()).Returns(c =>
            Task.FromResult((IncidentPlans.GetValueOrDefault(c.Arg<int>()) ?? new List<int>()).ToList()));
        Incidents.AssociateIncidentResponsPlanIdsByIdAsync(Arg.Any<int>(), Arg.Any<List<int>>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IIncidentsService.AssociateIncidentResponsPlanIdsByIdAsync), ClientServices.Http.AgentCallContext.Current));
            PlanStarts.Add((c.ArgAt<int>(0), c.ArgAt<List<int>>(1).ToList()));
            IncidentPlans[c.ArgAt<int>(0)] = c.ArgAt<List<int>>(1).ToList();
            return Task.CompletedTask;
        });
        Risks.RiskSubjectExists("Taken subject").Returns(true);
        Risks.GetRiskCategoriesAsync().Returns(_ => Task.FromResult(new List<Category>
        {
            new() { Value = 1, Name = "Access" }, new() { Value = 2, Name = "Monitoring" }
        }));
        Risks.GetRiskSourcesAsync().Returns(_ => Task.FromResult<List<Source>?>(new List<Source>
        {
            new() { Value = 1, Name = "People" }, new() { Value = 2, Name = "Process" }
        }));
        Risks.GetRiskScore(1, 1).Returns(1.5f); // after the any-argument answer above, so (1, 1) answers this
        Risks.CreateRisk(Arg.Any<Risk>()).Returns(call =>
        {
            var sent = call.Arg<Risk>();
            var created = new Risk
            {
                Id = 100 + CreatedRisks.Count, Subject = sent.Subject, Notes = sent.Notes, Status = "New", Owner = sent.Owner,
                Category = sent.Category, Source = sent.Source, EntityId = FiledUnderEntity, ScenarioCause = sent.ScenarioCause,
                SubmissionDate = new DateTime(2026, 11, 17), LastUpdate = new DateTime(2026, 11, 17)
            };
            CreatedRisks.Add(created);
            return created;
        });
        Risks.CreateRiskScoring(Arg.Any<RiskScoring>()).Returns(call =>
        {
            var scoring = call.Arg<RiskScoring>();
            Scorings[scoring.Id] = scoring;
            return scoring;
        });
        Risks.GetRiskScoringAsync(Arg.Any<int>()).Returns(call => Task.FromResult(Scorings.GetValueOrDefault(call.Arg<int>())!));
        Risks.GetEntityIdFromRisk(Arg.Any<int>())
            .Returns(call => RiskEntities.TryGetValue(call.Arg<int>(), out var entity) ? entity : (int?)null);
        // T576: DELETE /Risks/{id}/Entity removes the association GET /Risks/{id}/Entity answers.
        Risks.RemoveEntityFromRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IRisksService.RemoveEntityFromRiskAsync), ClientServices.Http.AgentCallContext.Current));
            if (RiskEntities.GetValueOrDefault(c.ArgAt<int>(0)) == c.ArgAt<int>(1)) RiskEntities.Remove(c.ArgAt<int>(0));
            return Task.CompletedTask;
        });
        // T577: the S72 run and answer link routes, as AssessmentRiskLinksService answers them (POST is idempotent).
        Assessments.GetRunRiskLinksAsync(Arg.Any<int>()).Returns(c =>
            Task.FromResult<Model.Assessments.AssessmentRunRiskLinks?>(RunRiskLinks(c.Arg<int>())));
        Assessments.LinkRunRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c => LinkAsync(c.ArgAt<int>(0), null, c.ArgAt<int>(1)));
        Assessments.LinkAnswerRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(c => LinkAsync(c.ArgAt<int>(0), c.ArgAt<int>(1), c.ArgAt<int>(2)));
        Assessments.UnlinkRunRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c => UnlinkAsync(c.ArgAt<int>(0), null, c.ArgAt<int>(1)));
        Assessments.UnlinkAnswerRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns(c => UnlinkAsync(c.ArgAt<int>(0), c.ArgAt<int>(1), c.ArgAt<int>(2)));
        // T578: POST and DELETE /Vulnerabilities/{id}/Risks/{riskId}, as VulnerabilitiesService answers them.
        Findings.LinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IVulnerabilitiesService.LinkRiskAsync), ClientServices.Http.AgentCallContext.Current));
            LinkWrites.Add($"LINK finding {c.ArgAt<int>(0)} risk {c.ArgAt<int>(1)}");
            var finding = FindingOf(c.ArgAt<int>(0));
            if (finding.Risks.Any(r => r.Id == c.ArgAt<int>(1))) return Task.FromResult(false);
            finding.Risks.Add(new[] { Risk, OpenRisk, ClosedRisk }.First(r => r.Id == c.ArgAt<int>(1)));
            return Task.FromResult(true);
        });
        Findings.UnlinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IVulnerabilitiesService.UnlinkRiskAsync), ClientServices.Http.AgentCallContext.Current));
            LinkWrites.Add($"UNLINK finding {c.ArgAt<int>(0)} risk {c.ArgAt<int>(1)}");
            var finding = FindingOf(c.ArgAt<int>(0));
            var linked = finding.Risks.FirstOrDefault(r => r.Id == c.ArgAt<int>(1))
                         ?? throw new DataNotFoundException("vulnerability_risks", c.ArgAt<int>(1).ToString());
            finding.Risks.Remove(linked);
            return Task.CompletedTask;
        });

        Findings.GetOneAsync(1).Returns(_ => Task.FromResult(FindingReadsAreCopies ? CopyOf(Finding) : Finding));
        Findings.UpdateLifecycleStatusAsync(1, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .Returns(call => Task.FromResult(new Vulnerability { Id = 1, Title = Finding.Title, LifecycleStatus = call.ArgAt<FindingStatus>(1) }));
        Findings.AddActionAsync(1, Arg.Any<int>(), Arg.Any<NrAction>()).Returns(call => Task.FromResult(call.ArgAt<NrAction>(2)));
        // T667: the second finding, read and written the same way.
        Findings.GetOneAsync(2).Returns(_ => Task.FromResult(FindingReadsAreCopies ? CopyOf(SecondFinding) : SecondFinding));
        Findings.UpdateLifecycleStatusAsync(2, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .Returns(call => Task.FromResult(new Vulnerability { Id = 2, Title = SecondFinding.Title, LifecycleStatus = call.ArgAt<FindingStatus>(1) }));
        Findings.AddActionAsync(2, Arg.Any<int>(), Arg.Any<NrAction>()).Returns(call => Task.FromResult(call.ArgAt<NrAction>(2)));
        // T635: what goes with a finding, and DELETE /Vulnerabilities/{id}, as VulnerabilitiesRestService answers them.
        Findings.GetStatusHistoryAsync(Arg.Any<int>()).Returns(c =>
            Task.FromResult((FindingHistory.GetValueOrDefault(c.Arg<int>()) ?? new List<FindingStatusHistory>()).ToList()));
        Signals.GetVulnerabilityTechniquesAsync(Arg.Any<int>()).Returns(c =>
            Task.FromResult((FindingTechniques.GetValueOrDefault(c.Arg<int>()) ?? new List<AttackTechniqueDto>()).ToList()));
        Findings.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), true).Returns(c =>
        {
            var rows = new[] { Finding, SecondFinding }.Concat(CreatedFindings).Where(v => c.ArgAt<string>(2) == "id==" + v.Id)
                .Select(v => new Vulnerability { Id = v.Id, Title = v.Title, FixRequests = FindingFixRequests.GetValueOrDefault(v.Id) ?? new List<FixRequest>() })
                .ToList();
            return Task.FromResult(Tuple.Create(rows, rows.Count, true));
        });
        Findings.GetOneAsync(Arg.Is<int>(id => DeletedFindings.Contains(id))).Returns<Task<Vulnerability>>(_ =>
            throw new RestComunicationException("Error getting vulnerability",
                new System.Net.Http.HttpRequestException("Not found", null, System.Net.HttpStatusCode.NotFound)));
        Findings.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IVulnerabilitiesService.DeleteAsync), ClientServices.Http.AgentCallContext.Current));
            if (FindingDeleteLands ?? FindingDeleteFailure is null) DeletedFindings.Add(c.Arg<int>());
            return FindingDeleteFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        });
        // T636: GET /Technologies, the findings list, and POST and PUT /Vulnerabilities. The list answers every finding whatever
        // the filter: the tools compare the rows themselves, so one the server would leave out loses nothing here.
        Technologies.GetAllAsync().Returns(_ => Task.FromResult(TechnologyList.ToList()));
        Findings.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), false).Returns(c =>
        {
            FindingFilters.Add(c.ArgAt<string>(2));
            var rows = new[] { Finding, SecondFinding }.Concat(CreatedFindings).Where(v => !DeletedFindings.Contains(v.Id)).Select(CopyOf).ToList();
            return Task.FromResult(Tuple.Create(rows, rows.Count, true));
        });
        Findings.GetOneAsync(Arg.Is<int>(id => CreatedFindings.Any(v => v.Id == id) && !DeletedFindings.Contains(id)))
            .Returns(c => Task.FromResult(CopyOf(FindingOf(c.Arg<int>()))));
        Findings.CreateFindingAsync(Arg.Any<Vulnerability>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IVulnerabilitiesService.CreateFindingAsync), ClientServices.Http.AgentCallContext.Current));
            FindingWrites.Add(CopyOf(c.Arg<Vulnerability>()));
            var created = CopyOf(c.Arg<Vulnerability>());
            (created.Id, created.EntityId, created.LastDetection) = (201 + CreatedFindings.Count, created.EntityId ?? FiledUnderEntity, new DateTime(2026, 12, 28));
            if (FindingWriteLands ?? FindingWriteFailure is null) CreatedFindings.Add(created);
            return FindingWriteFailure is { } failure ? Task.FromException<Vulnerability>(failure) : Task.FromResult(CopyOf(created));
        });
        Findings.UpdateFindingAsync(Arg.Any<Vulnerability>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IVulnerabilitiesService.UpdateFindingAsync), ClientServices.Http.AgentCallContext.Current));
            var sent = c.Arg<Vulnerability>();
            FindingWrites.Add(CopyOf(sent));
            if (FindingWriteLands ?? FindingWriteFailure is null)
                foreach (var column in typeof(Vulnerability).GetProperties().Where(p => p.CanWrite)) column.SetValue(FindingOf(sent.Id), column.GetValue(sent));
            return FindingWriteFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        });
        TeamsService.GetAllAsync().Returns(_ => Task.FromResult(Teams));

        Incidents.GetAllAsync().Returns(_ => Task.FromResult(new List<Incident> { Incident }.Concat(CreatedIncidents)
            .Where(i => !DeletedIncidents.Contains(i.Id)).ToList()));
        Incidents.UpdateAsync(Arg.Any<Incident>()).Returns(call => Task.FromResult(call.Arg<Incident>()));
        Incidents.GetNextSequenceAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(NextIncidentSequence));
        Incidents.CreateAsync(Arg.Any<Incident>()).Returns(call =>
        {
            var sent = call.Arg<Incident>();
            var created = new Incident
            {
                Id = 200 + CreatedIncidents.Count, Year = sent.Year, Sequence = sent.Sequence, Name = sent.Name,
                Description = sent.Description, Cause = sent.Cause, Status = 1, Category = sent.Category, Kind = sent.Kind,
                ReportedById = sent.ReportedById, EntityId = FiledUnderEntity, LastUpdate = new DateTime(2026, 11, 17)
            };
            CreatedIncidents.Add(created);
            NextIncidentSequence++;
            return Task.FromResult(created);
        });
        Incidents.AddTimelineEntryAsync(Arg.Any<int>(), Arg.Any<string>()).Returns(call => Task.FromResult(
            new IncidentTimelineEntryDto { Id = 9, IncidentId = call.ArgAt<int>(0), Text = call.ArgAt<string>(1), UserId = AgentRig.UserId }));
        // M108 (T662): the timeline's routes, as IncidentsRestService meets them (fresh copies on every read).
        Incidents.GetTimelineAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            (Timelines.GetValueOrDefault(c.Arg<int>()) ?? new()).Select(CopyEntry).ToList()));
        Incidents.UpdateTimelineEntryAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>()).Returns(c =>
        {
            var (incident, entry, text) = (c.ArgAt<int>(0), c.ArgAt<int>(1), c.ArgAt<string>(2));
            WriteScopes.Add((nameof(IIncidentsService.UpdateTimelineEntryAsync), ClientServices.Http.AgentCallContext.Current));
            if (TimelineUpdateFailure is null || TimelineUpdateLands)
            {
                TimelineUpdates.Add((incident, entry, text));
                TimelineEntryOf(entry).Text = text;
            }
            return TimelineUpdateFailure is { } failure
                ? Task.FromException<IncidentTimelineEntryDto>(failure)
                : Task.FromResult(CopyEntry(TimelineEntryOf(entry)));
        });
        Incidents.DeleteTimelineEntryAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (incident, entry) = (c.ArgAt<int>(0), c.ArgAt<int>(1));
            WriteScopes.Add((nameof(IIncidentsService.DeleteTimelineEntryAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(TimelineDeleteFailure, () =>
            {
                DeletedTimelineEntries.Add((incident, entry));
                Timelines[incident].RemoveAll(e => e.Id == entry);
            });
        });

        Assessments.GetAssessmentRuns(1).Returns(_ => new List<AssessmentRun> { Run }.Concat(CreatedRuns)
            .Where(r => !GoneRuns.Contains(r.Id)).ToList());
        // M88 (T562): the viewer's answer rows and the PATCH that upserts one, as AssessmentsService.SaveDraftAnswerAsync does.
        Assessments.GetDraftAnswersAsync(Arg.Any<int>()).Returns(c => Task.FromResult<List<AssessmentRunAnswer>?>(
            DraftAnswers.Where(a => a.AssessmentRunId == c.Arg<int>()).ToList()));
        Assessments.SaveRunAnswerAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<int?>())
            .Returns(c =>
            {
                WriteScopes.Add((nameof(IAssessmentsService.SaveRunAnswerAsync), ClientServices.Http.AgentCallContext.Current));
                var (runId, questionId) = (c.ArgAt<int>(0), c.ArgAt<int>(1));
                if (FailingAnswers.Contains(questionId)) throw new TaskCanceledException("The request timed out.");
                var row = DraftAnswers.FirstOrDefault(a => a.AssessmentRunId == runId && a.AssessmentQuestionId == questionId);
                if (row is null)
                    DraftAnswers.Add(row = new AssessmentRunAnswer
                    {
                        Id = 700 + DraftAnswers.Count, AssessmentRunId = runId, AssessmentQuestionId = questionId
                    });
                (row.AnswerContentJson, row.AssessmentAnswerId, row.EntityId) = (c.ArgAt<string>(2), c.ArgAt<int?>(3), c.ArgAt<int?>(4));
                return Task.FromResult(row);
            });
        // M88 (T563): POST /Assessments/{id}/runs as the server answers it after T561 — the caller is the analyst.
        Assessments.CreateAssessmentRunAsync(Arg.Any<AssessmentRunDto>()).Returns(c =>
        {
            var sent = c.Arg<AssessmentRunDto>();
            WriteScopes.Add((nameof(IAssessmentsService.CreateAssessmentRunAsync), ClientServices.Http.AgentCallContext.Current));
            RunCreations.Add(sent);
            if (RunCreationTimesOutAfterLanding == false) throw new TaskCanceledException("The request timed out.");
            var created = new AssessmentRun
            {
                Id = 40 + CreatedRuns.Count, AssessmentId = sent.AssessmentId, EntityId = sent.EntityId, HostId = sent.HostId,
                AnalystId = AgentRig.UserId, Comments = sent.Comments, Status = 0, RunDate = new DateTime(2026, 12, 16)
            };
            CreatedRuns.Add(created);
            if (RunCreationTimesOutAfterLanding == true) throw new TaskCanceledException("The request timed out.");
            return Task.FromResult(created);
        });
        // M88 (T568): the one-transaction submission as AssessmentRunSubmissionService answers it: the findings by the shared
        // rule, compared with the options shown, then the run closed with the caller as its analyst.
        Assessments.SubmitRunAsync(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<int>?>()).Returns(c =>
        {
            var expected = c.ArgAt<IReadOnlyCollection<int>?>(1);
            WriteScopes.Add((nameof(IAssessmentsService.SubmitRunAsync), ClientServices.Http.AgentCallContext.Current));
            Submissions.Add((c.ArgAt<int>(0), expected));
            if (SubmissionFailure is { } failure) throw failure;
            if (SubmissionTimesOutAfterLanding == false) throw new TaskCanceledException("The request timed out.");
            var questions = Assessments.GetAssessmentQuestions(1)!;
            var options = Assessments.GetAssessmentAnswers(1)!;
            var raised = Model.Assessments.AssessmentRunFindings.Raised(DraftAnswers, questions, options).Select(r => r.Option.Id).ToList();
            if (expected is not null && !raised.ToHashSet().SetEquals(expected))
                throw new Model.Exceptions.RuleBrokenException("Changed.", Model.Assessments.AssessmentRunSubmissionRules.FindingsChanged);
            (Run.Status, Run.AnalystId) = (1, AgentRig.UserId);
            Run.Score = Model.Assessments.AssessmentRunScore.OfRun(DraftAnswers, questions, options);
            if (SubmissionTimesOutAfterLanding == true) throw new TaskCanceledException("The request timed out.");
            return Task.FromResult(new Model.Assessments.AssessmentRunSubmission
            {
                RunId = Run.Id, Score = Run.Score, ExistingFindings = FindingsBeforeSubmission,
                FindingIds = Enumerable.Range(500, raised.Count - FindingsBeforeSubmission).ToList()
            });
        });
        Evidence.GetRunEvidenceAsync(Arg.Any<int>()).Returns(_ => Task.FromResult(RunEvidence.ToList()));
        // M88 (T564): PUT runs/{runId}/questions/{qid}/comment upserts the row's comment, as the server does.
        Evidence.SaveCommentAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IAssessmentEvidenceService.SaveCommentAsync), ClientServices.Http.AgentCallContext.Current));
            var (runId, questionId) = (c.ArgAt<int>(0), c.ArgAt<int>(1));
            if (FailingComments.Contains(questionId))
                throw new InvalidHttpRequestException("server text", "/comment", "PUT");
            var row = DraftAnswers.FirstOrDefault(a => a.AssessmentRunId == runId && a.AssessmentQuestionId == questionId);
            if (row is null)
                DraftAnswers.Add(row = new AssessmentRunAnswer
                {
                    Id = 700 + DraftAnswers.Count, AssessmentRunId = runId, AssessmentQuestionId = questionId,
                    AnswerContentJson = Model.Assessments.AssessmentAnswerValue.Encode("")
                });
            row.Comment = Model.Assessments.AssessmentEvidencePolicy.NormalizeComment(c.ArgAt<string?>(2));
            return Task.FromResult(row);
        });
        // M88 (T565): the evidence upload of bytes and the in-memory content read, as AssessmentEvidenceRestService meets them.
        Evidence.UploadEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<byte[]>()).Returns(c =>
        {
            var (runId, questionId, name, content) = (c.ArgAt<int>(0), c.ArgAt<int>(1), c.ArgAt<string>(2), c.ArgAt<byte[]>(3));
            WriteScopes.Add((nameof(IAgentAssessmentEvidenceStore.UploadAsync), ClientServices.Http.AgentCallContext.Current));
            EvidenceUploads.Add((runId, questionId, name, content.ToArray()));
            if (EvidenceUploadTimesOutAfterLanding == false) throw new TaskCanceledException("The request timed out.");
            var evidence = new Model.Assessments.AssessmentAnswerEvidence
            {
                Id = 501 + RunEvidence.Count, OwnerId = AgentRig.UserId,
                Name = name, UniqueName = "ev-" + (RunEvidence.Count + 1), Size = content.Length, QuestionId = questionId,
                AssessmentRunAnswerId = 900 + questionId, Type = "application/pdf", Timestamp = new DateTime(2026, 12, 16)
            };
            RunEvidence.Add(evidence);
            EvidenceContents[evidence.UniqueName] = content.ToArray();
            // The file hangs off the question's answer row, which the server makes when there is none (S44 D3).
            if (!DraftAnswers.Any(a => a.AssessmentRunId == runId && a.AssessmentQuestionId == questionId))
                DraftAnswers.Add(new AssessmentRunAnswer
                {
                    Id = 900 + questionId, AssessmentRunId = runId, AssessmentQuestionId = questionId,
                    AnswerContentJson = Model.Assessments.AssessmentAnswerValue.Encode("")
                });
            if (EvidenceUploadTimesOutAfterLanding == true) throw new TaskCanceledException("The request timed out.");
            return Task.FromResult(evidence);
        });
        // M108 (T661): DELETE runs/{runId}/questions/{qid}/evidence/{uniqueName}, reached through the real narrow store.
        Evidence.DeleteEvidenceAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string>()).Returns(c =>
        {
            var (runId, questionId, unique) = (c.ArgAt<int>(0), c.ArgAt<int>(1), c.ArgAt<string>(2));
            WriteScopes.Add((nameof(IAssessmentEvidenceService.DeleteEvidenceAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(EvidenceDeleteFailure, () =>
            {
                DeletedEvidence.Add((runId, questionId, unique));
                RunEvidence.RemoveAll(e => e.UniqueName == unique);
            });
        });
        Evidence.GetEvidenceContentAsync(Arg.Any<int>(), Arg.Any<string>()).Returns(c =>
            Task.FromResult(EvidenceContents[c.ArgAt<string>(1)]));
        Files.GetAllowedTypesAsync().Returns(_ => Task.FromResult(FileTypes.ToList()));
        Assessments.GetEntityOptionsAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<int?>()).Returns(c =>
        {
            var term = c.ArgAt<string?>(2)?.TrimStart('#');
            return Task.FromResult((EntityOptions.GetValueOrDefault(c.ArgAt<int>(1)) ?? new())
                .Where(o => term is null || o.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == term
                                         || (o.Name ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)).ToList());
        });
        Assessments.GetAssessmentQuestions(1).Returns(new List<AssessmentQuestion>
        {
            new() { Id = 1, AssessmentId = 1, Question = "Backups?" }, new() { Id = 2, AssessmentId = 1, Question = "MFA?" }
        });
        Assessments.GetAssessmentAnswers(1).Returns(new List<AssessmentAnswer>
        {
            new() { Id = 1, AssessmentId = 1, QuestionId = 1, Answer = "Yes" },
            new() { Id = 2, AssessmentId = 1, QuestionId = 1, Answer = "No" },
            new() { Id = 3, AssessmentId = 1, QuestionId = 2, Answer = "Yes" }
        });
        Assessments.GetAssessmentRunAnsers(1, 1).Returns(_ => RunAnswers);
        // M88 (T563): a run the agent opened has no legacy answer.
        Assessments.GetAssessmentRunAnsers(1, Arg.Is<int>(r => r != 1)).Returns(_ => new List<AssessmentRunsAnswer>());
        Assessments.CreateRunAnswer(1, Arg.Any<AssessmentRunsAnswerDto>()).Returns(call => call.ArgAt<AssessmentRunsAnswerDto>(1));
        // The run update "lands" — the read-back sees the new comments.
        Assessments.When(a => a.UpdateAssessmentRun(Arg.Any<AssessmentRunDto>()))
            .Do(call => Run.Comments = call.Arg<AssessmentRunDto>().Comments);

        EntityMap.AddRange(new[] { Entity, Billing, Person, Finance, Process });
        // T521: the documents routes, as EntityDocumentsRestService meets them.
        Documents.ListAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            AttachedDocuments.Where(d => d.EntityId == c.Arg<int>()).ToList()));
        Documents.ContentAsync(Arg.Any<int>(), Arg.Any<string>()).Returns(c => Task.FromResult(
            DocumentContents[c.ArgAt<string>(1)]));
        Documents.UploadAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<byte[]>()).Returns(c =>
        {
            var (entity, name, content) = (c.ArgAt<int>(0), c.ArgAt<string>(1), c.ArgAt<byte[]>(2));
            WriteScopes.Add((nameof(IAgentEntityDocumentStore.UploadAsync), ClientServices.Http.AgentCallContext.Current));
            Uploads.Add((entity, name, content.ToArray()));
            if (UploadTimesOutAfterLanding == false) throw new TaskCanceledException("The request timed out.");
            var document = new EntityDocument
            {
                Id = 801 + AttachedDocuments.Count,
                Name = name, UniqueName = "doc-" + (AttachedDocuments.Count + 1), Size = content.Length, EntityId = entity,
                Type = "19", Timestamp = new DateTime(2026, 12, 14)
            };
            AttachedDocuments.Add(document);
            DocumentContents[document.UniqueName] = content.ToArray();
            if (UploadTimesOutAfterLanding == true) throw new TaskCanceledException("The request timed out.");
            return Task.FromResult(document);
        });
        // M108 (T660): the store resolves the id to the file and deletes it (AgentEntityDocumentStore, tested on its own).
        Documents.DeleteAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (entity, id) = (c.ArgAt<int>(0), c.ArgAt<int>(1));
            WriteScopes.Add((nameof(IAgentEntityDocumentStore.DeleteAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(DocumentDeleteFailure, () =>
            {
                DeletedDocuments.Add((entity, id));
                AttachedDocuments.RemoveAll(d => d.Id == id);
            });
        });
        Entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(EntityMap.ToList()));
        // S55 as amended: the cached list a read tool takes (an edit reads the server's, above).
        Entities.GetAllAsync(Arg.Any<string?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(EntityMap
            .Where(e => c.ArgAt<string?>(0) is not { } type || e.DefinitionName == type).ToList()));
        // T572: GET /Entities/{id} answers from the same map, null (404) for an id it does not hold.
        Entities.GetByIdFromServerAsync(Arg.Any<int>()).Returns(c => EntityMap.FirstOrDefault(e => e.Id == c.Arg<int>()));
        Entities.GetEntitiesConfigurationAsync().Returns(_ => Task.FromResult(Configuration));
        // M79: POST /Entities files the entity as the server does (its id, the parent, the properties sent).
        Entities.CreateEntityAsync(Arg.Any<EntityDto>()).Returns(c =>
        {
            var sent = c.Arg<EntityDto>();
            CreatedEntities.Add(sent);
            WriteScopes.Add((nameof(IEntitiesService.CreateEntityAsync), ClientServices.Http.AgentCallContext.Current));
            var name = sent.EntitiesProperties.First(p => p.Type == "name").Value;
            if (TimingOutCreations.Contains(name)) throw new TaskCanceledException("The request timed out.");
            if (FailingCreations.Contains(name))
                throw new RestComunicationException("Error creating entities",
                    new System.Net.Http.HttpRequestException("refused", null, System.Net.HttpStatusCode.Forbidden));
            var id = _nextEntity++;
            var created = new Entity
            {
                Id = id, DefinitionName = sent.DefinitionName, Status = sent.Status, Parent = sent.Parent,
                Updated = new DateTime(2026, 11, 17),
                EntitiesProperties = sent.EntitiesProperties.Select((p, i) => new EntitiesProperty
                {
                    Id = id * 10 + i, Type = p.Type, Name = p.Name, Value = p.Value, Entity = id
                }).ToList()
            };
            EntityMap.Add(created);
            return Task.FromResult<Entity?>(created);
        });
        Entities.DeleteAsync(Arg.Any<int>()).Returns(c =>
        {
            var id = c.Arg<int>();
            DeletedEntities.Add(id);
            WriteScopes.Add((nameof(IEntitiesService.DeleteAsync), ClientServices.Http.AgentCallContext.Current));
            if (TimingOutEntityDeletes.Contains(id)) throw new TaskCanceledException("The request timed out.");
            if (FailingEntityDeletes.Contains(id))
                throw new RestComunicationException("Error deleting entities",
                    new System.Net.Http.HttpRequestException("refused", null, System.Net.HttpStatusCode.InternalServerError));
            return AnswerDelete(null, () => EntityMap.RemoveAll(e => e.Id == id));
        });
        Entities.SaveEntityAsync(Arg.Any<EntityDto>()).Returns(_ => Task.FromResult<Entity?>(Entity));

        // M91: by id (RecordNavigation.HostFilter), or every host for any other filter — the tools compare the values
        // themselves, so a filter the server would answer more narrowly loses nothing here.
        HostMap.AddRange(new[] { Host, ManualHost });
        Hosts.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>()).Returns(c =>
        {
            var filter = c.ArgAt<string?>(2);
            HostFilters.Add(filter);
            var items = filter is { } f && f.StartsWith("id==", StringComparison.Ordinal)
                ? HostMap.Where(h => h.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == f[4..]).ToList()
                : HostMap.ToList();
            return (items, items.Count);
        });
        Hosts.GetVulnerabilitySummaryAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            HostSummaries.GetValueOrDefault(c.Arg<int>()) ?? new HostVulnerabilitySummaryDto { HostId = c.Arg<int>() }));
        Hosts.GetAllHostServiceAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            HostServices.GetValueOrDefault(c.Arg<int>()) ?? new List<HostsService>()));
        Hosts.Create(Arg.Any<Host>()).Returns(c =>
        {
            var sent = c.Arg<Host>();
            HostCreations.Add(sent);
            WriteScopes.Add((nameof(IHostsService.Create), ClientServices.Http.AgentCallContext.Current));
            var created = new Host
            {
                Id = 60 + HostCreations.Count, HostName = sent.HostName, Ip = sent.Ip, Fqdn = sent.Fqdn, Os = sent.Os,
                Comment = sent.Comment, Status = sent.Status, TeamId = sent.TeamId, Source = sent.Source,
                EntityId = sent.EntityId ?? FiledUnderEntity, RegistrationDate = sent.RegistrationDate,
                LastVerificationDate = sent.LastVerificationDate
            };
            HostMap.Add(created);
            return Task.FromResult<Host?>(created);
        });
        Hosts.DeleteHostAsync(Arg.Any<int>()).Returns(c =>
        {
            WriteScopes.Add((nameof(IHostsService.DeleteHostAsync), ClientServices.Http.AgentCallContext.Current));
            return AnswerDelete(null, () => HostMap.RemoveAll(h => h.Id == c.Arg<int>()));
        });

        // M72: the techniques routes and the catalogue, as the server answers them (a link gets the catalogue's name).
        Signals.GetAttackCatalogueStatusAsync().Returns(_ => Task.FromResult(new AttackCatalogueStatusDto
        {
            Loaded = CatalogueLoaded, Version = CatalogueLoaded ? CatalogueVersion : null, Count = Catalogue.Count
        }));
        Signals.GetAttackTechniqueAsync(Arg.Any<string>()).Returns(c => Catalogue.TryGetValue(c.Arg<string>(), out var entry)
            ? Task.FromResult(entry)
            : throw new Model.Exceptions.DataNotFoundException("attack_techniques", c.Arg<string>()));
        Signals.SearchAttackTechniquesAsync(Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var matching = Catalogue.Values.Where(t => c.ArgAt<bool>(1) || !t.Revoked).OrderBy(t => t.TechniqueId).ToList();
            return Task.FromResult(new AttackTechniquesPageDto
            {
                Items = matching.Skip((c.ArgAt<int>(2) - 1) * c.ArgAt<int>(3)).Take(c.ArgAt<int>(3)).ToList(),
                TotalCount = matching.Count, Page = c.ArgAt<int>(2), PageSize = c.ArgAt<int>(3)
            });
        });
        Signals.GetRiskTechniquesAsync(Arg.Any<int>()).Returns(c => Task.FromResult(
            (RiskTechniques.GetValueOrDefault(c.Arg<int>()) ?? new List<AttackTechniqueDto>()).Select(Copy).ToList()));
        Signals.AddRiskTechniqueAsync(Arg.Any<int>(), Arg.Any<AttackTechniqueRequest>()).Returns(c =>
        {
            var request = c.Arg<AttackTechniqueRequest>();
            TechniqueWrites.Add("POST " + request.TechniqueId);
            if (FailingAdds.Contains(request.TechniqueId)) throw new RestComunicationException("Error adding technique");
            var link = new AttackTechniqueDto
            {
                Id = _nextAssociation++, TechniqueId = request.TechniqueId,
                TechniqueName = Catalogue.TryGetValue(request.TechniqueId, out var entry) ? entry.Name : request.TechniqueName
            };
            if (!RiskTechniques.TryGetValue(c.ArgAt<int>(0), out var links)) RiskTechniques[c.ArgAt<int>(0)] = links = new();
            links.Add(link);
            return Task.FromResult(Copy(link));
        });
        Signals.DeleteRiskTechniqueAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            TechniqueWrites.Add("DELETE " + c.ArgAt<int>(1));
            if (FailingDeletes.Contains(c.ArgAt<int>(1))) throw new RestComunicationException("Error removing technique");
            RiskTechniques.GetValueOrDefault(c.ArgAt<int>(0))?.RemoveAll(l => l.Id == c.ArgAt<int>(1));
            return Task.CompletedTask;
        });
    }

    private Task<Model.Assessments.AssessmentLinkedRisk> LinkAsync(int runId, int? answerId, int riskId)
    {
        WriteScopes.Add((answerId is null ? nameof(IAssessmentsService.LinkRunRiskAsync) : nameof(IAssessmentsService.LinkAnswerRiskAsync),
            ClientServices.Http.AgentCallContext.Current));
        LinkWrites.Add(answerId is { } a ? $"LINK answer {a} risk {riskId}" : $"LINK run {runId} risk {riskId}");
        if (!RiskLinks.Contains((runId, answerId, riskId))) RiskLinks.Add((runId, answerId, riskId));
        return Task.FromResult(new Model.Assessments.AssessmentLinkedRisk { RiskId = riskId, Subject = "server text" });
    }

    private Task UnlinkAsync(int runId, int? answerId, int riskId)
    {
        WriteScopes.Add((answerId is null ? nameof(IAssessmentsService.UnlinkRunRiskAsync) : nameof(IAssessmentsService.UnlinkAnswerRiskAsync),
            ClientServices.Http.AgentCallContext.Current));
        LinkWrites.Add(answerId is { } a ? $"UNLINK answer {a} risk {riskId}" : $"UNLINK run {runId} risk {riskId}");
        if (!RiskLinks.Remove((runId, answerId, riskId))) throw new DataNotFoundException("assessment_risk_link", riskId.ToString());
        return Task.CompletedTask;
    }

    private static MitigationTask CopyTask(MitigationTask t) => new()
    {
        Id = t.Id, MitigationId = t.MitigationId, Title = t.Title, Description = t.Description, OwnerId = t.OwnerId,
        DueDate = t.DueDate, Status = t.Status, CompletedAt = t.CompletedAt, CreatedAt = t.CreatedAt, UpdatedAt = t.UpdatedAt,
        AcceptanceCriterion = t.AcceptanceCriterion, CompletionEvidence = t.CompletionEvidence
    };

    private static AttackTechniqueDto Copy(AttackTechniqueDto l) =>
        new() { Id = l.Id, TechniqueId = l.TechniqueId, TechniqueName = l.TechniqueName, CreatedAt = l.CreatedAt };

    public AgentEditServices Services() =>
        new(Risks, Findings, TeamsService, Incidents, Assessments, Entities, Hosts, Mitigations, Plans, Users, RiskFlags, Signals,
            Governance)
        {
            Documents = Documents, Intake = Intake, InspectPdf = InspectPdf ?? AgentPdfInspector.Inspect,
            AssessmentEvidence = new AgentAssessmentEvidenceStore(Evidence, Files), Workspace = Register.Services(),
            Technologies = Technologies
        };

    /// <summary>The mitigation the server holds for a risk: risk 1's <see cref="Mitigation"/>, risk 2's <see cref="OpenRiskMitigation"/>.</summary>
    public Mitigation? MitigationOf(int riskId) => riskId switch { 1 => Mitigation, 2 => OpenRiskMitigation, _ => null };

    public IReadOnlyList<IAgentTool> Catalog() => AgentEditToolCatalog.Create(Services());

    /// <summary>M88 (T564): run 1's answers version as get_assessment_run_answers hands it out now.</summary>
    public string RunAnswersVersion() => AgentVersions.AssessmentRunAnswers(Run, DraftAnswers, RunAnswers,
        RunEvidence.GroupBy(e => e.QuestionId).ToDictionary(g => g.Key, g => g.Count()));

    /// <summary>A minimal valid change for every edit tool, with the version its read tool would hand out now.</summary>
    public JsonObject ArgumentsFor(string tool) => tool switch
    {
        "update_risk" => new JsonObject { ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["notes"] = "New notes" },
        "update_finding_status" => new JsonObject
        {
            ["finding_id"] = 1, ["version"] = AgentVersions.Finding(Finding), ["status"] = "verified",
            ["justification"] = "Reproduced on web01"
        },
        "update_finding_assignment" => new JsonObject
        {
            ["finding_id"] = 1, ["version"] = AgentVersions.Finding(Finding), ["fix_team_id"] = 3
        },
        "add_finding_note" => new JsonObject { ["finding_id"] = 1, ["note"] = "Patched in staging" },
        "update_incident" => new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.Incident(Incident), ["cause"] = "Weak mail filter"
        },
        "answer_assessment_question" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["question_id"] = 1, ["answer_id"] = 2
        },
        // M88 (T564): question 1 of run 1 answered with option 2 ("No") and a comment, at the answers version now.
        "answer_assessment_questions" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = RunAnswersVersion(),
            ["answers"] = new JsonArray(new JsonObject { ["question_id"] = 1, ["option_id"] = 2, ["comment"] = "Report §3.2" })
        },
        // M88 (T565): the shared intake's PDF attached as evidence of question 1 of run 1.
        "attach_assessment_evidence" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["question_id"] = 1, ["file"] = AgentTestIntake.FileName
        },
        // M88 (T568): run 1 submitted as it stands, at the answers version now.
        "submit_assessment_run" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = RunAnswersVersion()
        },
        "comment_assessment_run" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = AgentVersions.AssessmentRun(Run), ["comments"] = "Reviewed"
        },
        // M88 (T563): a run of assessment 1 on Billing (entity 1 already has the open run 1).
        "create_assessment_run" => new JsonObject
        {
            ["assessment_id"] = 1, ["entity_id"] = 2, ["comments"] = "From the external pentest report"
        },
        "update_entity_fields" => new JsonObject
        {
            ["entity_id"] = 1, ["version"] = AgentVersions.Entity(Entity), ["description"] = "Runs the monthly payroll"
        },
        "update_host_fields" => new JsonObject { ["host_id"] = 1, ["version"] = AgentVersions.Host(Host), ["comment"] = "DMZ" },
        // M91 (T597–T599): a new host, a change of the manual host's address and status, and its deletion (no finding).
        "create_host" => new JsonObject
        {
            ["host_name"] = "app-02", ["ip"] = "203.0.113.20", ["fqdn"] = "app-02.example.com", ["status"] = "active",
            ["team_id"] = 2, ["entity_id"] = 1
        },
        "update_host" => new JsonObject
        {
            ["host_id"] = 2, ["version"] = AgentVersions.Host(ManualHost), ["ip"] = "203.0.113.11", ["status"] = "under_review"
        },
        "delete_host" => new JsonObject
        {
            ["host_id"] = 2, ["version"] = AgentVersions.Host(ManualHost), ["expected_finding_count"] = 0
        },
        // M97 (T627, T628): risk 1 deleted with what goes with it now; risk 2's open task cancelled.
        "delete_risk" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["expected_dependant_count"] = DependantCount(1)
        },
        "cancel_mitigation_task" => new JsonObject
        {
            ["risk_id"] = 2, ["task_id"] = 31, ["version"] = AgentVersions.MitigationTask(RiskTaskOf(31))
        },
        // M98 (T629–T631): incident 1 (no plan started for it), draft plan 3 (no task, no execution, no risk) and plan 1's
        // first task, which task 12 waits on.
        "delete_incident" => new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.Incident(Incident),
            ["expected_dependant_count"] = IncidentPlans.GetValueOrDefault(1)?.Count ?? 0
        },
        "delete_response_plan" => new JsonObject
        {
            ["plan_id"] = 3, ["version"] = AgentVersions.ResponsePlan(PlanOf(3)), ["expected_dependant_count"] = PlanDependantCount(3)
        },
        "delete_response_plan_task" => new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 11, ["version"] = TaskVersion(11), ["expected_dependant_count"] = TaskDependantCount(11)
        },
        "create_risk" => new JsonObject
        {
            ["subject"] = "Payroll phishing", ["notes"] = "From the awareness review", ["category_id"] = 1, ["source_id"] = 2
        },
        "create_incident" => new JsonObject { ["description"] = "Mail account takeover", ["cause"] = "Reused password" },
        "add_incident_timeline_entry" => new JsonObject { ["incident_id"] = 1, ["text"] = "Contained at the gateway" },
        // M72: the risk-review tools, each over risk 1 at the version get_risk hands out now.
        "update_risk_classification" => new JsonObject { ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["category_id"] = 2 },
        "close_risk" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["close_reason_id"] = 2,
            ["reason"] = "Merged into the payroll fraud risk after the review."
        },
        "set_risk_response_plan" => new JsonObject { ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["plan_id"] = 2 },
        // M72: the technique tools take the techniques_version, never the risk's version.
        "add_risk_techniques" => new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = TechniquesVersion(), ["technique_ids"] = new JsonArray("T1059.001")
        },
        "unlink_risk_techniques" => new JsonObject
        {
            ["risk_id"] = 1, ["techniques_version"] = TechniquesVersion(), ["technique_ids"] = new JsonArray("T1566")
        },
        // M77: a plan for risk 1 (which has none) at the risk's version; a change to risk 2's plan at the mitigation's.
        "plan_risk_mitigation" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["strategy_id"] = 1, ["effort_id"] = 2, ["cost_id"] = 1,
            ["planning_date"] = "2027-03-31", ["current_solution"] = "Enforce MFA on the payroll portal"
        },
        "update_risk_mitigation" => new JsonObject
        {
            ["risk_id"] = 2, ["version"] = AgentVersions.Mitigation(OpenRiskMitigation),
            ["current_solution"] = "Automated reconciliation with dual approval"
        },
        // M77: a flag that is not a Gate A condition (6, single point of failure) at the flags_version get_risk_flags hands out.
        "declare_risk_flag" => new JsonObject
        {
            ["risk_id"] = 1, ["flags_version"] = FlagsVersion(), ["flag"] = 6,
            ["reason"] = "Payroll runs on one server with no failover."
        },
        "request_risk_review" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["reason"] = "A new phishing campaign targets payroll staff."
        },
        // M78: a plan for risk 1 (which has none); the draft plan's notes; a task for plan 1 waiting on its isolation; the
        // restore task's notes; and plan 1 started for incident 1.
        "create_response_plan" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["name"] = "Payroll ransomware playbook",
            ["description"] = "Contain, eradicate and recover the payroll servers."
        },
        "update_response_plan" => new JsonObject
        {
            ["plan_id"] = 3, ["version"] = AgentVersions.ResponsePlan(PlanOf(3)), ["notes"] = "Reviewed with the payroll team"
        },
        "add_response_plan_task" => new JsonObject
        {
            ["plan_id"] = 1, ["name"] = "Notify the DPO", ["description"] = "Tell the DPO what data was reached.",
            ["success_criteria"] = "The DPO acknowledged", ["failure_criteria"] = "No answer in 24 hours",
            ["completion_criteria"] = "Notice filed", ["task_type"] = "notification", ["estimated_duration_minutes"] = 30,
            ["assigned_to_id"] = 3, ["depends_on_task_ids"] = new JsonArray(11)
        },
        "update_response_plan_task" => new JsonObject
        {
            ["plan_id"] = 1, ["task_id"] = 12, ["version"] = TaskVersion(12), ["notes"] = "Use the offline copy"
        },
        "start_response_plan_execution" => new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.Incident(Incident), ["plan_id"] = 1
        },
        // M79: a process under the Finance unit; a process and its activity in one call; Billing moved under Finance; and
        // Billing (no children) deleted.
        "create_entity" => new JsonObject
        {
            ["definition"] = "businessProcess", ["name"] = "Payroll closing", ["parent_id"] = 4,
            ["description"] = "Closes the monthly payroll"
        },
        "create_entities" => new JsonObject
        {
            ["items"] = new JsonArray(
                new JsonObject { ["ref"] = "bp", ["definition"] = "businessProcess", ["name"] = "Payroll closing", ["parent_id"] = 4 },
                new JsonObject { ["definition"] = "activity", ["name"] = "Reconcile accounts", ["parent_ref"] = "bp" })
        },
        "move_entity" => new JsonObject { ["entity_id"] = 2, ["version"] = AgentVersions.Entity(Billing), ["parent_id"] = 4 },
        "delete_entity" => new JsonObject { ["entity_id"] = 2, ["version"] = AgentVersions.Entity(Billing) },
        // T521: the shared intake's PDF attached to the Month-end close process.
        "attach_entity_document" => new JsonObject
        {
            ["entity_id"] = 5, ["version"] = AgentVersions.Entity(Process), ["file"] = AgentTestIntake.FileName
        },
        // T559: the Billing application linked to the Month-end close process; the Payroll application unlinked from it.
        "link_entity_applications" => new JsonObject
        {
            ["entity_id"] = 5, ["version"] = AgentVersions.Entity(Process), ["application_ids"] = new JsonArray(2)
        },
        "unlink_entity_applications" => new JsonObject
        {
            ["entity_id"] = 5, ["version"] = AgentVersions.Entity(Process), ["application_ids"] = new JsonArray(1)
        },
        // T573: Ana (3) named responsible for the Finance unit; and, with Ana made responsible first, removed from it.
        "assign_entity_responsible" => ResponsibleArguments(responsibleNow: false),
        "unassign_entity_responsible" => ResponsibleArguments(responsibleNow: true),
        // T575: Carla Dias, whom NetRisk does not have, registered under the Finance unit.
        "create_person" => new JsonObject { ["name"] = "Carla Dias", ["parent_id"] = 4 },
        // M99 (T633, T634): Ana (3) renamed; and a person under Finance who holds nothing, deleted (Ana is assigned plan tasks).
        "update_person" => new JsonObject { ["person_id"] = 3, ["version"] = AgentVersions.Entity(Person), ["name"] = "Ana Ribeiro" },
        "delete_person" => new JsonObject
        {
            ["person_id"] = SparePersonId, ["version"] = AgentVersions.Entity(SparePerson()), ["expected_dependant_count"] = 0
        },
        // T635: finding 2, made by hand (no import marker), deleted with what goes with it now.
        "delete_finding" => new JsonObject
        {
            ["finding_id"] = 2, ["version"] = AgentVersions.Finding(SecondFinding), ["expected_dependant_count"] = FindingDependantCount(2)
        },
        // T636: a finding by hand on the manual host, and a solution for finding 2, which no import keeps.
        "create_finding" => new JsonObject
        {
            ["title"] = "Directory listing on the portal", ["description"] = "The /files folder lists its content.",
            ["severity"] = "medium", ["technology"] = "Web", ["fix_team_id"] = 2, ["host_id"] = 2
        },
        "update_finding_fields" => new JsonObject
        {
            ["finding_id"] = 2, ["version"] = AgentVersions.Finding(SecondFinding), ["solution"] = "Turn TLS 1.0 and 1.1 off."
        },
        // M100 (T637–T639): a new assessment; assessment 1 deleted with its four questions, two options and run 1; and run 1
        // deleted with its legacy answer and its two risk links (the run's own and its answer's).
        "create_assessment" => new JsonObject { ["name"] = "Supplier review - 2027" },
        "delete_assessment" => new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = Structure.Version(1), ["expected_dependant_count"] = AssessmentDependantCount()
        },
        "delete_assessment_run" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = RunAnswersVersion(), ["expected_dependant_count"] = RunDependantCount()
        },
        // M87: assessment 1's structure, each tool at the version get_assessment_structure hands out now — renamed; two
        // questions added to page 2, the second shown by the first; question 11 reworded; page 2 reordered; question 12
        // deleted (its two answers stated); an option added to question 10; option 101 renamed; and option 101 deleted.
        "update_assessment" => new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = Structure.Version(1), ["name"] = "Pentest - external (2027)"
        },
        "create_assessment_questions" => new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = Structure.Version(1),
            ["questions"] = new JsonArray(
                new JsonObject
                {
                    ["ref"] = "q1", ["text"] = "Was the report delivered?", ["page_number"] = 2,
                    ["options"] = new JsonArray(new JsonObject { ["text"] = "Sim" },
                        new JsonObject { ["text"] = "Não", ["risk_score"] = 5, ["risk_subject"] = "Report missing" })
                },
                new JsonObject
                {
                    ["text"] = "When was it delivered?", ["answer_type"] = "date", ["page_number"] = 2,
                    ["condition"] = new JsonObject { ["question_ref"] = "q1", ["operator"] = "equals", ["value"] = "Sim" }
                })
        },
        "update_assessment_question" => new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 11, ["version"] = Structure.Version(1),
            ["text"] = "Which scope did the pentest cover?"
        },
        "arrange_assessment_questions" => new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = Structure.Version(1),
            ["pages"] = new JsonArray(new JsonObject { ["page_number"] = 2, ["question_ids"] = new JsonArray(13, 12) })
        },
        "delete_assessment_question" => new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 12, ["version"] = Structure.Version(1), ["expected_answer_count"] = 2
        },
        "add_assessment_options" => new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 10, ["version"] = Structure.Version(1),
            ["options"] = new JsonArray(new JsonObject { ["text"] = "Parcial", ["risk_score"] = 4 })
        },
        "update_assessment_option" => new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 10, ["option_id"] = 101, ["version"] = Structure.Version(1),
            ["text"] = "Não realizado"
        },
        "delete_assessment_option" => new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 10, ["option_id"] = 101, ["version"] = Structure.Version(1),
            ["expected_answer_count"] = 1
        },
        // M89 (T576): risk 1 (no scope entity, associated with Payroll) filed under Billing; and its Payroll association removed.
        "set_risk_entity" => new JsonObject { ["risk_id"] = 1, ["version"] = RiskVersion(Risk), ["entity_id"] = 2 },
        "unlink_risk_from_entity" => new JsonObject { ["risk_id"] = 1, ["version"] = RiskVersion(Risk) },
        // M89 (T577): risk 1 linked to run 1 and to its answer to question 2; risk 2 (linked to both) unlinked from each.
        "link_risk_to_assessment_run" => new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1, ["risk_id"] = 1 },
        "unlink_risk_from_assessment_run" => new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1, ["risk_id"] = 2 },
        "link_risk_to_assessment_answer" => AnswerLinkArguments(1),
        "unlink_risk_from_assessment_answer" => AnswerLinkArguments(2),
        // M89 (T578): risk 1 linked to finding 1; risk 2, linked to it first, unlinked.
        "link_risk_to_finding" => new JsonObject { ["finding_id"] = 1, ["risk_id"] = 1 },
        "unlink_risk_from_finding" => FindingUnlinkArguments(),
        // T667: findings 1 and 2 verified, given to the other team, and noted; T668: risk 1 linked to both, risk 2 (linked to
        // both first) unlinked from both.
        "update_findings_status" => FindingBatch(
            (1, new JsonObject { ["status"] = "verified", ["justification"] = "Reproduced on web01" }),
            (2, new JsonObject { ["status"] = "verified" })),
        "update_findings_assignment" => FindingBatch((1, new JsonObject { ["fix_team_id"] = 3 }), (2, new JsonObject { ["fix_team_id"] = 2 })),
        "add_findings_note" => new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["finding_id"] = 1, ["note"] = "Patched in staging" },
                new JsonObject { ["finding_id"] = 2, ["note"] = "Certificate renewed" })
        },
        "link_risks_to_findings" => LinkBatch((1, 1), (2, 1)),
        "unlink_risks_from_findings" => FindingsUnlinkBatchArguments(),
        "link_dpia" => DpiaLinkArguments(),
        // M108: a document of the process, an evidence file of run 1, the signed-in user's timeline entry and flag 6, declared.
        "delete_entity_document" => DocumentDeletionArguments(),
        "delete_assessment_evidence" => EvidenceDeletionArguments(),
        "update_incident_timeline_entry" => new JsonObject
        {
            ["incident_id"] = 1, ["entry_id"] = 61, ["version"] = AgentVersions.TimelineEntry(TimelineEntryOf(61)),
            ["text"] = "Gateway rule added and tested"
        },
        "delete_incident_timeline_entry" => new JsonObject
        {
            ["incident_id"] = 1, ["entry_id"] = 61, ["version"] = AgentVersions.TimelineEntry(TimelineEntryOf(61)),
            ["expected_entry_count"] = Timelines[1].Count
        },
        "retract_risk_flag" => RetractArguments(RiskFlagCode.SystemicSinglePointOfFailure),
        // M102 to M106 (S80): the registers.
        _ => Register.ArgumentsFor(tool)
             ?? throw new Xunit.Sdk.XunitException($"No test arguments for edit tool '{tool}': add it to AgentEditFixtures.")
    };

    /// <summary>T634: a person's record under the Finance unit that nothing names — the one delete_person may remove.</summary>
    public const int SparePersonId = 95;

    /// <summary>M105: the data record the register fake catalogues, put on the map only by the tests that need its entity.</summary>
    public Entity PayrollRecords() => EntityMap.FirstOrDefault(e => e.Id == AgentRegisterFake.RecordEntityId)
                                      ?? AddEntity(AgentRegisterFake.RecordEntityId, "organizationData", "Payroll records", 4);

    public Entity SparePerson() => EntityMap.FirstOrDefault(e => e.Id == SparePersonId) ?? AddEntity(SparePersonId, "person", "Rui Costa", 4);

    /// <summary>T654: report 1 and the payroll records, put on the map first.</summary>
    private JsonObject DpiaLinkArguments()
    {
        PayrollRecords();
        return Register.ArgumentsFor("link_dpia")!;
    }

    /// <summary>T660: a document of process 5 — one attached first when there is none — with the process's count now.</summary>
    public JsonObject DocumentDeletionArguments()
    {
        var document = AttachedDocuments.FirstOrDefault(d => d.EntityId == 5) ?? AddDocument(71);
        return new JsonObject
        {
            ["entity_id"] = 5, ["document_id"] = document.Id, ["version"] = AgentVersions.EntityDocument(document),
            ["expected_document_count"] = AttachedDocuments.Count(d => d.EntityId == 5)
        };
    }

    /// <summary>T661: an evidence file of run 1's question 1 — one attached first when there is none — with the answer's count now.</summary>
    public JsonObject EvidenceDeletionArguments()
    {
        var file = RunEvidence.FirstOrDefault(e => e.QuestionId == 1) ?? AddEvidence(81);
        return new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["question_id"] = 1, ["evidence_id"] = file.Id,
            ["version"] = AgentVersions.AssessmentEvidence(1, file), ["expected_file_count"] = RunEvidence.Count(e => e.QuestionId == 1)
        };
    }

    /// <summary>T663: <paramref name="code"/> on risk 1, declared first when it is not.</summary>
    public JsonObject RetractArguments(RiskFlagCode code)
    {
        FlagsState(1);
        if (!FlagRows[1].Single(r => r.Code == code).Declared) Declare(code);
        return new JsonObject
        {
            ["risk_id"] = 1, ["flags_version"] = FlagsVersion(), ["flag"] = (int)code,
            ["reason"] = "A second site now takes over"
        };
    }

    /// <summary>T577: question 2 of run 1, answered first, and <paramref name="riskId"/>.</summary>
    public JsonObject AnswerLinkArguments(int riskId)
    {
        AnswerQuestionTwo();
        return new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1, ["question_id"] = 2, ["risk_id"] = riskId };
    }

    /// <summary>T578: risk 2, linked to finding 1 first.</summary>
    public JsonObject FindingUnlinkArguments()
    {
        LinkOpenRiskToTheFinding();
        return new JsonObject { ["finding_id"] = 1, ["risk_id"] = 2 };
    }

    /// <summary>T667: a batch item per (finding, fields), each with the version get_finding hands out now.</summary>
    public JsonObject FindingBatch(params (int FindingId, JsonObject Fields)[] items)
    {
        var array = new JsonArray();
        foreach (var (findingId, fields) in items)
        {
            var item = new JsonObject { ["finding_id"] = findingId, ["version"] = AgentVersions.Finding(FindingOf(findingId)) };
            foreach (var (name, value) in fields) item[name] = value?.DeepClone();
            array.Add(item);
        }
        return new JsonObject { ["items"] = array };
    }

    /// <summary>T668: the (finding, risk) pairs, in order.</summary>
    public static JsonObject LinkBatch(params (int FindingId, int RiskId)[] pairs) => new()
    {
        ["links"] = new JsonArray(pairs.Select(p => (JsonNode)new JsonObject { ["finding_id"] = p.FindingId, ["risk_id"] = p.RiskId })
            .ToArray())
    };

    /// <summary>T668: risk 2 linked to findings 1 and 2 first, then unlinked from both.</summary>
    public JsonObject FindingsUnlinkBatchArguments()
    {
        LinkOpenRiskToTheFinding();
        if (SecondFinding.Risks.All(r => r.Id != OpenRisk.Id)) SecondFinding.Risks.Add(OpenRisk);
        return LinkBatch((1, 2), (2, 2));
    }

    public static TheoryData<string> AllTools()
    {
        var data = new TheoryData<string>();
        foreach (var tool in new AgentEditFixtures().Catalog()) data.Add(tool.Name);
        return data;
    }
}

/// <summary>The whole reviewed surface over fixtures: the M62 read tools and the M63 edit tools.</summary>
internal static class AgentAllTools
{
    public static IReadOnlyList<IAgentTool> Catalog(AgentEditFixtures? edits = null) =>
        new AgentReadFixtures().Catalog().Concat((edits ?? new AgentEditFixtures()).Catalog()).ToList();

    /// <summary>Valid arguments for any reviewed tool.</summary>
    public static JsonObject ArgumentsFor(string tool, AgentEditFixtures? edits = null) =>
        AgentReadToolArguments.Names.Contains(tool)
            ? AgentReadToolArguments.For(tool)
            : (edits ?? new AgentEditFixtures()).ArgumentsFor(tool);
}
