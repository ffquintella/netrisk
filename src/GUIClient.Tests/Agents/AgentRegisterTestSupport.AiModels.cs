using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using Model.AiGovernance;
using Model.Exceptions;
using NSubstitute;
using Tools.AiGovernance;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M106 (S80): <c>/AiModels</c> as AiGovernanceService answers it — the whole record replaced on a PUT, a new version in use since
/// the save unless it says since when, a data use kept with its id where the list still names it, the human override rate
/// computed from the overrides on record, and a model evaluated by the same rule. Recording, voiding and reading an override are
/// left unanswered: no tool reaches them (T656, S80 O5).
/// </summary>
internal sealed partial class AgentRegisterFake
{
    public IAiGovernanceService AiModels { get; } = Substitute.For<IAiGovernanceService>();

    /// <summary>
    /// Model 1: Supplier A's, in production under Payroll since version 2.1, using the payroll records and involved in risk 1.
    /// Model 2: proposed, its data not declared, involved in no risk — the one that can be retired. Model 1's purpose and notes
    /// carry a vault reference, which no agent is shown and every save must carry through.
    /// </summary>
    public List<AiModelDto> Models { get; } = new()
    {
        new()
        {
            Id = 1, Name = "Payment screening model", Purpose = "Flags unusual payments " + AgentReadFixtures.Vault,
            Kind = AiModelKind.Classification, Source = AiModelSource.Vendor, ThirdPartyId = 1, ThirdPartyName = "Supplier A", Version = "2.1",
            VersionSince = Day(4), Status = AiModelStatus.Production, RiskTier = AiModelRiskTier.High, HumanOversight = AiHumanOversight.Sampled,
            OwnerId = 4, EntityId = 1, MaxEvaluationAgeDays = 365, DataDeclaredAt = Day(5), Notes = "Reviewed monthly " + AgentReadFixtures.Vault,
            CreatedAt = Day(1), Data = new() { new() { Id = 1, EntityId = RecordEntityId, Name = "Payroll records", Usage = AiModelDataUsage.Input } },
            Risks = new() { new() { RiskId = 1, Subject = "Ransomware on payroll", Note = "Screens the monthly run", CreatedAt = Day(6) } }
        },
        new()
        {
            Id = 2, Name = "Ticket triage model", Purpose = "Sorts support tickets", Kind = AiModelKind.Generative, Source = AiModelSource.InHouse,
            Version = "0.3", Status = AiModelStatus.Proposed, MaxEvaluationAgeDays = 90, CreatedAt = Day(2)
        }
    };

    /// <summary>Model 1's readings: accuracy and drift of the current version, and an accuracy of version 2.0, which no longer counts.</summary>
    public List<AiModelReadingDto> ModelReadings { get; } = new()
    {
        new()
        {
            Id = 11, ModelId = 1, Metric = AiModelMetric.Accuracy, Value = 0.93m, ModelVersion = "2.1", MeasuredAt = Day(10), SampleSize = 5000,
            Method = "Labelled sample " + AgentReadFixtures.Vault, EvidenceReference = "Report 7", CreatedAt = Day(10)
        },
        new() { Id = 12, ModelId = 1, Metric = AiModelMetric.Drift, Value = 0.05m, ModelVersion = "2.1", MeasuredAt = Day(12), CreatedAt = Day(12) },
        new() { Id = 13, ModelId = 1, Metric = AiModelMetric.Accuracy, Value = 0.88m, ModelVersion = "2.0", MeasuredAt = Day(2), CreatedAt = Day(2) }
    };

    /// <summary>When people decided against model 1's output: what the human override rate is computed from. No tool sees one.</summary>
    public List<DateTime> ModelOverrides { get; } = new() { Day(8), Day(9), Day(20) };

    /// <summary>The rows the server holds.</summary>
    public AiModelDto ModelOf(int id) => Models.FirstOrDefault(m => m.Id == id) ?? throw new DataNotFoundException("ai_models", id.ToString());
    public AiModelReadingDto ModelReadingOf(int id) => ModelReadings.Single(r => r.Id == id);

