using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using Model.DataCatalogue;
using Model.Exceptions;
using NSubstitute;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M105 (S80): <c>/DataCatalogue</c> as DataCatalogueService answers it — a record, a requirement and a draft replaced whole on
/// a PUT, a purpose or location kept only where the request still names it, a report frozen unless it is a draft. Approving a
/// report and the risks' requirements are left unanswered: no tool reaches them (T654).
/// </summary>
internal sealed partial class AgentRegisterFake
{
    /// <summary>The entity of the record below, which <see cref="AgentEditFixtures.PayrollRecords"/> adds to the map as organizationData.</summary>
    public const int RecordEntityId = 80;

    public IDataCatalogueService DataCatalogue { get; } = Substitute.For<IDataCatalogueService>();

    /// <summary>
    /// The payroll records: personal data, two purposes (one citing requirement 1), one place, kept 60 months as requirement 1
    /// asks. Its texts carry a vault reference, which no agent is shown and every save must carry through.
    /// </summary>
    public List<DataRecordDto> Records { get; } = new()
    {
        new()
        {
            EntityId = RecordEntityId, Name = "Payroll records", Catalogued = true, PersonalData = PersonalDataCategory.Personal,
            InvolvesMinors = false, DataSubjects = "Employees", DataCategories = "Name, salary and bank account",
            RetentionPeriodMonths = 60, RetentionTrigger = "End of the contract", RetentionBasis = "Labour claims " + AgentReadFixtures.Vault,
            RetentionRequirement = new() { Id = 1, Code = "REQ-1", Title = "Keep the payroll" }, RetentionReviewedAt = Day(3),
            InternationalTransfer = false, Notes = "Exported monthly", CreatedAt = Day(1),
            Purposes = new()
            {
                new()
                {
                    Id = 1, Purpose = "Pay salaries", LegalBasis = LgpdLegalBasis.Art7Contract, BasisReference = "Clause 3",
                    LegalRequirement = new() { Id = 1, Code = "REQ-1", Title = "Keep the payroll" }
                },
                new() { Id = 2, Purpose = "Answer audits", LegalBasis = LgpdLegalBasis.Art7LegalObligation }
            },
            Locations = new() { new() { Id = 3, Country = "BR", Region = "Data centre 1", Purpose = DataLocationPurpose.Storage } }
        }
    };

    /// <summary>
    /// Requirement 1: a regulation a risk, a purpose and the retention rule cite. Requirement 2: a contract with Supplier A,
    /// cited by nothing — the one that can be deleted.
    /// </summary>
    public List<LegalRequirementDto> Requirements { get; } = new()
    {
        new()
        {
            Id = 1, Code = "REQ-1", Title = "Keep the payroll", Kind = LegalRequirementKind.Regulation,
            Description = "Five years " + AgentReadFixtures.Vault, Reference = "Article 12", RiskLinkCount = 1, PurposeCount = 1,
            RetentionCount = 1, CreatedAt = Day(1)
        },
        new()
        {
            Id = 2, Code = "CON-7", Title = "Payroll hosting contract", Kind = LegalRequirementKind.Contract, Reference = "Clause 9",
            ThirdPartyId = 1, ThirdPartyName = "Supplier A", CreatedAt = Day(2)
        }
    };

    /// <summary>Report 1: a draft covering the month-end close (5). Report 2: approved by the user, covering the same.</summary>
    public List<DpiaDto> Dpias { get; } = new()
    {
        new()
        {
            Id = 1, Title = "Payroll impact report", Status = DpiaStatus.Draft, Summary = "Low exposure " + AgentReadFixtures.Vault,
            DocumentReference = "Document 12", ResidualRisk = DpiaResidualRisk.Medium, PerformedAt = Day(5), CreatedAt = Day(4),
            Links = new() { new() { EntityId = 5, Kind = DpiaLinkKind.BusinessProcess, EntityName = "Month-end close" } }
        },
        new()
        {
            Id = 2, Title = "Recruitment impact report", Status = DpiaStatus.Approved, ResidualRisk = DpiaResidualRisk.Low,
            PerformedAt = Day(5), NextReviewDueAt = Day(5).AddYears(1), ApprovedAt = Day(6), ApprovedById = 4, ApprovedByName = "Ana Lima",
            CreatedAt = Day(4), Links = new() { new() { EntityId = 5, Kind = DpiaLinkKind.BusinessProcess, EntityName = "Month-end close" } }
        }
    };

