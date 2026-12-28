using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using Model.Exceptions;
using Model.ThirdParties;
using NSubstitute;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M104 (S80): <c>/ThirdParties</c> as ThirdPartiesService answers it — the whole record replaced on a PUT, a termination dated
/// once and its date erased when the relationship resumes, a link restated when made again. The assessment, bill of materials
/// and declaration routes are left unanswered: no tool reaches them (T651).
/// </summary>
internal sealed partial class AgentRegisterFake
{
    /// <summary>What no tool shows and every update must carry through unchanged.</summary>
    public const string TaxId = "TAX-ID-NOT-FOR-AGENTS";

    public IThirdPartiesService ThirdParties { get; } = Substitute.For<IThirdPartiesService>();

    /// <summary>
    /// Third party 1: Payroll's active supplier, Ana Lima (4) answering for it, linked to the month-end close (5). Third party 2:
    /// under evaluation, linked to nothing, with one sub-processor and one data location declared — the one that can be deleted.
    /// </summary>
    public List<ThirdPartyDto> Parties { get; } = new()
    {
        new()
        {
            Id = 1, Name = "Supplier A", LegalName = "Supplier A Ltd", TaxId = TaxId, Country = "BR",
            Description = "Runs the payroll " + AgentReadFixtures.Vault, Website = "https://supplier-a.example.com", EntityId = 1, OwnerId = 4,
            OwnerName = "Ana Lima", Status = ThirdPartyStatus.Active, IsCloudProvider = true, ProcessesPersonalData = true,
            ContractReference = "Contract A", ContractStart = Day(1), ContractEnd = Day(1).AddYears(2), SlaAvailabilityPercent = 99.9m,
            ContractedRtoMinutes = 240, ContractedRpoMinutes = 60, VulnerabilityFixDays = 30, RightToAudit = true,
            AuditClauseReference = "Clause 7", ExitPlan = "Move to another host", ExitPlanReviewedAt = Day(3), ExitPlanTestedAt = Day(4),
            DataPortability = "CSV export", CreatedAt = Day(1),
            Links = new() { new() { EntityId = 5, Kind = ThirdPartyLinkKind.BusinessProcess, EntityName = "Month-end close", Description = "Runs the batch", CreatedAt = Day(2) } }
        },
        new()
        {
            Id = 2, Name = "Supplier B", TaxId = TaxId, Status = ThirdPartyStatus.Prospective, CreatedAt = Day(2), SubprocessorsDeclaredAt = Day(3),
            Subprocessors = new() { new() { Id = 7, Name = "Supplier D", Service = "Backups", Country = "PT" } },
            DataLocations = new() { new() { Id = 8, Country = "PT", Region = "Lisbon", Purpose = ThirdPartyDataLocationPurpose.Backup } }
        }
    };

    /// <summary>The third party the server holds.</summary>
    public ThirdPartyDto PartyOf(int id) =>
        Parties.FirstOrDefault(p => p.Id == id) ?? throw new DataNotFoundException("third_parties", id.ToString());

    public string ThirdPartyVersion(int id = 1) => AgentVersions.ThirdParty(PartyOf(id));

