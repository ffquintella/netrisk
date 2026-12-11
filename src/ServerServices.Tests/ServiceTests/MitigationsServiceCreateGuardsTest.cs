using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Model.Exceptions;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T500 (S67): <c>POST /Mitigations</c> needs only <c>plan_mitigations</c>, so it must neither reopen a closed risk nor add
/// a second plan beside the one the residual job reads. The in-memory provider enforces no unique index, so a save
/// interceptor stands in for the concurrent writer that MariaDB's <c>uq_mitigations_risk_id</c> stops; the real index is
/// exercised by <c>DAL.IntegrationTests/MitigationsUniqueRiskIdTests</c>.
/// </summary>
[TestSubject(typeof(MitigationsService))]
public class MitigationsServiceCreateGuardsTest
{
    private const int RiskId = 1;
    private const int ClosureId = 5;

    private readonly InMemoryDatabaseRoot _root = new();
    private readonly string _name = Guid.NewGuid().ToString();
    private readonly Racer _racer = new();
    private readonly MitigationsService _service;

    public MitigationsServiceCreateGuardsTest()
    {
        _service = new MitigationsService(Substitute.For<Serilog.ILogger>(), new RacingDal(Options(_racer)),
            Substitute.For<IRolesService>());
    }

    private DbContextOptions<NRDbContext> Options(IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<NRDbContext>().UseInMemoryDatabase(_name, _root);
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return builder.Options;
    }

    /// <summary>A context with no racer: the concurrent writer's connection, and the test's eyes.</summary>
    private AuditableContext Plain() => new(Options());

    private void SeedRisk(string status, int? closeId = null, Mitigation? mitigation = null)
    {
        using var db = Plain();
        db.Risks.Add(new Risk
        {
            Id = RiskId, Status = status, CloseId = closeId, Subject = "S", ReferenceId = "R", Assessment = "",
            Notes = "", RiskCatalogMapping = "", ThreatCatalogMapping = ""
        });
        if (mitigation is not null) db.Mitigations.Add(mitigation);
        db.SaveChanges();
    }

    private (Risk Risk, int Mitigations) Read()
    {
        using var db = Plain();
        return (db.Risks.AsNoTracking().Single(r => r.Id == RiskId), db.Mitigations.Count(m => m.RiskId == RiskId));
    }

    private static Mitigation Plan(int percent = 100)
    {
        var mitigation = MitigationsServiceInMemoryTest.NewMitigation(0, RiskId);
        mitigation.MitigationPercent = percent;
        return mitigation;
    }

    [Theory]
    [InlineData("New")]
    [InlineData("Mitigation Planned")]
    [InlineData("Mgmt Reviewed")]
    public void TestCreatePlansTheFirstMitigationOfAnOpenRisk(string status)
    {
        SeedRisk(status);

        var created = _service.Create(Plan(40));

        var (risk, count) = Read();
        Assert.True(created.Id > 0);
        Assert.Equal(1, count);
        Assert.Equal("Mitigation Planned", risk.Status);
        Assert.Equal(created.Id, risk.MitigationId);
    }

    [Theory]
    [InlineData("Closed")]
    [InlineData("closed")]
    [InlineData(" Closed ")]
    public void TestCreateRefusesAClosedRiskAndDoesNotReopenIt(string status)
    {
        SeedRisk(status, closeId: ClosureId);

        var refused = Assert.Throws<InvalidStateTransitionException>(() => _service.Create(Plan()));

        Assert.Equal("Mitigation Planned", refused.ToState);
        var (risk, count) = Read();
        Assert.Equal(status, risk.Status);
        Assert.Equal(ClosureId, risk.CloseId);
        Assert.Null(risk.MitigationId);
        Assert.Equal(0, count);
    }

    [Fact]
    public void TestCreateRefusesASecondMitigationAndKeepsTheFirst()
    {
        var first = MitigationsServiceInMemoryTest.NewMitigation(7, RiskId);
        first.MitigationPercent = 20;
        SeedRisk("Mgmt Reviewed", mitigation: first);

        var refused = Assert.Throws<DataAlreadyExistsException>(() => _service.Create(Plan()));

        Assert.Equal("mitigations", refused.TableName);
        Assert.Equal(RiskId.ToString(), refused.Identification);
        var (risk, count) = Read();
        Assert.Equal(1, count);
        Assert.Equal("Mgmt Reviewed", risk.Status);
        using var db = Plain();
        Assert.Equal(20, db.Mitigations.Single(m => m.RiskId == RiskId).MitigationPercent);
    }

    [Fact]
    public void TestCreateLosingTheRaceOnTheUniqueIndexIsAConflictAndWritesNothing()
    {
        SeedRisk("New");
        _racer.When = context => context.ChangeTracker.Entries<Mitigation>().Any(e => e.State == EntityState.Added);
        _racer.Winner = () =>
        {
            using var db = Plain();
            db.Mitigations.Add(MitigationsServiceInMemoryTest.NewMitigation(9, RiskId));
            db.SaveChanges();
        };
        _racer.Message = $"Duplicate entry '{RiskId}' for key '{MitigationsService.UniqueRiskIndex}'";

        Assert.Throws<DataAlreadyExistsException>(() => _service.Create(Plan()));

        var (risk, count) = Read();
        Assert.Equal(1, _racer.Thrown);
        Assert.Equal(1, count);
        Assert.Equal("New", risk.Status);
        Assert.Null(risk.MitigationId);
    }

    [Fact]
    public void TestCreateFailureOnAnotherIndexIsNotTakenForTheRace()
    {
        SeedRisk("New");
        _racer.When = context => context.ChangeTracker.Entries<Mitigation>().Any(e => e.State == EntityState.Added);
        _racer.Message = "Duplicate entry '1' for key 'PRIMARY'";

        Assert.Throws<DbUpdateException>(() => _service.Create(Plan()));

        var (risk, count) = Read();
        Assert.Equal(0, count);
        Assert.Equal("New", risk.Status);
    }

    private sealed class RacingDal(DbContextOptions<NRDbContext> options) : IDalService
    {
        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) => new(options);

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>Fails the first matching save, after letting <see cref="Winner"/> write, the way MariaDB's 1062 does.</summary>
    private sealed class Racer : SaveChangesInterceptor
    {
        public Func<DbContext, bool>? When { get; set; }

        public Action? Winner { get; set; }

        public string Message { get; set; } = string.Empty;

        public int Thrown { get; private set; }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Race(eventData.Context);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Race(eventData.Context);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        private void Race(DbContext? context)
        {
            if (context is null || Thrown > 0 || When is null || !When(context)) return;

            Thrown++;
            Winner?.Invoke();
            throw new DbUpdateException("An error occurred while saving the entity changes.",
                new InvalidOperationException(Message));
        }
    }
}
