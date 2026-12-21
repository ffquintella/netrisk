using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// T570 (S55): <see cref="EntitiesService.AuthorizeEntityWrite"/> refuses, for a scoped caller, an application id a write
/// adds to a <c>businessProcess</c>'s or <c>subProcess</c>'s <c>applications</c> when that id is outside the caller's
/// entity scope; before T570 only its integer-ness was checked. Links already stored are never re-judged.
/// </summary>
[TestSubject(typeof(EntitiesService))]
public class EntityApplicationLinkScopeTest : InMemoryServiceTestBase
{
    // Org 1 ─┬─ Unit X 10 ─┬─ Process 12 ── Sub-process 13; Application 15 (inside X)
    //        │             └─ Objective 16 sits under Org
    //        └─ Unit Y 20 ── Application 25 (outside X); Application 30 at the root
    private const int Org = 1, UnitX = 10, Process = 12, SubProcess = 13, AppInX = 15, ObjectiveInOrg = 16;
    private const int UnitY = 20, AppInY = 25, RootApp = 30, Missing = 999;

    [ThreadStatic] private static PrincipalDalService? _building;

    private readonly PrincipalDalService _dal;
    private readonly IEntitiesService _service;

    public EntityApplicationLinkScopeTest() : base(name =>
        _building = new PrincipalDalService(name, new FixedHttpContextAccessor()))
    {
        _dal = _building!;
        _service = GetService<IEntitiesService>();

        _dal.ActAs(new Claim("scope", "global"));
        using var db = _dal.GetContext();
        db.Entities.AddRange(
            NewEntity(Org, "organization", null), NewEntity(UnitX, "organizationUnit", Org),
            NewEntity(Process, "businessProcess", UnitX), NewEntity(SubProcess, "subProcess", Process),
            NewEntity(AppInX, "application", UnitX), NewEntity(ObjectiveInOrg, "strategicObjective", Org),
            NewEntity(UnitY, "organizationUnit", Org), NewEntity(AppInY, "application", UnitY),
            NewEntity(RootApp, "application", null));
        db.SaveChanges();
    }

    private static Entity NewEntity(int id, string definition, int? parent) => new()
    {
        Id = id, DefinitionName = definition, DefinitionVersion = "2.10", Status = "active", Parent = parent,
        Created = DateTime.UtcNow, Updated = DateTime.UtcNow, CreatedBy = 7, UpdatedBy = 7
    };

    private void Store(int entity, params (string Type, string Value)[] properties)
    {
        using var db = _dal.GetContext(bypassEntityScope: true);
        foreach (var (type, value) in properties)
            db.EntitiesProperties.Add(new EntitiesProperty
                { Entity = entity, Type = type, Name = $"{type}-{entity}-{value}", Value = value, OldValue = "" });
        db.SaveChanges();
    }

    private static Claim Holder(int entity) => new("entity_id", entity.ToString());

    /// <summary>The PUT body of <paramref name="id"/>: its stored properties, then <paramref name="links"/> as its applications.</summary>
    private EntityDto EditOf(int id, params int[] links)
    {
        using var db = _dal.GetContext(bypassEntityScope: true);
        var entity = db.Entities.AsNoTracking().Include(e => e.EntitiesProperties).Single(e => e.Id == id);
        var properties = entity.EntitiesProperties.Where(p => p.Type != "applications")
            .Select(p => new EntitiesPropertyDto { Id = p.Id, Type = p.Type, Name = p.Name, Value = p.Value }).ToList();
        properties.AddRange(links.Select(Link));
        return new EntityDto
        {
            Id = id, DefinitionName = entity.DefinitionName, Status = entity.Status, Parent = entity.Parent,
            EntitiesProperties = properties
        };
    }

    private static EntitiesPropertyDto Link(int application) =>
        new() { Type = "applications", Name = $"applications-{application}", Value = application.ToString() };

    private static EntityDto NewChild(string definition, int parent, params int[] links) => new()
    {
        DefinitionName = definition, Status = "active", Parent = parent,
        EntitiesProperties = [new EntitiesPropertyDto { Type = "name", Name = "name-new", Value = "new" }, ..links.Select(Link)]
    };

    private EntityWriteRefusedException Refused(EntityWriteKind kind, int? id, EntityDto body) =>
        Assert.Throws<EntityWriteRefusedException>(() =>
            _service.AuthorizeEntityWrite(kind, id, body, holdsRiskContextPermission: false));

    private void Allowed(EntityWriteKind kind, int? id, EntityDto body) =>
        _service.AuthorizeEntityWrite(kind, id, body, holdsRiskContextPermission: false);

