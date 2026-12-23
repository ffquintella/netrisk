using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T517 — a sub-process on the real <see cref="EntitiesService"/> and configuration, through the production scope
/// derivation: created under a process, an activity moved between the two, and its criticality guarded by
/// <c>entity_risk_context</c> through the property-name rule, with no code of its own.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntitySubProcessTest : InMemoryServiceTestBase
{
    // Unit 10 ── Process 12 ─┬─ SubProcess 13 (criticality 4)
    //                        └─ Activity 14
    private const int Unit = 10, Process = 12, SubProcess = 13, Activity = 14, User = 1;
    private const string Reason = "Agreed with the process owner in the 2026 review";

    [ThreadStatic] private static PrincipalDalService? _building;

    private readonly PrincipalDalService _dal;
    private readonly IEntitiesService _service;

    public EntitySubProcessTest() : base(name => _building = new PrincipalDalService(name, new FixedHttpContextAccessor()))
    {
        _dal = _building!;
        _service = GetService<IEntitiesService>();

        _dal.ActAs(new Claim("scope", "global"));
        using var db = _dal.GetContext();
        db.Entities.AddRange(NewEntity(Unit, "organizationUnit", null), NewEntity(Process, "businessProcess", Unit),
            NewEntity(SubProcess, "subProcess", Process), NewEntity(Activity, "activity", Process));
        foreach (var id in new[] { Unit, Process, SubProcess, Activity })
            db.EntitiesProperties.Add(Property(id, "name", $"entity {id}"));
        db.EntitiesProperties.Add(Property(SubProcess, RiskContextProperties.Criticality, "4"));
        db.SaveChanges();
    }

    private static Entity NewEntity(int id, string definition, int? parent) => new()
    {
        Id = id, DefinitionName = definition, DefinitionVersion = "2.9", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow, CreatedBy = 7, UpdatedBy = 7
    };

    private static EntitiesProperty Property(int entity, string type, string value) => new()
    {
        Entity = entity, Type = type, Name = $"{type}-{entity}", Value = value, OldValue = ""
    };

    private static EntityDto NewSubProcess(params (string Type, string Value)[] extra) => new()
    {
        DefinitionName = "subProcess", Status = "active", Parent = Process,
        EntitiesProperties = new[] { ("name", "Month-end close"), ("isActive", "True") }.Concat(extra)
            .Select(p => new EntitiesPropertyDto { Type = p.Item1, Name = p.Item1 + "-new", Value = p.Item2 }).ToList()
    };

    private Entity Stored(int id)
    {
        using var db = _dal.GetContext(bypassEntityScope: true);
        return db.Entities.AsNoTracking().Include(e => e.EntitiesProperties).Single(e => e.Id == id);
    }

    private EntityDto MovedTo(int id, int parent)
    {
        var entity = Stored(id);
        return new EntityDto
        {
            Id = id, DefinitionName = entity.DefinitionName, Status = entity.Status, Parent = parent,
            EntitiesProperties = entity.EntitiesProperties
                .Select(p => new EntitiesPropertyDto { Id = p.Id, Type = p.Type, Name = p.Name, Value = p.Value }).ToList()
        };
    }

    [Fact]
    public void TestASubProcessIsCreatedUnderAProcessWithEntitiesManageAlone()
    {
        var body = NewSubProcess();

        _service.ValidatePropertyList(body.DefinitionName, body.EntitiesProperties);
        _service.AuthorizeEntityWrite(EntityWriteKind.Create, null, body, holdsRiskContextPermission: false);
        var created = _service.CreateInstance(User, "subProcess", Process);

        var stored = Stored(created.Id);
        // Stamped with the configuration it was created under: 2.12 since T684 (2.10 gave sub-processes their application link).
        Assert.Equal(("subProcess", (int?)Process, "2.12"), (stored.DefinitionName, stored.Parent, stored.DefinitionVersion));
    }

    /// <summary>
    /// T560 regression: the Entities screen's PUT of a sub-process carrying application links. Under 2.9 the key was
    /// undeclared and <c>ReplaceProperties</c> refused the whole save; under 2.10 it reconciles the links by value — a kept link
    /// keeps its row id, a dropped one goes — and leaves every other property, the criticality included, as sent.
    /// </summary>
    [Fact]
    public void TestReplacePropertiesReconcilesASubProcesssApplicationLinksByValue()
    {
        const int payroll = 30, billing = 31;
        using (var db = _dal.GetContext())
        {
            db.Entities.AddRange(NewEntity(payroll, "application", null), NewEntity(billing, "application", null));
            db.SaveChanges();
        }

        List<EntitiesPropertyDto> Body(params int[] applications) =>
        [
            new() { Type = "name", Name = "name-13", Value = "entity 13" },
            new() { Type = "isActive", Name = "isActive-13", Value = "True" },
            new() { Type = RiskContextProperties.Criticality, Name = "criticality-13", Value = "4" },
            .. applications.Select(a => new EntitiesPropertyDto { Type = "applications", Name = $"applications-13-{a}", Value = a.ToString() })
        ];

        var first = _service.ReplaceProperties(Stored(SubProcess), Body(payroll, billing));
        var payrollRow = first.Single(r => r.Type == "applications" && r.Value == "30").Id;

        _service.ReplaceProperties(Stored(SubProcess), Body(payroll));

        var stored = Stored(SubProcess).EntitiesProperties;
        var link = Assert.Single(stored, p => p.Type == "applications");
        Assert.Equal((payrollRow, "30"), (link.Id, link.Value));
        Assert.Equal("4", stored.Single(p => p.Type == RiskContextProperties.Criticality).Value);
        Assert.Equal(["applications", "criticality", "isActive", "name"], stored.Select(p => p.Type).Order().ToList());
    }

    [Fact]
    public void TestASubProcessCriticalityFallsUnderTheRiskContextPermissionByItsName()
    {
        var body = NewSubProcess((RiskContextProperties.Criticality, "5"));

        var refused = Assert.Throws<EntityWriteRefusedException>(() =>
            _service.AuthorizeEntityWrite(EntityWriteKind.Create, null, body, holdsRiskContextPermission: false));
        Assert.Equal(EntityWriteErrors.RiskContextRequiresPermission, refused.Error);

        var edit = MovedTo(SubProcess, Process);
        edit.EntitiesProperties.Single(p => p.Type == RiskContextProperties.Criticality).Value = "2";
        Assert.Throws<EntityWriteRefusedException>(() =>
            _service.AuthorizeEntityWrite(EntityWriteKind.Update, SubProcess, edit, holdsRiskContextPermission: false));

        // The holder with global scope may set it.
        _service.AuthorizeEntityWrite(EntityWriteKind.Create, null, body, holdsRiskContextPermission: true);
        _service.AuthorizeEntityWrite(EntityWriteKind.Update, SubProcess, edit, holdsRiskContextPermission: true);
    }

    [Fact]
    public void TestAnActivityMovesFromItsProcessToASubProcessAndBack()
    {
        foreach (var parent in new[] { SubProcess, Process })
        {
            var body = MovedTo(Activity, parent);
            _service.AuthorizeEntityWrite(EntityWriteKind.Update, Activity, body, holdsRiskContextPermission: false);

            var entity = Stored(Activity);
            entity.Parent = parent;
            entity.EntitiesProperties.Clear();
            _service.UpdateEntity(entity);

            Assert.Equal(parent, Stored(Activity).Parent);
        }
    }

    [Fact]
    public async Task TestTheRiskContextTabListsASubProcessWithItsCriticality()
    {
        var rows = await _service.GetRiskContextAsync();

        var sub = rows.Single(r => r.EntityId == SubProcess);
        Assert.Equal(("subProcess", (int?)Process), (sub.DefinitionName, sub.ParentId));
        Assert.Equal((true, (int?)4, false, false), (sub.SupportsCriticality, sub.Criticality, sub.SupportsInternetFacing,
            sub.SupportsSecurityClassification));
        Assert.Contains(rows, r => r.EntityId == Activity);
    }

    [Fact]
    public async Task TestTheRiskContextBatchSetsASubProcessCriticalityOnlyWithThePermission()
    {
        var batch = new EntityRiskContextBatchRequest(Reason, [new EntityRiskContextChange(SubProcess, 2, null, null)]);

        var refused = await Assert.ThrowsAsync<EntityWriteRefusedException>(() =>
            _service.SaveRiskContextAsync(batch, User, false));
        Assert.Equal(EntityWriteErrors.RiskContextRequiresPermission, refused.Error);
        Assert.Equal("4", Stored(SubProcess).EntitiesProperties.Single(p => p.Type == RiskContextProperties.Criticality).Value);

        await _service.SaveRiskContextAsync(batch, User, true);
        Assert.Equal("2", Stored(SubProcess).EntitiesProperties.Single(p => p.Type == RiskContextProperties.Criticality).Value);

        var exposure = new EntityRiskContextBatchRequest(Reason, [new EntityRiskContextChange(SubProcess, 2, true, null)]);
        var unsupported = await Assert.ThrowsAsync<EntityWriteRefusedException>(() =>
            _service.SaveRiskContextAsync(exposure, User, true));
        Assert.Equal(EntityRiskContextErrors.FieldNotSupportedForType, unsupported.Error);
    }
}