    public string AiModelVersion(int id = 1) => AgentVersions.AiModel(ModelOf(id));

    private void ServeAiModels()
    {
        AiModels.GetModelsAsync(Arg.Any<AiModelStatus?>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Models
            .Where(m => (c.Arg<AiModelStatus?>() is not { } status || m.Status == status) && ((bool)c[1] || m.Status != AiModelStatus.Retired))
            .Select(m => new AiModelSummaryDto
            {
                Id = m.Id, Name = m.Name, Kind = m.Kind, Source = m.Source, Version = m.Version, Status = m.Status, RiskTier = m.RiskTier,
                EntityId = m.EntityId, OwnerId = m.OwnerId, EvaluationState = Evaluated(m).Evaluation.State, LinkedRiskCount = m.Risks.Count
            }).ToList()));
        AiModels.GetModelAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Evaluated(ModelOf(c.Arg<int>()))));
        AiModels.GetReadingsAsync(Arg.Any<int>(), Arg.Any<AiModelMetric?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(ModelReadings
            .Where(r => r.ModelId == ModelOf((int)c[0]).Id && ((AiModelMetric?)c[1] is not { } metric || r.Metric == metric) &&
                        ((bool)c[2] || r.VoidedAt is null)).OrderByDescending(r => r.MeasuredAt).Select(Copy).ToList()));

        AiModels.CreateModelAsync(Arg.Any<AiModelRequest>()).Returns(c =>
        {
            var r = c.Arg<AiModelRequest>();
            return Write(nameof(IAiGovernanceService.CreateModelAsync), r, "CREATE ai model", () =>
            {
                var row = new AiModelDto { Id = _nextId++, CreatedAt = Now(), VersionSince = r.VersionSince, Version = r.Version! };
                Define(row, r).EntityId ??= FileNewItemsUnder;
                Models.Add(row);
                return Evaluated(row);
            });
        });
        AiModels.UpdateModelAsync(Arg.Any<int>(), Arg.Any<AiModelRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<AiModelRequest>());
            return Write(nameof(IAiGovernanceService.UpdateModelAsync), r, $"UPDATE ai model {id}", () =>
            {
                var row = Writable(id);
                // S53 D3: a new version starts now unless it says since when; the same one keeps its start.
                row.VersionSince = r.VersionSince ?? (r.Version == row.Version ? row.VersionSince : Now());
                Define(row, r).UpdatedAt = Now();
                return Evaluated(row);
            });
        });
        AiModels.RetireModelAsync(Arg.Any<int>(), Arg.Any<AiGovernanceReasonRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<AiGovernanceReasonRequest>());
            return Write(nameof(IAiGovernanceService.RetireModelAsync), r, $"RETIRE ai model {id}", () =>
            {
                var row = Writable(id);
                (row.Status, row.RetiredAt, row.RetireReason) = (AiModelStatus.Retired, Now(), r.Reason);
                return Evaluated(row);
            });
        });
        AiModels.SetDataAsync(Arg.Any<int>(), Arg.Any<AiModelDataRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<AiModelDataRequest>());
            return Write(nameof(IAiGovernanceService.SetDataAsync), r, $"DECLARE ai model {id} data", () =>
            {
                var row = Writable(id);
                row.Data = r.Data!.Select(d => row.Data.FirstOrDefault(old => old.EntityId == d.EntityId && old.Usage == d.Usage) ??
                    new AiModelDataLinkDto { Id = _nextId++, EntityId = d.EntityId!.Value, Name = "Entity " + d.EntityId, Usage = d.Usage!.Value }).ToList();
                row.DataDeclaredAt = row.UpdatedAt = Now();
                return Evaluated(row);
            });
        });

        AiModels.RecordReadingAsync(Arg.Any<int>(), Arg.Any<AiModelReadingRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<AiModelReadingRequest>());
            return Write(nameof(IAiGovernanceService.RecordReadingAsync), r, $"RECORD ai model {id}", () =>
            {
                var model = Writable(id);
                // S53 D8: the rate is never typed. It is what people recorded in the period over the outputs they reviewed.
                int? overridden = r.Metric == AiModelMetric.HumanOverrideRate ? ModelOverrides.Count(o => o >= r.PeriodStart && o < r.PeriodEnd) : null;
                var row = new AiModelReadingDto
                {
                    Id = _nextId++, ModelId = id, Metric = r.Metric!.Value, ModelVersion = model.Version, OverrideCount = overridden,
                    Value = overridden is { } count ? decimal.Round((decimal)count / r.SampleSize!.Value, AiGovernanceLimits.MetricValueScale) : r.Value!.Value,
                    MeasuredAt = overridden is null ? r.MeasuredAt!.Value : r.PeriodEnd!.Value, PeriodStart = r.PeriodStart, PeriodEnd = r.PeriodEnd,
                    SampleSize = r.SampleSize, Method = r.Method, EvidenceReference = r.EvidenceReference, RecordedById = AgentRig.UserId, CreatedAt = Now()
                };
                ModelReadings.Add(row);
                return Copy(row);
            });
        });
        AiModels.VoidReadingAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AiGovernanceReasonRequest>()).Returns(c =>
        {
            var (id, reading, r) = ((int)c[0], (int)c[1], c.Arg<AiGovernanceReasonRequest>());
            return Write(nameof(IAiGovernanceService.VoidReadingAsync), r, $"VOID ai model {id} reading {reading}", () =>
            {
                var row = ModelReadings.Single(x => x.ModelId == Writable(id).Id && x.Id == reading);
                (row.VoidedAt, row.VoidReason) = (Now(), r.Reason);
                return Copy(row);
            });
        });

        AiModels.LinkRiskAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<AiModelRiskLinkRequest?>()).Returns(c =>
        {
            var (id, risk, r) = ((int)c[0], (int)c[1], c.Arg<AiModelRiskLinkRequest?>());
            return Write(nameof(IAiGovernanceService.LinkRiskAsync), r, $"LINK ai model {id} risk {risk}", () =>
            {
                var row = Writable(id);
                // Linking again replaces the note, with nothing when none is sent.
                if (row.Risks.FirstOrDefault(x => x.RiskId == risk) is { } link) link.Note = r?.Note;
                else row.Risks.Add(new AiModelRiskDto { RiskId = risk, Subject = _riskOf(risk).Subject, Note = r?.Note, CreatedAt = Now() });
                return new RiskAiModelsDto { RiskId = risk, Models = new() { new() { ModelId = id, Name = row.Name, Note = r?.Note } } };
            });
        });
        AiModels.UnlinkRiskAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, risk) = ((int)c[0], (int)c[1]);
            return Write(nameof(IAiGovernanceService.UnlinkRiskAsync), null, $"UNLINK ai model {id} risk {risk}",
                () => ModelOf(id).Risks.RemoveAll(x => x.RiskId == risk));
        });
    }

    /// <summary>AiGovernanceService.RefuseRetired: a retired model is evidence.</summary>
    private AiModelDto Writable(int id) => ModelOf(id) is { Status: not AiModelStatus.Retired } model
        ? model
        : throw new RuleBrokenException("the model is retired", "ai_model_retired");

    /// <summary>AiGovernanceService.Apply, but for the version's start, which each route sets its own way.</summary>
    private AiModelDto Define(AiModelDto row, AiModelRequest r)
    {
        (row.Name, row.Purpose, row.Kind, row.Source, row.Version) = (r.Name!, r.Purpose!, r.Kind!.Value, r.Source!.Value, r.Version!);
        (row.ThirdPartyId, row.ThirdPartyName) = (r.ThirdPartyId, r.ThirdPartyId is { } party ? PartyOf(party).Name : null);
        row.Status = r.Status ?? AiModelStatus.Proposed;
        (row.RiskTier, row.HumanOversight, row.OwnerId, row.EntityId) = (r.RiskTier, r.HumanOversight, r.OwnerId, r.EntityId);
        (row.MaxEvaluationAgeDays, row.Notes) = (r.MaxEvaluationAgeDays!.Value, r.Notes);
        return row;
    }

    private AiModelDto Evaluated(AiModelDto row)
    {
        var copy = Copy(row);
        copy.Evaluation = AiModelEvaluator.Evaluate(row.Version, row.VersionSince, row.RiskTier, row.HumanOversight, row.MaxEvaluationAgeDays,
            ModelReadings.Where(r => r.ModelId == row.Id)
                .Select(r => new AiReadingFacts(r.Id, r.Metric, r.Value, r.ModelVersion, r.MeasuredAt, r.VoidedAt is not null)), _clock);
        copy.OverrideCount = row.Id == 1 ? ModelOverrides.Count : 0;
        return copy;
    }

    private JsonObject? AiModelArguments(string tool) => tool switch
    {
        "create_ai_model" => new JsonObject
        {
            ["name"] = "Invoice matching model", ["purpose"] = "Matches invoices to orders", ["kind"] = "classification", ["source"] = "in_house",
            ["model_version"] = "1.0", ["max_evaluation_age_days"] = 180
        },
        "update_ai_model" => new JsonObject { ["model_id"] = 1, ["version"] = AiModelVersion(), ["max_evaluation_age_days"] = 180 },
        "set_ai_model_data" => new JsonObject
        {
            ["model_id"] = 1, ["version"] = AiModelVersion(), ["data"] = new JsonArray(DataUse(RecordEntityId, "input"), DataUse(RecordEntityId, "output"))
        },
        "retire_ai_model" => new JsonObject
        {
            ["model_id"] = 2, ["version"] = AiModelVersion(2), ["expected_dependant_count"] = 0, ["reason"] = ReasonText
        },
        "record_ai_model_reading" => new JsonObject
        {
            ["model_id"] = 1, ["version"] = AiModelVersion(), ["metric"] = "recall", ["value"] = 0.87, ["measured_at"] = "2026-01-25",
            ["sample_size"] = 4000, ["method"] = "Held-out sample", ["evidence_reference"] = "Report 9"
        },
        "void_ai_model_reading" => new JsonObject { ["model_id"] = 1, ["reading_id"] = 11, ["version"] = AiModelVersion(), ["reason"] = ReasonText },
        "link_ai_model_risk" => new JsonObject { ["model_id"] = 2, ["risk_id"] = 2, ["version"] = AiModelVersion(2), ["note"] = "Sorts the fraud reports" },
        "unlink_ai_model_risk" => new JsonObject { ["model_id"] = 1, ["risk_id"] = 1, ["version"] = AiModelVersion() },
        _ => null
    };

    public static JsonObject DataUse(int entityId, string usage) => new() { ["entity_id"] = entityId, ["usage"] = usage };

    private bool SomeoneElseChangesAnAiModel(string tool)
    {
        switch (tool)
        {
            case "create_ai_model": Models.Add(new AiModelDto { Id = 99, Name = "INVOICE matching model", CreatedAt = Day(25) }); return true;
            case "update_ai_model": ModelOf(1).RiskTier = AiModelRiskTier.Limited; return true;
            // The rest is not in the model's version, yet it is what the user saw: a record's name, a link, its note, a reading.
            case "set_ai_model_data": ModelOf(1).Data[0].Name = "Payroll archive"; return true;
            case "retire_ai_model" or "link_ai_model_risk":
                ModelOf(2).Risks.Add(new AiModelRiskDto { RiskId = 2, Note = "Linked by someone else", CreatedAt = Day(28) });
                return true;
            case "unlink_ai_model_risk": ModelOf(1).Risks[0].Note = "Rewritten by someone else"; return true;
            case "record_ai_model_reading":
                ModelReadings.Add(new AiModelReadingDto
                {
                    Id = 14, ModelId = 1, Metric = AiModelMetric.Recall, Value = 0.87m, ModelVersion = "2.1", SampleSize = 4000,
                    MeasuredAt = new DateTime(2026, 1, 25, 0, 0, 0, DateTimeKind.Utc), CreatedAt = Day(28)
                });
                return true;
            case "void_ai_model_reading": (ModelReadingOf(11).VoidedAt, ModelReadingOf(11).VoidReason) = (Day(28), "Voided by someone else"); return true;
            default: return false;
        }
    }
}
