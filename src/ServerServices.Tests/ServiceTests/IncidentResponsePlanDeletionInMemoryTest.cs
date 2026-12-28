using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T658: what <see cref="IIncidentResponsePlansService"/> refuses to delete. A plan has no entity of its own, so any plan
/// permission reaches every plan; a risk outside the caller's scope that points to it would lose it by <c>SetNull</c>,
/// which only an unscoped check can see. A task is deleted only through the plan it belongs to.
/// </summary>
[TestSubject(typeof(IncidentResponsePlansService))]
public class IncidentResponsePlanDeletionInMemoryTest : InMemoryServiceTestBase
{
    private const int Acme = 7, Law = 8;
    private static readonly User Caller = new() { Value = 1, Name = "Ann", Type = "local", Lang = "en" };
    private readonly IIncidentResponsePlansService _svc;

    public IncidentResponsePlanDeletionInMemoryTest()
    {
        _svc = GetService<IIncidentResponsePlansService>();
        SeedUnscoped(ctx =>
        {
            ctx.IncidentResponsePlans.AddRange(NewPlan(1), NewPlan(2), NewPlan(3), NewPlan(4));
            ctx.IncidentResponsePlanTasks.AddRange(NewTask(11, 1), NewTask(21, 2));
            ctx.Risks.AddRange(NewRisk(100, Acme, plan: 1), NewRisk(101, Law, plan: 2), NewRisk(102, null, plan: 3));
        });
        ScopeTo(Acme);
    }

    private static IncidentResponsePlan NewPlan(int id) => new()
    {
        Id = id, Name = "Plan " + id, Description = "d", CreationDate = new DateTime(2026, 1, 1),
        LastUpdate = new DateTime(2026, 1, 1)
    };

    private static IncidentResponsePlanTask NewTask(int id, int planId) => new() { Id = id, PlanId = planId, Name = "Task " + id };

    private static Risk NewRisk(int id, int? entityId, int plan) => new()
    {
        Id = id, Status = "New", Subject = "Risk " + id, ReferenceId = "", ControlNumber = "", Assessment = "", Notes = "",
        RiskCatalogMapping = "", ThreatCatalogMapping = "", EntityId = entityId, IncidentResponsePlanId = plan
    };

    [Theory]
    [InlineData(2)] // a risk of another entity
    [InlineData(3)] // a risk with no entity, which only an unrestricted caller sees
    public async Task TestAPlanARiskOutsideTheCallersScopePointsToIsRefusedAndKept(int planId)
    {
        var refusal = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.DeleteAsync(planId, Caller));

        Assert.Equal(IncidentResponsePlansService.PlanUsedOutsideScopeRule, refusal.RuleName);
        ScopeToEverything();
        await using var ctx = OpenContext();
        Assert.Contains(ctx.IncidentResponsePlans.ToList(), p => p.Id == planId);
        Assert.Contains(ctx.Risks.ToList(), r => r.IncidentResponsePlanId == planId);
    }

    [Theory]
    [InlineData(1)] // the risk is in scope: the Risks screen deletes the plan of the risk it shows
    [InlineData(4)] // no risk points to it
    public async Task TestAPlanNoRiskOutsideTheCallersScopePointsToIsDeleted(int planId)
    {
        await _svc.DeleteAsync(planId, Caller);

        await using var ctx = OpenContext();
        Assert.DoesNotContain(ctx.IncidentResponsePlans.ToList(), p => p.Id == planId);
    }

    [Fact]
    public async Task TestACallerWithNoScopeRestrictionDeletesAPlanInUse()
    {
        ScopeToEverything();

        await _svc.DeleteAsync(2, Caller);

        await using var ctx = OpenContext();
        Assert.DoesNotContain(ctx.IncidentResponsePlans.ToList(), p => p.Id == 2);
    }

    [Fact]
    public async Task TestATaskIsDeletedOnlyThroughThePlanItBelongsTo()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteTaskAsync(1, 21));
        await using (var kept = OpenContext())
            Assert.Equal(new[] { 11, 21 }, kept.IncidentResponsePlanTasks.Select(t => t.Id).OrderBy(i => i).ToArray());

        await _svc.DeleteTaskAsync(2, 21);

        await using var ctx = OpenContext();
        Assert.Equal(11, Assert.Single(ctx.IncidentResponsePlanTasks.ToList()).Id);
    }
}