    private void ServeThirdParties()
    {
        ThirdParties.GetThirdPartiesAsync(Arg.Any<ThirdPartyStatus?>(), Arg.Any<bool>()).Returns(c => Task.FromResult(Parties
            .Where(p => (c.Arg<ThirdPartyStatus?>() is not { } status || p.Status == status) &&
                        (c.Arg<bool>() || p.Status != ThirdPartyStatus.Terminated))
            .Select(p => new ThirdPartySummaryDto
            {
                Id = p.Id, Name = p.Name, Status = p.Status, EntityId = p.EntityId, OwnerId = p.OwnerId, IsCloudProvider = p.IsCloudProvider,
                IsIdentityProvider = p.IsIdentityProvider, ContractEnd = p.ContractEnd
            }).ToList()));
        ThirdParties.GetThirdPartyAsync(Arg.Any<int>()).Returns(c => Task.FromResult(Copy(PartyOf(c.Arg<int>()))));
        ThirdParties.CreateAsync(Arg.Any<ThirdPartyRequest>()).Returns(c =>
        {
            var r = c.Arg<ThirdPartyRequest>();
            return Write(nameof(IThirdPartiesService.CreateAsync), r, "CREATE third party", () =>
            {
                var row = Define(new ThirdPartyDto { Id = _nextId++, CreatedAt = Now() }, r);
                row.EntityId ??= FileNewItemsUnder;
                Parties.Add(row);
                return Copy(row);
            });
        });
        ThirdParties.UpdateAsync(Arg.Any<int>(), Arg.Any<ThirdPartyRequest>()).Returns(c =>
        {
            var (id, r) = (c.Arg<int>(), c.Arg<ThirdPartyRequest>());
            return Write(nameof(IThirdPartiesService.UpdateAsync), r, $"UPDATE third party {id}", () =>
            {
                var row = Define(PartyOf(id), r);
                row.UpdatedAt = Now();
                return Copy(row);
            });
        });
        ThirdParties.DeleteAsync(Arg.Any<int>()).Returns(c => Write(nameof(IThirdPartiesService.DeleteAsync), null,
            $"DELETE third party {c.Arg<int>()}", () => Parties.RemoveAll(p => p.Id == c.Arg<int>())));
        ThirdParties.LinkAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<ThirdPartyLinkRequest?>()).Returns(c =>
        {
            var (id, entity, r) = ((int)c[0], (int)c[1], c.Arg<ThirdPartyLinkRequest?>());
            return Write(nameof(IThirdPartiesService.LinkAsync), r, $"LINK third party {id} entity {entity}", () =>
            {
                var row = PartyOf(id);
                if (row.Links.FirstOrDefault(l => l.EntityId == entity) is { } link) link.Description = r?.Description;
                else
                    row.Links.Add(new ThirdPartyLinkDto
                    {
                        EntityId = entity, Kind = ThirdPartyLinkKind.BusinessProcess, EntityName = "Entity " + entity, Description = r?.Description,
                        CreatedAt = Now()
                    });
                return Copy(row);
            });
        });
        ThirdParties.UnlinkAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (id, entity) = ((int)c[0], (int)c[1]);
            return Write(nameof(IThirdPartiesService.UnlinkAsync), null, $"UNLINK third party {id} entity {entity}",
                () => PartyOf(id).Links.RemoveAll(l => l.EntityId == entity));
        });
    }

    /// <summary>ThirdPartiesService.Apply.</summary>
    private ThirdPartyDto Define(ThirdPartyDto row, ThirdPartyRequest r)
    {
        (row.Name, row.LegalName, row.TaxId, row.Country) = (r.Name!, r.LegalName, r.TaxId, r.Country);
        (row.Description, row.Website, row.EntityId, row.OwnerId) = (r.Description, r.Website, r.EntityId, r.OwnerId);
        (row.IsCloudProvider, row.IsIdentityProvider, row.ProcessesPersonalData) = (r.IsCloudProvider, r.IsIdentityProvider, r.ProcessesPersonalData);
        (row.ContractReference, row.ContractStart, row.ContractEnd) = (r.ContractReference, r.ContractStart, r.ContractEnd);
        (row.SlaAvailabilityPercent, row.ContractedRtoMinutes, row.ContractedRpoMinutes) =
            (r.SlaAvailabilityPercent, r.ContractedRtoMinutes, r.ContractedRpoMinutes);
        (row.VulnerabilityFixDays, row.RightToAudit, row.AuditClauseReference) = (r.VulnerabilityFixDays, r.RightToAudit, r.AuditClauseReference);
        (row.ExitPlan, row.ExitPlanReviewedAt, row.ExitPlanTestedAt) = (r.ExitPlan, r.ExitPlanReviewedAt, r.ExitPlanTestedAt);
        row.DataPortability = r.DataPortability;
        row.Status = r.Status ?? ThirdPartyStatus.Prospective;
        row.TerminatedAt = row.Status == ThirdPartyStatus.Terminated ? row.TerminatedAt ?? Now() : null;
        return row;
    }

    private JsonObject? ThirdPartyArguments(string tool) => tool switch
    {
        "create_third_party" => new JsonObject { ["name"] = "Supplier C", ["country"] = "pt" },
        "update_third_party" => new JsonObject
        {
            ["third_party_id"] = 1, ["version"] = ThirdPartyVersion(), ["contracted_rto_minutes"] = 120
        },
        "delete_third_party" => new JsonObject { ["third_party_id"] = 2, ["version"] = ThirdPartyVersion(2), ["expected_dependant_count"] = 2 },
        "link_third_party" => new JsonObject { ["third_party_id"] = 2, ["entity_id"] = 5, ["version"] = ThirdPartyVersion(2) },
        "unlink_third_party" => new JsonObject { ["third_party_id"] = 1, ["entity_id"] = 5, ["version"] = ThirdPartyVersion() },
        _ => null
    };

    private bool SomeoneElseChangesAThirdParty(string tool)
    {
        switch (tool)
        {
            case "create_third_party": Parties.Add(new ThirdPartyDto { Id = 95, Name = "Supplier C", CreatedAt = Day(25) }); return true;
            case "update_third_party" or "unlink_third_party": PartyOf(1).ContractEnd = Day(28); return true;
            case "delete_third_party":
                PartyOf(2).DataLocations.Add(new ThirdPartyDataLocationDto { Id = 96, Country = "BR", Purpose = ThirdPartyDataLocationPurpose.Storage });
                return true;
            case "link_third_party": PartyOf(2).Status = ThirdPartyStatus.Exiting; return true;
            default: return false;
        }
    }
}
