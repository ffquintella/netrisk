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

    public List<Team> Teams { get; } = new() { new Team { Value = 2, Name = "Blue" }, new Team { Value = 3, Name = "Red" } };

    public Incident Incident { get; } = new()
    {
        Id = 1, Name = "2026-7", Description = "Phishing wave", Impact = "Low", LastUpdate = new DateTime(2026, 4, 2)
    };

    public AssessmentRun Run { get; } = new() { Id = 1, AssessmentId = 1, EntityId = 1, Status = 1, Comments = "Old comment" };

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
        EntitiesProperties = new List<EntitiesProperty> { new() { Id = 30, Type = "name", Name = "name-3", Value = "Ana" } }
    };

    public Host Host { get; } = new() { Id = 1, HostName = "web01", Ip = "10.0.0.1", Source = "scan", Comment = "old", Os = "Linux" };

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

    /// <summary>The plans this user can read. Id 8 exists but the server refuses it; any other id does not exist.</summary>
    public List<IncidentResponsePlan> PlansList { get; } = new()
    {
        new() { Id = 1, Name = "Ransomware playbook" }, new() { Id = 2, Name = "Payroll fraud playbook" }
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

    public AgentEditFixtures()
    {
        Risks.GetAllRisksAsync(Arg.Any<bool>()).Returns(_ =>
            Task.FromResult(new List<Risk> { Risk, OpenRisk, ClosedRisk }.Concat(CreatedRisks).ToList()));
        Risks.GetRiskCloseReasons().Returns(_ => CloseReasons.ToList());
        Risks.GetProbabilitiesAsync().Returns(_ => Task.FromResult<List<Likelihood>?>(Likelihoods.ToList()));
        Risks.GetImpactsAsync().Returns(_ => Task.FromResult<List<Impact>?>(Impacts.ToList()));
        Risks.GetRiskScore(Arg.Any<int>(), Arg.Any<int>()).Returns(c => c.ArgAt<int>(0) * c.ArgAt<int>(1) * 1.0f);
        Risks.GetRiskMgmtReviews(Arg.Any<int>()).Returns(_ => Reviews.ToList());
        Risks.When(r => r.CloseRisk(Arg.Any<Closure>())).Do(c => Closures.Add(c.Arg<Closure>()));
        Mitigations.GetByRiskIdAsync(Arg.Any<int>()).Returns(c => Task.FromResult(c.Arg<int>() == 1 ? Mitigation : null));
        // The strict read close_risk decides on: null only for "the risk has no mitigation" (404); a failed read throws.
        Mitigations.GetByRiskIdOrThrowAsync(Arg.Any<int>()).Returns(c => MitigationReadFailure is { } failure
            ? Task.FromException<Mitigation?>(failure)
            : Task.FromResult(c.Arg<int>() == 1 ? Mitigation : null));
        Users.GetAllAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Assignees.ToList()));
        RiskFlags.GetRiskFlagsAsync(Arg.Any<int>()).Returns(c => Task.FromResult(new Model.RiskFlags.RiskFlagsStateDto
        {
            RiskId = c.Arg<int>(), GateA = new Model.RiskFlags.GateAEvaluationDto { Holds = GateAHolds }
        }));
        Plans.GetByIdAsync(Arg.Any<int>(), Arg.Any<bool>()).Returns(c =>
        {
            var id = c.ArgAt<int>(0);
            if (id == 8) throw new System.Net.Http.HttpRequestException("Forbidden", null, System.Net.HttpStatusCode.Forbidden);
            return Task.FromResult(PlansList.FirstOrDefault(p => p.Id == id)
                                   ?? throw new System.Net.Http.HttpRequestException("Not found", null, System.Net.HttpStatusCode.NotFound));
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

        Findings.GetOneAsync(1).Returns(_ => Task.FromResult(Finding));
        Findings.UpdateLifecycleStatusAsync(1, Arg.Any<FindingStatus>(), Arg.Any<string?>(), Arg.Any<int?>())
            .Returns(call => Task.FromResult(new Vulnerability { Id = 1, Title = Finding.Title, LifecycleStatus = call.ArgAt<FindingStatus>(1) }));
        Findings.AddActionAsync(1, Arg.Any<int>(), Arg.Any<NrAction>()).Returns(call => Task.FromResult(call.ArgAt<NrAction>(2)));
        TeamsService.GetAllAsync().Returns(_ => Task.FromResult(Teams));

        Incidents.GetAllAsync().Returns(_ => Task.FromResult(new List<Incident> { Incident }.Concat(CreatedIncidents).ToList()));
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

        Assessments.GetAssessmentRuns(1).Returns(_ => new List<AssessmentRun> { Run });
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
        Assessments.CreateRunAnswer(1, Arg.Any<AssessmentRunsAnswerDto>()).Returns(call => call.ArgAt<AssessmentRunsAnswerDto>(1));
        // The run update "lands" — the read-back sees the new comments.
        Assessments.When(a => a.UpdateAssessmentRun(Arg.Any<AssessmentRunDto>()))
            .Do(call => Run.Comments = call.Arg<AssessmentRunDto>().Comments);

        Entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(new List<Entity> { Entity, Billing, Person }));
        Entities.SaveEntityAsync(Arg.Any<EntityDto>()).Returns(_ => Task.FromResult<Entity?>(Entity));

        Hosts.GetFilteredAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<string?>())
            .Returns(_ => (new List<Host> { Host }, 1));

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

    private static AttackTechniqueDto Copy(AttackTechniqueDto l) =>
        new() { Id = l.Id, TechniqueId = l.TechniqueId, TechniqueName = l.TechniqueName, CreatedAt = l.CreatedAt };

    public AgentEditServices Services() =>
        new(Risks, Findings, TeamsService, Incidents, Assessments, Entities, Hosts, Mitigations, Plans, Users, RiskFlags, Signals);

    public IReadOnlyList<IAgentTool> Catalog() => AgentEditToolCatalog.Create(Services());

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
        "comment_assessment_run" => new JsonObject
        {
            ["assessment_id"] = 1, ["run_id"] = 1, ["version"] = AgentVersions.AssessmentRun(Run), ["comments"] = "Reviewed"
        },
        "update_entity_fields" => new JsonObject
        {
            ["entity_id"] = 1, ["version"] = AgentVersions.Entity(Entity), ["description"] = "Runs the monthly payroll"
        },
        "update_host_fields" => new JsonObject { ["host_id"] = 1, ["version"] = AgentVersions.Host(Host), ["comment"] = "DMZ" },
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
        _ => throw new Xunit.Sdk.XunitException($"No test arguments for edit tool '{tool}': add it to AgentEditFixtures.")
    };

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
