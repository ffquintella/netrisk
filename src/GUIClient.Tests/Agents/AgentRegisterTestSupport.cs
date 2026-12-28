using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Http;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using Model.AiGovernance;
using Model.DataCatalogue;
using Model.DecisionCycle;
using Model.Monitoring;
using Model.TailRisk;
using NSubstitute;
using Tools.Monitoring;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M102 (S80): the risk-level registers as the server holds them, behind the substituted workspace clients. Every read is a
/// fresh copy, every write is recorded and changes the rows as the server does — an indicator evaluated by the same rule, a
/// breach that raises triggers, an archive an event reopens — so a tool's fresh reads and read-backs see what landed.
/// </summary>
internal sealed partial class AgentRegisterFake
{
    public const string ReasonText = "Reported by the internal audit last quarter.";

    private readonly Func<int, Risk> _riskOf;
    private readonly Func<Risk, string> _versionOf;
    private readonly List<(string Call, string? Agent)> _scopes;
    private DateTime _clock = new(2026, 2, 10, 12, 0, 0, DateTimeKind.Utc);
    private int _nextId = 50;

    public ITailRiskService TailRisk { get; } = Substitute.For<ITailRiskService>();
    public IMonitoringService Monitoring { get; } = Substitute.For<IMonitoringService>();
    public IDecisionCycleService DecisionCycle { get; } = Substitute.For<IDecisionCycleService>();

    public AgentWorkspaceServices Services() => new(Substitute.For<ITreatmentEconomicsService>(), TailRisk, Monitoring, DecisionCycle,
        ThirdParties, DataCatalogue, AiModels);

    /// <summary>Risks 1 and 2, declared to move together at 0.4.</summary>
    public List<RiskCorrelationDto> Correlations { get; } = new()
    {
        new()
        {
            Id = 1, RiskAId = 1, RiskBId = 2, Coefficient = 0.4m, Rationale = "Same payroll supplier " + AgentReadFixtures.Vault,
            CreatedAt = Day(5)
        }
    };

    /// <summary>
    /// Indicator 1: higher is worse, tolerance 10, readings 6 and 7, governs risk 1. Indicator 2: the same shape, but its last
    /// reading (12) is beyond the tolerance, governs risk 2, and its breach is event 2.
    /// </summary>
    public List<KriDetailDto> Kris { get; } = new() { Kri(1, "Phishing click rate", 1, 6, 7), Kri(2, "Failed payroll logins", 2, 6, 12) };

    /// <summary>Event 1: a declared new regulation, already asked of risk 1. Event 2: indicator 2's breach, asked of risk 2.</summary>
    public List<ReassessmentEventDto> Events { get; } = new()
    {
        new()
        {
            Id = 1, TriggerType = ReassessmentTriggerType.NewRegulation, Origin = ReassessmentEventOrigin.Declared,
            Title = "Breach notification rule", Description = "Notice in 72 hours " + AgentReadFixtures.Vault, OccurredAt = Day(8),
            Triggers = new() { new() { Id = 1, EventId = 1, RiskId = 1, TriggerType = ReassessmentTriggerType.NewRegulation } }
        },
        new()
        {
            Id = 2, TriggerType = ReassessmentTriggerType.NewDataOrKriBreach, Origin = ReassessmentEventOrigin.KriBreach,
            Title = "Failed payroll logins beyond tolerance", OccurredAt = Day(20), KriId = 2, KriReadingId = 22,
            Triggers = new() { new() { Id = 2, EventId = 2, RiskId = 2, TriggerType = ReassessmentTriggerType.NewDataOrKriBreach } }
        }
    };

    /// <summary>Closed risk 3 is archived, watching a new regulation; it was in review when it was archived.</summary>
    public List<RiskArchiveDto> Archives { get; } = new()
    {
        new()
        {
            Id = 1, RiskId = 3, Status = RiskArchiveStatus.Archived, State = RiskArchiveState.Live,
            Justification = "Out of scope " + AgentReadFixtures.Vault, PreviousStatus = "Mgmt Reviewed", ArchivedAt = Day(6),
            NextReviewDueAt = Day(6).AddMonths(3),
            Conditions = new() { new() { TriggerType = ReassessmentTriggerType.NewRegulation, Description = "A new privacy rule" } }
        }
    };