    /// <summary>The rows the server holds.</summary>
    public DataRecordDto RecordOf(int entityId = RecordEntityId) =>
        Records.FirstOrDefault(r => r.EntityId == entityId) ?? throw new DataNotFoundException("entities", entityId.ToString());

    public LegalRequirementDto RequirementOf(int id) =>
        Requirements.FirstOrDefault(r => r.Id == id) ?? throw new DataNotFoundException("legal_requirements", id.ToString());

    public DpiaDto DpiaOf(int id) => Dpias.FirstOrDefault(d => d.Id == id) ?? throw new DataNotFoundException("dpias", id.ToString());

    public string RecordVersion(int entityId = RecordEntityId) => AgentVersions.DataCatalogueRecord(RecordOf(entityId));
    public string RequirementVersion(int id = 1) => AgentVersions.LegalRequirement(RequirementOf(id));
    public string DpiaVersion(int id = 1) => AgentVersions.Dpia(DpiaOf(id));

    private void ServeDataCatalogue()
    {
        DataCatalogue.GetRecordsAsync(Arg.Any<bool>()).Returns(_ => Task.FromResult(Records.Select(r => new DataRecordSummaryDto
        {
            EntityId = r.EntityId, Name = r.Name, Catalogued = r.Catalogued, PersonalData = r.PersonalData, InvolvesMinors = r.InvolvesMinors,
            LargeVolume = r.LargeVolume, StrategicResearch = r.StrategicResearch, PurposeCount = r.Purposes.Count
        }).ToList()));
        DataCatalogue.GetRecordAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Copy(RecordOf(c.Arg<int>()))));
        DataCatalogue.SaveRecordAsync(Arg.Any<int>(), Arg.Any<DataCatalogueEntryRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<DataCatalogueEntryRequest>());
            return Write(nameof(IDataCatalogueService.SaveRecordAsync), r, $"SAVE data record {id}", () => Copy(Define(RecordOf(id), r)));
        });

        DataCatalogue.GetRequirementsAsync().Returns(_ => Task.FromResult(Requirements.Select(Copy).ToList()));
        DataCatalogue.CreateRequirementAsync(Arg.Any<LegalRequirementRequest>()).Returns(c =>
        {
            var r = c.Arg<LegalRequirementRequest>();
            return Write(nameof(IDataCatalogueService.CreateRequirementAsync), r, "CREATE requirement", () =>
            {
                var row = Define(new LegalRequirementDto { Id = _nextId++, CreatedAt = Now() }, r);
                Requirements.Add(row);
                return Copy(row);
            });
        });
        DataCatalogue.UpdateRequirementAsync(Arg.Any<int>(), Arg.Any<LegalRequirementRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<LegalRequirementRequest>());
            return Write(nameof(IDataCatalogueService.UpdateRequirementAsync), r, $"UPDATE requirement {id}", () =>
            {
                var row = Define(RequirementOf(id), r);
                row.UpdatedAt = Now();
                return Copy(row);
            });
        });
        DataCatalogue.DeleteRequirementAsync(Arg.Any<int>()).Returns(c => Write(nameof(IDataCatalogueService.DeleteRequirementAsync), null,
            $"DELETE requirement {c.Arg<int>()}", () => Requirements.RemoveAll(r => r.Id == c.Arg<int>())));

        DataCatalogue.GetDpiasAsync(Arg.Any<DpiaStatus?>()).Returns(c => Task.FromResult(Dpias
            .Where(d => c.Arg<DpiaStatus?>() is not { } status || d.Status == status)
            .Select(d => new DpiaSummaryDto
            {
                Id = d.Id, Title = d.Title, Status = d.Status, ResidualRisk = d.ResidualRisk, ApprovedAt = d.ApprovedAt,
                NextReviewDueAt = d.NextReviewDueAt, DataRecordCount = d.Links.Count(l => l.Kind == DpiaLinkKind.DataRecord),
                ProcessCount = d.Links.Count(l => l.Kind == DpiaLinkKind.BusinessProcess)
            }).ToList()));
        DataCatalogue.GetDpiaAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Copy(DpiaOf(c.Arg<int>()))));
        DataCatalogue.CreateDpiaAsync(Arg.Any<DpiaRequest>()).Returns(c =>
        {
            var r = c.Arg<DpiaRequest>();
            return Write(nameof(IDataCatalogueService.CreateDpiaAsync), r, "CREATE dpia", () =>
            {
                var row = Define(new DpiaDto { Id = _nextId++, Status = DpiaStatus.Draft, CreatedAt = Now() }, r);
                Dpias.Add(row);
                return Copy(row);
            });
        });
        DataCatalogue.UpdateDpiaAsync(Arg.Any<int>(), Arg.Any<DpiaRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<DpiaRequest>());
            return Write(nameof(IDataCatalogueService.UpdateDpiaAsync), r, $"UPDATE dpia {id}", () =>
            {
                var row = Define(Draft(id), r);
                row.UpdatedAt = Now();
                return Copy(row);
            });
        });
        DataCatalogue.LinkDpiaAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, entity) = ((int)c[0], (int)c[1]);
            return Write(nameof(IDataCatalogueService.LinkDpiaAsync), null, $"LINK dpia {id} entity {entity}", () =>
            {
                var row = Draft(id);
                if (row.Links.All(l => l.EntityId != entity))
                    row.Links.Add(new DpiaLinkDto { EntityId = entity, Kind = DpiaLinkKind.DataRecord, EntityName = "Entity " + entity });
                return Copy(row);
            });
        });
        DataCatalogue.UnlinkDpiaAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, entity) = ((int)c[0], (int)c[1]);
            return Write(nameof(IDataCatalogueService.UnlinkDpiaAsync), null, $"UNLINK dpia {id} entity {entity}",
                () => Draft(id).Links.RemoveAll(l => l.EntityId == entity));
        });
        DataCatalogue.RetireDpiaAsync(Arg.Any<int>(), Arg.Any<DpiaRetireRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<DpiaRetireRequest>());
            return Write(nameof(IDataCatalogueService.RetireDpiaAsync), r, $"RETIRE dpia {id}", () =>
            {
                var row = DpiaOf(id);
                if (row.Status == DpiaStatus.Retired) throw new RuleBrokenException("already retired", "dpia_retired");
                (row.Status, row.RetiredAt, row.RetireReason) = (DpiaStatus.Retired, Now(), r.Reason);
                return Copy(row);
            });
        });
    }

    /// <summary>DataCatalogueService.RequireDraft: an approved report is frozen and a retired one is evidence.</summary>
    private DpiaDto Draft(int id) => DpiaOf(id) is { Status: DpiaStatus.Draft } draft
        ? draft
        : throw new RuleBrokenException("the report is no draft", "dpia_not_draft");

    /// <summary>DataCatalogueService.Apply: the whole record, a purpose or place keeping its id only where the request names it.</summary>
    private DataRecordDto Define(DataRecordDto row, DataCatalogueEntryRequest r)
    {
        row.Catalogued = true;
        (row.PersonalData, row.InvolvesMinors, row.LargeVolume, row.StrategicResearch) = (r.PersonalData, r.InvolvesMinors, r.LargeVolume, r.StrategicResearch);
        (row.DataSubjects, row.DataCategories, row.Notes) = (r.DataSubjects, r.DataCategories, r.Notes);
        (row.RetentionPeriodMonths, row.RetentionTrigger, row.RetentionBasis) = (r.RetentionPeriodMonths, r.RetentionTrigger, r.RetentionBasis);
        (row.RetentionReviewDueAt, row.RetentionReviewedAt) = (r.RetentionReviewDueAt, r.RetentionReviewedAt);
        row.RetentionRequirement = Cited(r.RetentionRequirementId);
        (row.InternationalTransfer, row.TransferMechanism) = (r.InternationalTransfer, r.TransferMechanism);
        row.Purposes = r.Purposes!.Select(p => new DataCataloguePurposeDto
        {
            Id = row.Purposes.FirstOrDefault(old => string.Equals(old.Purpose, p.Purpose, StringComparison.OrdinalIgnoreCase))?.Id ?? _nextId++,
            Purpose = p.Purpose!, LegalBasis = p.LegalBasis, LegalRequirement = Cited(p.LegalRequirementId), BasisReference = p.BasisReference
        }).ToList();
        row.Locations = r.Locations!.Select(l => new DataCatalogueLocationDto
        {
            Id = row.Locations.FirstOrDefault(old => old.Country == l.Country && old.Purpose == l.Purpose)?.Id ?? _nextId++,
            Country = l.Country!, Region = l.Region, Purpose = l.Purpose!.Value
        }).ToList();
        row.UpdatedAt = Now();
        return row;

        LegalRequirementRefDto? Cited(int? id) => id is { } known
            ? new LegalRequirementRefDto { Id = known, Code = RequirementOf(known).Code, Title = RequirementOf(known).Title, Kind = RequirementOf(known).Kind }
            : null;
    }

    private LegalRequirementDto Define(LegalRequirementDto row, LegalRequirementRequest r)
    {
        (row.Code, row.Title, row.Kind, row.Description, row.Reference) = (r.Code!, r.Title!, r.Kind!.Value, r.Description, r.Reference);
        (row.ThirdPartyId, row.ThirdPartyName) = (r.ThirdPartyId, r.ThirdPartyId is { } party ? PartyOf(party).Name : null);
        return row;
    }

    private static DpiaDto Define(DpiaDto row, DpiaRequest r)
    {
        (row.Title, row.Summary, row.DocumentReference, row.ResidualRisk) = (r.Title!, r.Summary, r.DocumentReference, r.ResidualRisk);
        (row.PerformedAt, row.NextReviewDueAt) = (r.PerformedAt, r.NextReviewDueAt);
        return row;
    }

    private JsonObject? DataCatalogueArguments(string tool) => tool switch
    {
        "save_data_catalogue_record" => new JsonObject
        {
            ["entity_id"] = RecordEntityId, ["version"] = RecordVersion(), ["retention_period_months"] = 72
        },
        "create_legal_requirement" => new JsonObject { ["code"] = "REQ-9", ["title"] = "Tell the people concerned", ["kind"] = "law" },
        "update_legal_requirement" => new JsonObject
        {
            ["requirement_id"] = 1, ["version"] = RequirementVersion(), ["reference"] = "Article 14"
        },
        "delete_legal_requirement" => new JsonObject
        {
            ["requirement_id"] = 2, ["version"] = RequirementVersion(2), ["expected_dependant_count"] = 0
        },
        "create_dpia" => new JsonObject { ["title"] = "Mail impact report", ["residual_risk"] = "low" },
        "update_dpia" => new JsonObject { ["dpia_id"] = 1, ["version"] = DpiaVersion(), ["residual_risk"] = "high" },
        "link_dpia" => new JsonObject { ["dpia_id"] = 1, ["entity_id"] = RecordEntityId, ["version"] = DpiaVersion() },
        "unlink_dpia" => new JsonObject { ["dpia_id"] = 1, ["entity_id"] = 5, ["version"] = DpiaVersion() },
        "retire_dpia" => new JsonObject
        {
            ["dpia_id"] = 1, ["version"] = DpiaVersion(), ["expected_dependant_count"] = 1, ["reason"] = ReasonText
        },
        _ => null
    };

    private bool SomeoneElseChangesTheDataCatalogue(string tool)
    {
        switch (tool)
        {
            // What a purpose says is not in the record's version, which covers which purposes there are.
            case "save_data_catalogue_record": RecordOf().Purposes[0].BasisReference = "Clause 4"; return true;
            case "create_legal_requirement":
                Requirements.Add(new LegalRequirementDto { Id = 97, Code = "req-9", Title = "Registered by someone else", CreatedAt = Day(25) });
                return true;
            case "update_legal_requirement": RequirementOf(1).Title = "Renamed by someone else"; return true;
            // A citation is not in the requirement's version, yet it decides whether it may be deleted.
            case "delete_legal_requirement": RequirementOf(2).RiskLinkCount = 1; return true;
            case "create_dpia":
                Dpias.Add(new DpiaDto { Id = 98, Title = "MAIL impact report", Status = DpiaStatus.Draft, CreatedAt = Day(25) });
                return true;
            case "update_dpia" or "link_dpia" or "unlink_dpia" or "retire_dpia":
                (DpiaOf(1).Status, DpiaOf(1).ApprovedAt) = (DpiaStatus.Approved, Day(28));
                return true;
            default: return false;
        }
    }
}