    // ---- the regression: each of these was accepted before T570 ---------------------------------------------------

    [Theory]
    [InlineData(Process, AppInY)]
    [InlineData(Process, RootApp)]
    [InlineData(SubProcess, AppInY)]
    [InlineData(SubProcess, RootApp)]
    public void TestAScopedManagerCannotLinkAnApplicationOutsideTheirScopeToAProcessOrSubProcess(int owner, int application)
    {
        _dal.ActAs(Holder(UnitX));

        var refused = Refused(EntityWriteKind.Update, owner, EditOf(owner, AppInX, application));

        Assert.Equal((EntityWriteErrors.EntityOutsideScope, 403), (refused.Error, refused.StatusCode));
        Assert.Contains(application.ToString(), refused.Message);
    }

    [Theory]
    [InlineData("businessProcess", UnitX)]
    [InlineData("subProcess", Process)]
    public void TestAScopedManagerCannotCreateAProcessOrSubProcessLinkedToAnApplicationOutsideTheirScope(string definition,
        int parent)
    {
        _dal.ActAs(Holder(UnitX));

        var refused = Refused(EntityWriteKind.Create, null, NewChild(definition, parent, AppInY));

        Assert.Equal(EntityWriteErrors.EntityOutsideScope, refused.Error);
    }

    /// <summary>A missing id gets the out-of-scope answer: a scoped caller learns nothing from the difference.</summary>
    [Fact]
    public void TestAnIdThatNamesNoEntityIsRefusedWithTheSameAnswer()
    {
        _dal.ActAs(Holder(UnitX));

        var missing = Refused(EntityWriteKind.Update, Process, EditOf(Process, Missing));
        var outside = Refused(EntityWriteKind.Update, Process, EditOf(Process, AppInY));

        Assert.Equal((outside.Error, outside.StatusCode), (missing.Error, missing.StatusCode));
    }

    // ---- what stays allowed --------------------------------------------------------------------------------------

    [Fact]
    public void TestAScopedManagerLinksAnApplicationInsideTheirScope()
    {
        _dal.ActAs(Holder(UnitX));

        Allowed(EntityWriteKind.Update, Process, EditOf(Process, AppInX));
        Allowed(EntityWriteKind.Update, SubProcess, EditOf(SubProcess, AppInX));
        Allowed(EntityWriteKind.Create, null, NewChild("subProcess", Process, AppInX));
    }

    /// <summary>
    /// A link a global holder made to an application outside the unit is not re-judged when the unit's manager saves the
    /// process (the screen sends it back unchanged), nor when they remove it: only an id the write adds is checked.
    /// </summary>
    [Fact]
    public void TestALinkAlreadyStoredOutsideTheScopeIsKeptOrRemovedWithoutRefusal()
    {
        Store(SubProcess, ("applications", AppInY.ToString()), ("applications", RootApp.ToString()));
        _dal.ActAs(Holder(UnitX));

        Allowed(EntityWriteKind.Update, SubProcess, EditOf(SubProcess, AppInY, RootApp));       // echoed back as stored
        Allowed(EntityWriteKind.Update, SubProcess, EditOf(SubProcess, RootApp, AppInX));       // one removed, one added inside
        Allowed(EntityWriteKind.Update, SubProcess, EditOf(SubProcess));                        // all removed

        // Stored as "25", sent as " 25": the same id, not an addition.
        var spaced = EditOf(SubProcess, RootApp);
        spaced.EntitiesProperties.Add(new EntitiesPropertyDto { Type = "applications", Name = "a", Value = " 25" });
        Allowed(EntityWriteKind.Update, SubProcess, spaced);
    }

    [Fact]
    public void TestAGlobalManagerLinksAnyApplication()
    {
        _dal.ActAs(new Claim("scope", "global"));

        Allowed(EntityWriteKind.Update, Process, EditOf(Process, AppInY, RootApp));
        Allowed(EntityWriteKind.Create, null, NewChild("subProcess", Process, RootApp));
    }

    /// <summary>
    /// The rule is the application links of the two process types, nothing wider: a process's strategic objectives sit
    /// under the organisation, above any unit holder's subtree, and naming them is how a unit's process is described.
    /// </summary>
    [Fact]
    public void TestOtherReferencePropertiesAreNotScopedByThisRule()
    {
        _dal.ActAs(Holder(UnitX));
        var edit = EditOf(Process);
        edit.EntitiesProperties.Add(new EntitiesPropertyDto
            { Type = "strategicObjectives", Name = "so", Value = ObjectiveInOrg.ToString() });

        Allowed(EntityWriteKind.Update, Process, edit);
    }
}