    /// <summary>Incident 1, filed under Payroll, not compared with the register yet.</summary>
    public BacktestIncidentDto Backtest { get; } = new()
    {
        IncidentId = 1, IncidentName = "2026-7", Kind = IncidentKind.Incident, EntityId = 1, OccurredAt = Day(15),
        Outcome = BacktestOutcome.NotAssessed
    };

    /// <summary>M103: committee 1, the whole organization's, deciding with two approvals; Ana Lima (4) sits on it.</summary>
    public List<RiskCommitteeDto> Committees { get; } = new()
    {
        new()
        {
            Id = 1, Name = "Payroll risk committee", Mandate = "Constituted by the board " + AgentReadFixtures.Vault,
            RequiredApprovals = 2, CreatedAt = Day(1), Members = new() { new() { UserId = 4, Name = "Ana Lima", AddedAt = Day(1) } }
        }
    };

    /// <summary>M103: what the committees decide; none is open unless a test opens one (<see cref="OpenDecision"/>).</summary>
    public List<RiskCommitteeDecisionDto> Decisions { get; } = new();

    public const string VoteComment = "I approve since the supplier leaves in March.";

    /// <summary>A decision open before a committee, with one vote cast, which no tool may read out or add to.</summary>
    public void OpenDecision(int id, int riskId, int committeeId = 1) => Decisions.Add(new RiskCommitteeDecisionDto
    {
        Id = id, CommitteeId = committeeId, RiskId = riskId, Status = RiskCommitteeDecisionStatus.Open, RequiredApprovals = 2,
        Name = "Accept until the migration", BusinessJustification = "The supplier leaves.", OpenedAt = Day(20), Approvals = 1,
        EligibleVoters = 2, Votes = new() { new() { VoterId = 4, VoterName = "Ana Lima", Choice = RiskCommitteeVoteChoice.Approve, Comment = VoteComment } }
    });

    /// <summary>What landed, in order: "SAVE correlation 1-2 0.6", "RETIRE kri 1"...</summary>
    public List<string> Writes { get; } = new();

    /// <summary>The write is refused with it, nothing stored; and the write lands, but its answer is lost with it.</summary>
    public Exception? Refusal { get; set; }
    public Exception? LostAnswer { get; set; }

    /// <summary>Everything the last write sent, for the fields the rows do not keep.</summary>
    public object? LastRequest { get; private set; }

    /// <summary>T354, Track 2: the entity the server files a new indicator with none under (the user's only claim), or none.</summary>
    public int? FileNewItemsUnder { get; set; }

