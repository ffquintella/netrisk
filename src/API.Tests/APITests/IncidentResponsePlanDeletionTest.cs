using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T658 — the response plan deletions through the controller and the real service, over a database of the test's own: a task
/// is deleted only through the plan it belongs to, and a plan is not deleted while a risk outside the caller's scope points
/// to it — the caller cannot see that risk, so nothing but the server can say so.
/// </summary>
[TestSubject(typeof(IncidentResponsePlansController))]
public class IncidentResponsePlanDeletionTest : BaseControllerTest
{
    private const int Mine = 10;
    private const int Theirs = 20;

    private readonly InMemoryDalService _dal = new(Guid.NewGuid().ToString());
    private readonly IncidentResponsePlansController _controller;

    public IncidentResponsePlanDeletionTest()
    {
        _controller = ResolveController<IncidentResponsePlansController>(s =>
        {
            s.AddSingleton<IDalService>(_dal);
            foreach (var type in typeof(IncidentResponsePlansService).GetConstructors().Single().GetParameters()
                         .Select(p => p.ParameterType).Where(t => t != typeof(IDalService) && t != typeof(Serilog.ILogger)))
                s.AddSingleton(type, Substitute.For([type], []));
            s.AddSingleton<IIncidentResponsePlansService, IncidentResponsePlansService>();
        });

        using var db = _dal.GetContext();
        db.IncidentResponsePlans.AddRange(Plan(1), Plan(2));
        db.IncidentResponsePlanTasks.AddRange(Task(11, 1), Task(21, 2));
        db.SaveChanges();
    }

    private static IncidentResponsePlan Plan(int id) => new()
    {
        Id = id, Name = "Plan " + id, Description = "d", CreationDate = new DateTime(2026, 1, 1), LastUpdate = new DateTime(2026, 1, 1)
    };

    private static IncidentResponsePlanTask Task(int id, int planId) => new() { Id = id, PlanId = planId, Name = "Task " + id };

    private void SeedRisk(int id, int entityId, int planId)
    {
        using var db = _dal.GetContext(bypassEntityScope: true);
        db.Risks.Add(new Risk
        {
            Id = id, Subject = "Risk " + id, Status = "New", ReferenceId = "", Assessment = "", Notes = "", RiskCatalogMapping = "",
            ThreatCatalogMapping = "", EntityId = entityId, IncidentResponsePlanId = planId
        });
        db.SaveChanges();
    }

    private List<int> StoredTasks()
    {
        using var db = _dal.GetContext(bypassEntityScope: true);
        return db.IncidentResponsePlanTasks.Select(t => t.Id).OrderBy(id => id).ToList();
    }

    private List<int> StoredPlans()
    {
        using var db = _dal.GetContext(bypassEntityScope: true);
        return db.IncidentResponsePlans.Select(p => p.Id).OrderBy(id => id).ToList();
    }

    private static int? StatusOf(IActionResult answer) => (answer as IStatusCodeActionResult)?.StatusCode;

    [Fact]
    public async Task TestATaskOfAnotherPlanIsNotFoundAndNotDeleted()
    {
        var answer = await _controller.DeleteTaskAsync(1, 21);

        Assert.Equal(404, StatusOf(answer));
        Assert.Equal(new[] { 11, 21 }, StoredTasks());
    }

    [Fact]
    public async Task TestATaskIsDeletedThroughItsOwnPlanAndAMissingOneIsNotFound()
    {
        Assert.IsType<OkResult>(await _controller.DeleteTaskAsync(1, 11));
        Assert.Equal(404, StatusOf(await _controller.DeleteTaskAsync(1, 11)));

        Assert.Equal(new[] { 21 }, StoredTasks());
    }

    [Fact]
    public async Task TestAPlanARiskOutsideTheCallersScopePointsToIsRefusedAndKept()
    {
        SeedRisk(5, Theirs, planId: 1);
        _dal.Scope = EntityScope.ForEntities([Mine]);

        var answer = await _controller.DeleteAsync(1);

        Assert.Equal(409, StatusOf(answer));
        Assert.Equal(new[] { 1, 2 }, StoredPlans());
        // The answer says neither which risk nor how many: the caller may not see it.
        Assert.IsType<ConflictResult>(answer);
    }

    [Fact]
    public async Task TestAPlanOnlyRisksInTheCallersScopePointToIsDeletedAsTheRisksScreenDoes()
    {
        SeedRisk(5, Mine, planId: 1);
        SeedRisk(6, Theirs, planId: 2);
        _dal.Scope = EntityScope.ForEntities([Mine]);

        Assert.IsType<OkResult>(await _controller.DeleteAsync(1));

        Assert.Equal(new[] { 2 }, StoredPlans());
    }

    [Fact]
    public async Task TestAMissingPlanIsNotFound()
    {
        Assert.Equal(404, StatusOf(await _controller.DeleteAsync(99)));
    }
}