    /// <param name="riskOf">The register's risk with an id, the row the server holds.</param>
    /// <param name="versionOf">Its version as get_risk hands it out now.</param>
    /// <param name="scopes">Where each attempted write is recorded, with the agent header it carried.</param>
    public AgentRegisterFake(Func<int, Risk> riskOf, Func<Risk, string> versionOf, List<(string Call, string? Agent)> scopes)
    {
        (_riskOf, _versionOf, _scopes) = (riskOf, versionOf, scopes);

        TailRisk.GetCorrelationsAsync(Arg.Any<int?>()).Returns(c => Task.FromResult(Correlations
            .Where(x => c.Arg<int?>() is not { } risk || x.RiskAId == risk || x.RiskBId == risk).Select(Copy).ToList()));
        TailRisk.SaveCorrelationAsync(Arg.Any<RiskCorrelationRequest>()).Returns(c =>
        {
            var r = c.Arg<RiskCorrelationRequest>();
            return Write(nameof(ITailRiskService.SaveCorrelationAsync), r, $"SAVE correlation {r.RiskAId}-{r.RiskBId}", () =>
            {
                var row = Correlations.FirstOrDefault(x => x.RiskAId == r.RiskAId && x.RiskBId == r.RiskBId);
                if (row is null) Correlations.Add(row = new RiskCorrelationDto { Id = _nextId++, RiskAId = r.RiskAId!.Value, RiskBId = r.RiskBId!.Value, CreatedAt = Now() });
                else row.UpdatedAt = Now();
                row.Coefficient = r.Coefficient!.Value;
                row.Rationale = r.Rationale!;
                return Copy(row);
            });
        });
        TailRisk.DeleteCorrelationAsync(Arg.Any<int>()).Returns(c => Write(nameof(ITailRiskService.DeleteCorrelationAsync), null,
            $"DELETE correlation {c.Arg<int>()}", () => Correlations.RemoveAll(x => x.Id == c.Arg<int>())));

        Monitoring.GetKrisAsync(Arg.Any<bool>()).Returns(c => Task.FromResult(Kris
            .Where(k => c.Arg<bool>() || k.RetiredAt is null).Select(k => (KriDto)Read(k)).ToList()));
        Monitoring.GetKriAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Read(KriOf(c.Arg<int>()))));
        Monitoring.CreateKriAsync(Arg.Any<KriRequest>()).Returns(c =>
        {
            var r = c.Arg<KriRequest>();
            return Write<KriDto>(nameof(IMonitoringService.CreateKriAsync), r, "CREATE kri", () =>
            {
                var kri = new KriDetailDto { Id = _nextId++, CreatedAt = Now() };
                Kris.Add(Define(kri, r));
                kri.EntityId ??= FileNewItemsUnder;
                return Read(kri);
            });
        });
        Monitoring.UpdateKriAsync(Arg.Any<int>(), Arg.Any<KriRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<KriRequest>());
            return Write<KriDto>(nameof(IMonitoringService.UpdateKriAsync), r, $"UPDATE kri {id}", () =>
            {
                var kri = Define(KriOf(id), r);
                kri.UpdatedAt = Now();
                return Evaluate(kri);
            });
        });
        Monitoring.RetireKriAsync(Arg.Any<int>()).Returns(c => Write<KriDto>(nameof(IMonitoringService.RetireKriAsync), null,
            $"RETIRE kri {c.Arg<int>()}", () =>
            {
                var kri = KriOf(c.Arg<int>());
                kri.RetiredAt = kri.UpdatedAt = Now();
                kri.OpenBreachEventId = null;
                return Read(kri);
            }));
        Monitoring.RecordReadingAsync(Arg.Any<int>(), Arg.Any<KriReadingRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<KriReadingRequest>());
            return Write(nameof(IMonitoringService.RecordReadingAsync), r, $"RECORD kri {id}", () =>
            {
                KriOf(id).Readings.Add(new KriReadingDto
                {
                    Id = _nextId++, KriId = id, Value = r.Value!.Value, ObservedAt = r.ObservedAt!.Value, Note = r.Note, CreatedAt = Now()
                });
                return Evaluate(KriOf(id));
            });
        });
        Monitoring.VoidReadingAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<KriReadingVoidRequest>()).Returns(c =>
        {
            var (id, reading, r) = ((int)c[0], (int)c[1], c.Arg<KriReadingVoidRequest>());
            return Write(nameof(IMonitoringService.VoidReadingAsync), r, $"VOID kri {id} reading {reading}", () =>
            {
                var row = KriOf(id).Readings.Single(x => x.Id == reading);
                (row.VoidedAt, row.VoidReason) = (Now(), r.Reason);
                return Evaluate(KriOf(id));
            });
        });
        Monitoring.LinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, risk) = ((int)c[0], (int)c[1]);
            return Write(nameof(IMonitoringService.LinkRiskAsync), null, $"LINK kri {id} risk {risk}", () =>
            {
                KriOf(id).Risks.Add(new KriLinkedRiskDto { RiskId = risk, LinkedAt = Now() });
                return Evaluate(KriOf(id));
            });
        });
        Monitoring.UnlinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, risk) = ((int)c[0], (int)c[1]);
            return Write(nameof(IMonitoringService.UnlinkRiskAsync), null, $"UNLINK kri {id} risk {risk}",
                () => KriOf(id).Risks.RemoveAll(x => x.RiskId == risk));
        });
        Monitoring.GetEventsAsync(Arg.Any<ReassessmentTriggerType?>(), Arg.Any<int?>()).Returns(_ => Task.FromResult(Events
            .OrderByDescending(e => e.Id).Select(Copy).ToList()));
        Monitoring.DeclareEventAsync(Arg.Any<ReassessmentEventRequest>()).Returns(c =>
        {
            var r = c.Arg<ReassessmentEventRequest>();
            return Write(nameof(IMonitoringService.DeclareEventAsync), r, "DECLARE event " + string.Join(",", r.RiskIds!), () =>
            {
                var row = new ReassessmentEventDto
                {
                    Id = _nextId++, TriggerType = r.Type!.Value, Origin = ReassessmentEventOrigin.Declared, Title = r.Title!,
                    Description = r.Description, OccurredAt = r.OccurredAt!.Value, IncidentId = r.IncidentId
                };
                Events.Add(row);
                return Copy(Raise(row, r.RiskIds!));
            });
        });
        Monitoring.AddEventRisksAsync(Arg.Any<int>(), Arg.Any<ReassessmentRisksRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<ReassessmentRisksRequest>());
            return Write(nameof(IMonitoringService.AddEventRisksAsync), r, $"APPLY event {id} risks " + string.Join(",", r.RiskIds!),
                () => Copy(Raise(Events.Single(e => e.Id == id), r.RiskIds!)));
        });

        DecisionCycle.GetArchivesAsync(Arg.Any<bool>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Archives
            .Where(a => (bool)c[1] || a.State == RiskArchiveState.Live).Select(Copy).ToList()));
        DecisionCycle.GetRiskArchivesAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Archives
            .Where(a => a.RiskId == c.Arg<int>()).Select(Copy).ToList()));
        DecisionCycle.ArchiveAsync(Arg.Any<int>(), Arg.Any<RiskArchiveRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<RiskArchiveRequest>());
            return Write(nameof(IDecisionCycleService.ArchiveAsync), r, $"ARCHIVE risk {id}", () =>
            {
                var risk = _riskOf(id);
                var row = new RiskArchiveDto
                {
                    Id = _nextId++, RiskId = id, Status = RiskArchiveStatus.Archived, State = RiskArchiveState.Live,
                    Justification = r.Justification!, PreviousStatus = risk.Status, ArchivedAt = Now(),
                    NextReviewDueAt = _clock.AddMonths(3),
                    Conditions = r.Conditions!.Select(x => new RiskArchiveConditionDto { TriggerType = x.TriggerType!.Value, Description = x.Description }).ToList()
                };
                Archives.Add(row);
                (risk.Status, risk.CloseId, risk.LastUpdate) = ("Closed", _nextId++, _clock);
                return Copy(row);
            });
        });
        DecisionCycle.ReopenArchiveAsync(Arg.Any<int>(), Arg.Any<RiskArchiveReopenRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<RiskArchiveReopenRequest>());
            return Write(nameof(IDecisionCycleService.ReopenArchiveAsync), r, $"REOPEN risk {id}", () => Copy(Reopen(id, r.Reason!)));
        });

        DecisionCycle.GetIncidentBacktestAsync(Arg.Any<int>()).Returns(c => c.Arg<int>() == 1
            ? Task.FromResult(Copy(Backtest))
            : throw new Model.Exceptions.DataNotFoundException("incident", c.Arg<int>().ToString()));
        DecisionCycle.AssessIncidentAsync(Arg.Any<int>(), Arg.Any<BacktestAssessmentRequest>()).Returns(c =>
        {
            var r = c.Arg<BacktestAssessmentRequest>();
            return Write(nameof(IDecisionCycleService.AssessIncidentAsync), r, $"ASSESS incident {c.Arg<int>()}", () =>
            {
                Backtest.Risks = r.RiskIds!.Select(id => new BacktestRiskDto { RiskId = id, RegisteredAt = Day(1) }).ToList();
                Backtest.Outcome = Backtest.Risks.Count == 0 ? BacktestOutcome.NotForeseen : BacktestOutcome.ForeseenTreated;
                (Backtest.Note, Backtest.AssessedAt, Backtest.AssessedById) = (r.Note, Now(), AgentRig.UserId);
                return Copy(Backtest);
            });
        });

        // M103: /RiskCommittees, as RiskCommitteesService answers it. Voting, opening and withdrawing are left unanswered: no
        // tool reaches them (TestNoCommitteeToolVotesOrOpensOrWithdrawsADecision).
        DecisionCycle.GetCommitteesAsync(Arg.Any<bool>()).Returns(c => Task.FromResult(Committees
            .Where(x => c.Arg<bool>() || x.RetiredAt is null).Select(Copy).ToList()));
        DecisionCycle.GetCommitteeAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Copy(CommitteeOf(c.Arg<int>()))));
        DecisionCycle.GetCommitteeDecisionsAsync(Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Decisions
            .Where(d => ((int?)c[0] is not { } committee || d.CommitteeId == committee) && ((int?)c[1] is not { } risk || d.RiskId == risk)
                        && (!(bool)c[2] || d.Status == RiskCommitteeDecisionStatus.Open)).Select(Copy).ToList()));
        DecisionCycle.CreateCommitteeAsync(Arg.Any<RiskCommitteeRequest>()).Returns(c =>
        {
            var r = c.Arg<RiskCommitteeRequest>();
            return Write(nameof(IDecisionCycleService.CreateCommitteeAsync), r, "CREATE committee", () =>
            {
                var row = Define(new RiskCommitteeDto { Id = _nextId++, CreatedAt = Now() }, r);
                row.EntityId ??= FileNewItemsUnder;
                Committees.Add(row);
                return Copy(row);
            });
        });
        DecisionCycle.UpdateCommitteeAsync(Arg.Any<int>(), Arg.Any<RiskCommitteeRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<RiskCommitteeRequest>());
            return Write(nameof(IDecisionCycleService.UpdateCommitteeAsync), r, $"UPDATE committee {id}", () =>
            {
                var row = Define(CommitteeOf(id), r);
                row.UpdatedAt = Now();
                return Copy(row);
            });
        });
        DecisionCycle.RetireCommitteeAsync(Arg.Any<int>()).Returns(c =>
        {
            var id = c.Arg<int>();
            return Write(nameof(IDecisionCycleService.RetireCommitteeAsync), null, $"RETIRE committee {id}", () =>
            {
                var row = CommitteeOf(id);
                row.RetiredAt = row.UpdatedAt = Now();
                foreach (var open in Decisions.Where(d => d.CommitteeId == id && d.Status == RiskCommitteeDecisionStatus.Open))
                    (open.Status, open.ClosedAt, open.WithdrawalReason) = (RiskCommitteeDecisionStatus.Withdrawn, _clock, "The committee was retired.");
                return Copy(row);
            });
        });
        DecisionCycle.AddCommitteeMemberAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, user) = ((int)c[0], (int)c[1]);
            return Write(nameof(IDecisionCycleService.AddCommitteeMemberAsync), null, $"ADD committee {id} member {user}", () =>
            {
                var row = CommitteeOf(id);
                if (row.Members.All(m => m.UserId != user)) row.Members.Add(new RiskCommitteeMemberDto { UserId = user, Name = "User " + user, AddedAt = Now() });
                return Copy(row);
            });
        });
        DecisionCycle.RemoveCommitteeMemberAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, user) = ((int)c[0], (int)c[1]);
            return Write(nameof(IDecisionCycleService.RemoveCommitteeMemberAsync), null, $"REMOVE committee {id} member {user}",
                () => CommitteeOf(id).Members.RemoveAll(m => m.UserId == user));
        });
        ServeThirdParties();
        ServeDataCatalogue();
        ServeAiModels();
    }

    /// <summary>The committee the server holds.</summary>
    public RiskCommitteeDto CommitteeOf(int id) =>
        Committees.FirstOrDefault(c => c.Id == id) ?? throw new Model.Exceptions.DataNotFoundException("risk_committees", id.ToString());

    private static RiskCommitteeDto Define(RiskCommitteeDto row, RiskCommitteeRequest r)
    {
        (row.Name, row.Mandate, row.EntityId, row.RequiredApprovals) = (r.Name!, r.Mandate, r.EntityId, r.RequiredApprovals!.Value);
        return row;
    }

    // ---- the rows ------------------------------------------------------------------------------------------------------

    public static DateTime Day(int day) => new(2026, 1, day, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>The indicator the server holds; reading ids are 10 × its id plus 1, 2...</summary>
    public KriDetailDto KriOf(int id) =>
        Kris.FirstOrDefault(k => k.Id == id) ?? throw new Model.Exceptions.DataNotFoundException("kri", id.ToString());

    private static KriDetailDto Kri(int id, string name, int riskId, params decimal[] readings) => new()
    {
        Id = id, Name = name, Description = "Counted monthly " + AgentReadFixtures.Vault, Category = KriCategory.Other,
        Source = "Mail gateway report", Unit = "%", Direction = KriDirection.HigherIsWorse, ToleranceThreshold = 10, WarningThreshold = 8,
        ToleranceRationale = "Set by the risk committee", MaxReadingAgeDays = 31, OwnerId = 4, CreatedAt = Day(1),
        OpenBreachEventId = readings[^1] > 10 ? 2 : null,
        Readings = readings.Select((v, i) => new KriReadingDto
        {
            Id = 10 * id + i + 1, KriId = id, Value = v, ObservedAt = Day(10 * (i + 1)), CreatedAt = Day(10 * (i + 1)),
            Note = "Report " + AgentReadFixtures.Vault
        }).ToList(),
        Risks = new() { new() { RiskId = riskId, LinkedAt = Day(2) } }
    };

    public string KriVersion(int id = 1) => AgentVersions.Kri(KriOf(id));
    public string CommitteeVersion(int id = 1) => AgentVersions.Committee(CommitteeOf(id));
    public string EventVersion(int id = 1) => AgentVersions.ReassessmentEvent(Events.Single(e => e.Id == id));
    public string ArchiveVersion(int riskId = 3) =>
        AgentVersions.RiskArchive(Archives.Single(a => a.RiskId == riskId && a.State == RiskArchiveState.Live));

    /// <summary>A minimal valid change for each M102 to M106 tool, with the version its read tool would hand out now.</summary>
    public JsonObject? ArgumentsFor(string tool) => tool switch
    {
        "save_risk_correlation" => new JsonObject
        {
            ["risk_a_id"] = 2, ["risk_b_id"] = 1, ["version"] = AgentVersions.RiskCorrelation(Correlations[0]), ["coefficient"] = 0.6
        },
        "delete_risk_correlation" => new JsonObject
        {
            ["correlation_id"] = 1, ["version"] = AgentVersions.RiskCorrelation(Correlations[0]), ["expected_dependant_count"] = 2
        },
        "create_kri" => new JsonObject
        {
            ["name"] = "Unpatched servers", ["category"] = "other", ["source"] = "Patch report", ["unit"] = "servers",
            ["direction"] = "higher_is_worse", ["tolerance_threshold"] = 5, ["tolerance_rationale"] = "Set by the risk committee"
        },
        "update_kri" => new JsonObject { ["kri_id"] = 1, ["version"] = KriVersion(), ["source"] = "Awareness platform" },
        "retire_kri" => new JsonObject { ["kri_id"] = 1, ["version"] = KriVersion(), ["expected_dependant_count"] = 1 },
        "record_kri_reading" => new JsonObject
        {
            ["kri_id"] = 1, ["version"] = KriVersion(), ["value"] = 5.5, ["observed_at"] = "2026-01-25", ["note"] = "January campaign"
        },
        "void_kri_reading" => new JsonObject { ["kri_id"] = 1, ["reading_id"] = 11, ["version"] = KriVersion(), ["reason"] = ReasonText },
        "link_kri_risk" => new JsonObject { ["kri_id"] = 1, ["risk_id"] = 2 },
        "unlink_kri_risk" => new JsonObject { ["kri_id"] = 1, ["risk_id"] = 1 },
        "declare_reassessment_event" => new JsonObject
        {
            ["trigger_type"] = "architecture_or_technology_change", ["title"] = "Payroll moved to a new platform",
            ["occurred_at"] = "2026-01-25", ["risk_ids"] = new JsonArray(1, 2), ["description"] = "The old servers are gone."
        },
        "add_reassessment_event_risks" => new JsonObject
        {
            ["event_id"] = 1, ["version"] = EventVersion(), ["risk_ids"] = new JsonArray(2)
        },
        "assess_incident_backtest" => new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.IncidentBacktest(Backtest), ["risk_ids"] = new JsonArray(2),
            ["note"] = "Same fraud pattern"
        },
        "archive_risk" => new JsonObject
        {
            ["risk_id"] = 1, ["version"] = _versionOf(_riskOf(1)), ["close_reason_id"] = 2, ["justification"] = ReasonText,
            ["conditions"] = new JsonArray(new JsonObject { ["trigger_type"] = "new_regulation", ["description"] = "A stricter privacy rule" })
        },
        "reopen_risk_archive" => new JsonObject
        {
            ["risk_id"] = Archives[0].RiskId, ["version"] = ArchiveVersion(Archives[0].RiskId), ["reason"] = ReasonText
        },
        "create_committee" => new JsonObject { ["name"] = "Supplier risk committee", ["required_approvals"] = 3 },
        "update_committee" => new JsonObject
        {
            ["committee_id"] = 1, ["version"] = CommitteeVersion(), ["mandate"] = "Accepts the risks of the payroll systems."
        },
        "retire_committee" => new JsonObject { ["committee_id"] = 1, ["version"] = CommitteeVersion(), ["expected_dependant_count"] = 1 },
        "add_committee_member" => new JsonObject { ["committee_id"] = 1, ["user_id"] = 5, ["version"] = CommitteeVersion() },
        "remove_committee_member" => new JsonObject { ["committee_id"] = 1, ["user_id"] = 4, ["version"] = CommitteeVersion() },
        _ => ThirdPartyArguments(tool) ?? DataCatalogueArguments(tool) ?? AiModelArguments(tool)
    };

    /// <summary>What another user changes on each item while the dialog is open; false for a tool of another milestone.</summary>
    public bool SomeoneElseChanges(string tool)
    {
        switch (tool)
        {
            case "save_risk_correlation" or "delete_risk_correlation": Correlations[0].Coefficient = 0.9m; return true;
            case "create_kri":
                Kris.Add(new KriDetailDto { Id = 90, Name = "Unpatched servers", CreatedAt = Day(25) });
                return true;
            // A reading recorded meanwhile is not in the indicator's version, yet it decides what the write does.
            case "update_kri" or "record_kri_reading" or "void_kri_reading":
                KriOf(1).Readings.Add(new KriReadingDto { Id = 91, KriId = 1, Value = 9, ObservedAt = Day(28) });
                return true;
            case "retire_kri" or "link_kri_risk" or "unlink_kri_risk": KriOf(1).Name = "Renamed by someone else"; return true;
            case "declare_reassessment_event": _riskOf(2).Status = "Mitigation Planned"; return true;
            case "add_reassessment_event_risks":
                Events[0].Triggers.Add(new ReassessmentTriggerDto { Id = 92, EventId = 1, RiskId = 2 });
                return true;
            case "assess_incident_backtest": Backtest.Note = "Assessed by someone else"; return true;
            case "archive_risk": _riskOf(1).Status = "Mitigation Planned"; return true;
            case "reopen_risk_archive": Archives[0].LastReviewedAt = Day(28); return true;
            case "create_committee":
                Committees.Add(new RiskCommitteeDto { Id = 93, Name = "Supplier risk committee", RequiredApprovals = 2, CreatedAt = Day(25) });
                return true;
            case "update_committee": CommitteeOf(1).RequiredApprovals = 4; return true;
            // A decision submitted meanwhile is not in the committee's version, yet the retirement would withdraw it.
            case "retire_committee" or "add_committee_member": OpenDecision(94, 1); return true;
            case "remove_committee_member":
                CommitteeOf(1).Members.Add(new RiskCommitteeMemberDto { UserId = 5, Name = "Bruno Reis", AddedAt = Day(28) });
                return true;
            default: return SomeoneElseChangesAThirdParty(tool) || SomeoneElseChangesTheDataCatalogue(tool) || SomeoneElseChangesAnAiModel(tool);
        }
    }

    // ---- what the server does ------------------------------------------------------------------------------------------

    private DateTime Now() => _clock = _clock.AddMinutes(1);

    // Every read is the server's own copy, over the wire: the tools never share a row with it.
    private static T Copy<T>(T row) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(row))!;

    private Task<T> Write<T>(string call, object? request, string what, Func<T> apply)
    {
        _scopes.Add((call, AgentCallContext.Current));
        LastRequest = request;
        if (Refusal is { } refusal) return Task.FromException<T>(refusal);
        var answer = apply();
        Writes.Add(what);
        return LostAnswer is { } lost ? Task.FromException<T>(lost) : Task.FromResult(answer);
    }

    private KriDetailDto Read(KriDetailDto kri)
    {
        var copy = Copy(kri);
        copy.Status = Status(kri);
        copy.LinkedRisks = kri.Risks.Count;
        return copy;
    }

    private static KriStatusDto Status(KriDetailDto kri) => KriEvaluator.Evaluate(
        new KriThresholds(kri.Direction, kri.ToleranceThreshold, kri.WarningThreshold, kri.MaxReadingAgeDays, kri.RetiredAt is not null),
        kri.Readings.Select(r => new KriObservation(r.Id, r.Value, r.ObservedAt, r.VoidedAt is not null, r.CreatedAt)), DateTime.UtcNow);

    private static KriDetailDto Define(KriDetailDto kri, KriRequest r)
    {
        (kri.Name, kri.Description, kri.Category, kri.Source, kri.Unit) = (r.Name!, r.Description, r.Category!.Value, r.Source!, r.Unit!);
        (kri.Direction, kri.ToleranceThreshold, kri.WarningThreshold) = (r.Direction!.Value, r.ToleranceThreshold!.Value, r.WarningThreshold);
        (kri.ToleranceRationale, kri.MaxReadingAgeDays, kri.OwnerId, kri.EntityId) = (r.ToleranceRationale!, r.MaxReadingAgeDays!.Value, r.OwnerId, r.EntityId);
        return kri;
    }

    /// <summary>MonitoringService's evaluation: a breach opens one event and reaches every governed risk; within tolerance ends it.</summary>
    private KriDetailDto Evaluate(KriDetailDto kri)
    {
        var breached = Status(kri).LastReadingBreached;
        if (breached && kri.OpenBreachEventId is null)
        {
            Events.Add(new ReassessmentEventDto
            {
                Id = _nextId, TriggerType = ReassessmentTriggerType.NewDataOrKriBreach, Origin = ReassessmentEventOrigin.KriBreach,
                Title = kri.Name + " beyond tolerance", OccurredAt = _clock, KriId = kri.Id
            });
            kri.OpenBreachEventId = _nextId++;
        }
        if (!breached) kri.OpenBreachEventId = null;
        if (kri.OpenBreachEventId is { } open) Raise(Events.Single(e => e.Id == open), kri.Risks.Select(r => r.RiskId));
        return Read(kri);
    }

    private ReassessmentEventDto Raise(ReassessmentEventDto row, IEnumerable<int> riskIds)
    {
        foreach (var risk in riskIds.Where(id => row.Triggers.All(t => t.RiskId != id)).Select(_riskOf).ToList())
        {
            var live = Archives.FirstOrDefault(a => a.RiskId == risk.Id && a.State == RiskArchiveState.Live);
            if (risk.Status == "Closed" && live?.Conditions.Any(c => c.TriggerType == row.TriggerType) != true) continue;
            if (risk.Status == "Closed") Reopen(risk.Id, "Event " + row.Id);
            risk.ReviewRequested = true;
            row.Triggers.Add(new ReassessmentTriggerDto { Id = _nextId++, EventId = row.Id, RiskId = risk.Id, TriggerType = row.TriggerType });
        }
        return row;
    }

    private RiskArchiveDto Reopen(int riskId, string reason)
    {
        var row = Archives.Single(a => a.RiskId == riskId && a.State == RiskArchiveState.Live);
        (row.State, row.Status, row.ReopenedAt, row.ReopenReason) = (RiskArchiveState.Reopened, RiskArchiveStatus.Reopened, Now(), reason);
        var risk = _riskOf(riskId);
        (risk.Status, risk.CloseId, risk.ReviewRequested, risk.LastUpdate) = (row.PreviousStatus, null, true, _clock);
        return row;
    }
}
