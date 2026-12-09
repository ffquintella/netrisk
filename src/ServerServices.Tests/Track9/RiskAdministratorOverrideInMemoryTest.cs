using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Model.Entities;
using Model.Exceptions;
using Model.Governance;
using Model.Risks;
using Model.RiskFlags;
using NSubstitute;
using ServerServices.Filtering;
using ServerServices.Governance;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track9;

/// <summary>T496 (S66): the organisation the override tests start from, and the reads they assert with.</summary>
public abstract class RiskAdministratorOverrideTestBase : InMemoryServiceTestBase
{
    internal const int Administrator = 1, Holder = 2, RoleHolder = 3, Owner = 4, RiskId = 1;
    internal const string Justification = "  The board accepted the residual exposure on 2026-12-01 (minute 42).  ";

    protected readonly INotificationEventPublisher _publisher = Substitute.For<INotificationEventPublisher>();

    protected RiskAdministratorOverrideTestBase(Func<string, IDalService>? dalOverride) : base(dalOverride)
    {
        // Through the services' own store: an override DAL with its own options is its own in-memory database.
        using var ctx = Dal.GetContext(bypassEntityScope: true);
        SeedOrganisation(ctx);
        ctx.SaveChanges();
    }

    private IDalService Dal => GetService<IDalService>();

    protected AuditableContext Read() => Dal.GetContext(bypassEntityScope: true);

    internal static void SeedOrganisation(AuditableContext ctx)
    {
        var key = new Permission { Id = 900, Key = RiskAdministratorPermission.PermissionKey, Name = "ra", Description = "" };
        ctx.Permissions.Add(key);
        ctx.Roles.Add(new Role { Value = 50, Name = "Risk office", Permissions = [key] });
        ctx.Users.Add(NewUser(Administrator, "admin", admin: true));
        var holder = NewUser(Holder, "holder");
        holder.Permissions.Add(key);
        ctx.Users.Add(holder);
        var roleHolder = NewUser(RoleHolder, "roleholder");
        roleHolder.RoleId = 50;
        ctx.Users.Add(roleHolder);
        ctx.Users.Add(NewUser(Owner, "owner"));
        ctx.Risks.Add(new Risk
        {
            Id = RiskId, Status = "New", Subject = "Pump controller", ReferenceId = "R-1", Assessment = "", Notes = "",
            RiskCatalogMapping = "", ThreatCatalogMapping = "", Owner = Owner, Manager = Owner, SubmittedBy = Owner,
            SubmissionDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), LastUpdate = DateTime.UtcNow
        });
        ctx.RiskScorings.Add(new RiskScoring
            { Id = RiskId, ScoringMethod = 1, CalculatedRisk = 9f, ResidualRisk = 7f, ClassicImpact = 3, ClassicLikelihood = 3 });
    }

    private static User NewUser(int id, string login, bool admin = false) => new()
    {
        Value = id, Name = login, Login = login, Enabled = true, Admin = admin, Type = "local", Salt = "s",
        Password = Encoding.UTF8.GetBytes("p"), Email = $"{login}@example.test"
    };

    /// <summary>The real service graph, with only the notification publisher observed.</summary>
    protected IRisksService Risks => RisksWith(GetService<IRiskWorkflowService>());

    protected IRisksService RisksWith(IRiskWorkflowService workflow) => new RisksService(GetService<IDalService>(),
        GetService<IRolesService>(), GetService<IEntityFilterMapperProvider>(), GetService<IUsersService>(), _publisher,
        workflow);

    protected Task DeclareHumanSafetyAsync() => GetService<IRiskFlagsService>().DeclareAsync(RiskId, RiskFlagCode.HumanSafety,
        new RiskFlagDeclarationRequest { Reason = "The pump controller doses patients." }, Owner);

    protected Risk Closing()
    {
        using var ctx = Read();
        var risk = ctx.Risks.AsNoTracking().Single(r => r.Id == RiskId);
        risk.Status = RiskWorkflowService.StatusClosed;
        return risk;
    }

    protected string Status()
    {
        using var ctx = Read();
        return ctx.Risks.AsNoTracking().Single(r => r.Id == RiskId).Status;
    }

    protected List<AuditLog> OverrideRows()
    {
        using var ctx = Read();
        return ctx.AuditLogs.AsNoTracking().Where(a => a.Field.StartsWith(GovernanceOverrideAudit.FieldPrefix))
            .OrderBy(a => a.Id).ToList();
    }

    protected void AddReview(int review, bool countersignaturePending)
    {
        using var ctx = Read();
        ctx.MgmtReviews.Add(new MgmtReview
    {
        Id = 1, RiskId = RiskId, Reviewer = Administrator, Review = review, NextStep = NextStepCodes.AcceptUntilNextReview,
        Comments = "", SubmissionDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), NextReview = new DateOnly(2026, 8, 1),
        RequiresCountersignature = countersignaturePending
    });
        ctx.SaveChanges();
    }

}

/// <summary>
/// T496 (S66): the governance override of a direct <c>risk_administrator</c> holder, through the real close path
/// (<c>RisksService.SaveRiskAsync</c>, <c>RiskWorkflowService</c>, <c>RiskFlagsService</c>, the audit interceptor) on an
/// EF in-memory store. Each rule is asserted from the refusing side too: the permission alone changes nothing, the
/// administrator flag and a role's grant do not count, and the record is part of the close or nothing is.
/// </summary>
[TestSubject(typeof(RisksService))]
public class RiskAdministratorOverrideInMemoryTest() : RiskAdministratorOverrideTestBase(null)
{
    /// <summary>Rule 1: holding the permission changes nothing on an ordinary close — Gate A still refuses it.</summary>
    [Fact]
    public async Task TestHoldingThePermissionAloneChangesNothing()
    {
        await DeclareHumanSafetyAsync();
        Assert.True(await Risks.HoldsRiskAdministratorAsync(Holder));

        var ex = await Assert.ThrowsAsync<RuleBrokenException>(() => Risks.SaveRiskAsync(Closing()));

        Assert.Equal(RiskFlagsService.GateARule, ex.RuleName);
        Assert.Equal("New", Status());
        Assert.Empty(OverrideRows());
    }

    /// <summary>
    /// The override closes past Gate A and the missing review, records each rule in the save that closed the risk (one
    /// correlation id with the status row), and raises risk.gate_a.
    /// </summary>
    [Fact]
    public async Task TestADirectHolderClosesPastGateAAndTheMissingReviewAndEachIsRecorded()
    {
        await DeclareHumanSafetyAsync();

        await Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim()));

        Assert.Equal("Closed", Status());
        var rows = OverrideRows();
        Assert.Equal(new[]
        {
            GovernanceOverrideAudit.FieldOf(GovernanceOverrideRules.GateA),
            GovernanceOverrideAudit.FieldOf(GovernanceOverrideRules.NoReviewOrAcceptance)
        }, rows.Select(r => r.Field));
        Assert.All(rows, r =>
        {
            Assert.Equal(nameof(Risk), r.EntityType);
            Assert.Equal(RiskId, r.EntityId);
            Assert.Equal(Holder, r.UserId);
            Assert.Equal(Justification.Trim(), r.NewValue);
            Assert.InRange(r.OccurredAt, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));
        });
        Assert.Contains("flag 1", rows[0].OldValue);
        Assert.Contains("management review", rows[1].OldValue);

        using (var ctx = Read())
        {
            var statusRow = ctx.AuditLogs.AsNoTracking().Single(a => a.EntityType == nameof(Risk) && a.Field == "Status");
            Assert.Equal("Closed", statusRow.NewValue);
            Assert.All(rows, r => Assert.Equal(statusRow.CorrelationId, r.CorrelationId));
        }

        await _publisher.Received(1).RiskGateAEscalatedAsync(Arg.Is<Risk>(r => r.Id == RiskId), Arg.Any<double?>(),
            Arg.Is<IReadOnlyList<string>>(c => c.Any(x => x.Contains("flag 1"))),
            Arg.Is<string>(s => s.Contains("overridden") && s.Contains("minute 42")));
    }

    public static TheoryData<int, bool, string[]> StateMachineRules() => new()
    {
        { ReviewCodes.ApproveRisk, true, [GovernanceOverrideRules.CountersignaturePending] },
        { ReviewCodes.RequestRiskReview, false, [GovernanceOverrideRules.ReviewRequested] },
        { ReviewCodes.RequestRiskReview, true, [GovernanceOverrideRules.CountersignaturePending, GovernanceOverrideRules.ReviewRequested] }
    };

    /// <summary>Each state-machine rule is lifted and named; without Gate A nothing is notified.</summary>
    [Theory]
    [MemberData(nameof(StateMachineRules))]
    public async Task TestEachStateMachineRuleIsLiftedAndRecorded(int review, bool countersignaturePending, string[] rules)
    {
        AddReview(review, countersignaturePending);
        await Assert.ThrowsAsync<InvalidStateTransitionException>(() => Risks.SaveRiskAsync(Closing()));

        await Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim()));

        Assert.Equal("Closed", Status());
        Assert.Equal(rules.Select(GovernanceOverrideAudit.FieldOf), OverrideRows().Select(r => r.Field));
        await _publisher.DidNotReceiveWithAnyArgs().RiskGateAEscalatedAsync(default!, default, default!, default!);
    }

    /// <summary>Rule 3: the administrator flag does not imply the permission, so an administrator without the grant is refused.</summary>
    [Fact]
    public async Task TestAnAdministratorWithoutTheDirectGrantIsRefused()
    {
        await DeclareHumanSafetyAsync();
        Assert.False(await Risks.HoldsRiskAdministratorAsync(Administrator));

        var ex = await Assert.ThrowsAsync<PermissionInvalidException>(() =>
            Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Administrator, Justification.Trim())));

        Assert.Equal(RiskAdministratorPermission.PermissionKey, ex.Permission);
        Assert.Equal("New", Status());
        Assert.Empty(OverrideRows());
    }

    /// <summary>A grant through a role does not count: only a grant made directly to the user does.</summary>
    [Fact]
    public async Task TestARoleGrantDoesNotCount()
    {
        Assert.False(await Risks.HoldsRiskAdministratorAsync(RoleHolder));

        await Assert.ThrowsAsync<PermissionInvalidException>(() =>
            Risks.SaveRiskAsync(Closing(), new GovernanceOverride(RoleHolder, Justification.Trim())));

        Assert.Equal("New", Status());
    }

    [Theory]
    [InlineData("")]
    [InlineData("          ")]
    [InlineData(" too short ")]
    [InlineData(null)]
    [InlineData("Board minute 42\n[16:09:44 WRN] BREAK-GLASS: forged line")]
    [InlineData("Board minute 42\r\nsecond line")]
    [InlineData("Board minute 42 \u202E24 etunim")]
    [InlineData("Board minute\u200B 42")]
    [InlineData("Board minute 42\u0007")]
    public async Task TestAJustificationOutOfBoundsIsRefused(string? justification)
    {
        justification ??= new string('a', RiskAdministratorPermission.JustificationMaxLength + 1);

        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, justification)));

        Assert.Equal("New", Status());
        Assert.Empty(OverrideRows());
    }

    /// <summary>
    /// Only Gate A's refusal is caught during the evaluation: any other rule raised there propagates, so the override
    /// cannot lift anything outside the four (RiskWorkflowService.EvaluateCloseForOverrideAsync's exception filter).
    /// </summary>
    [Fact]
    public async Task TestARuleOutsideTheFourIsNotLifted()
    {
        var flags = Substitute.For<IRiskFlagsService>();
        flags.EnsureGateAAllowsAsync(RiskId, GateAAction.Close)
            .Returns(Task.FromException<GateAEvaluationDto>(new RuleBrokenException("Another rule refuses.", "some_other_rule")));
        var workflow = new RiskWorkflowService(GetService<Serilog.ILogger>(), GetService<IDalService>(), flags);

        var ex = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            RisksWith(workflow).SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim())));

        Assert.Equal("some_other_rule", ex.RuleName);
        Assert.Equal("New", Status());
        Assert.Empty(OverrideRows());
    }

    [Fact]
    public async Task TestTheOverrideAppliesToClosingOnly()
    {
        var risk = Closing();
        risk.Status = RiskWorkflowService.StatusMitigationPlanned;

        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            Risks.SaveRiskAsync(risk, new GovernanceOverride(Holder, Justification.Trim())));

        Assert.Equal("New", Status());
    }

    /// <summary>With nothing to lift the close is an ordinary one: nothing recorded as overridden, nothing notified.</summary>
    [Fact]
    public async Task TestAnOverrideWithNothingToLiftIsAnOrdinaryClose()
    {
        AddReview(ReviewCodes.ApproveRisk, countersignaturePending: false);

        await Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim()));

        Assert.Equal("Closed", Status());
        Assert.Empty(OverrideRows());
        await _publisher.DidNotReceiveWithAnyArgs().RiskGateAEscalatedAsync(default!, default, default!, default!);
    }
}

/// <summary>
/// T496 (S66), rule 5: the override's record and the status change are one save. When the record cannot be written the
/// save fails whole, so the risk stays open — the override fails closed. The failure is injected by an interceptor that
/// refuses only a save carrying an override row, so the same close without one would succeed.
/// </summary>
[TestSubject(typeof(RisksService))]
public class RiskAdministratorOverrideAuditFailureTest : RiskAdministratorOverrideTestBase
{
    public RiskAdministratorOverrideAuditFailureTest() : base(name => new FailingOverrideAuditDalService(name))
    {
    }

    [Fact]
    public async Task TestAFailingAuditWriteClosesNothing()
    {
        await DeclareHumanSafetyAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim())));

        Assert.Equal("New", Status());
        Assert.Empty(OverrideRows());
    }

    private sealed class FailingOverrideAuditDalService(string databaseName) : IDalService
    {
        private readonly DbContextOptions<NRDbContext> _options = new DbContextOptionsBuilder<NRDbContext>()
            .UseInMemoryDatabase(databaseName).AddInterceptors(new RefuseOverrideRows()).Options;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(_options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    private sealed class RefuseOverrideRows : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<AuditLog>()
                .Any(e => e.Entity.Field.StartsWith(GovernanceOverrideAudit.FieldPrefix, StringComparison.Ordinal)))
                throw new InvalidOperationException("audit_logs is unavailable");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

/// <summary>
/// T496 (S66), rule 5: the override's rows and the status change are written by one <c>SaveChanges</c> — the save that
/// carries the interceptor's <c>Status → Closed</c> row carries every override row, and no other save carries any.
/// Recorded per successful save by an interceptor that lists the audit rows each save inserted.
/// </summary>
[TestSubject(typeof(RisksService))]
public class RiskAdministratorOverrideSingleSaveTest : RiskAdministratorOverrideTestBase
{
    private readonly SaveRecorder _recorder;

    public RiskAdministratorOverrideSingleSaveTest() : this(new SaveRecorder())
    {
    }

    private RiskAdministratorOverrideSingleSaveTest(SaveRecorder recorder) : base(name => new RecordingDalService(name, recorder)) =>
        _recorder = recorder;

    [Fact]
    public async Task TestTheStatusChangeAndTheOverrideRowsAreOneSave()
    {
        await DeclareHumanSafetyAsync();

        await Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim()));

        var saves = _recorder.Saves.ToList();
        var closing = Assert.Single(saves, rows => rows.Contains("Risk.Status=Closed"));
        Assert.Contains("Risk." + GovernanceOverrideAudit.FieldOf(GovernanceOverrideRules.GateA), closing);
        Assert.Contains("Risk." + GovernanceOverrideAudit.FieldOf(GovernanceOverrideRules.NoReviewOrAcceptance), closing);
        Assert.Single(saves, rows => rows.Any(r => r.Contains(GovernanceOverrideAudit.FieldPrefix)));
    }

    private sealed class RecordingDalService(string databaseName, SaveRecorder recorder) : IDalService
    {
        private readonly DbContextOptions<NRDbContext> _options = new DbContextOptionsBuilder<NRDbContext>()
            .UseInMemoryDatabase(databaseName).AddInterceptors(recorder).Options;

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false) =>
            new(_options) { EntityScope = EntityScope.Unrestricted };

        public EntityScope GetCurrentEntityScope() => EntityScope.Unrestricted;
    }

    /// <summary>For each successful save, the audit rows it inserted: <c>EntityType.Field</c>, and <c>=NewValue</c> for Status.</summary>
    private sealed class SaveRecorder : SaveChangesInterceptor
    {
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<DbContext, HashSet<AuditLog>> _before = new();
        public System.Collections.Concurrent.ConcurrentQueue<List<string>> Saves { get; } = new();

        private void Before(DbContext context) =>
            _before.AddOrUpdate(context, context.ChangeTracker.Entries<AuditLog>()
                .Where(e => e.State == EntityState.Unchanged).Select(e => e.Entity)
                .ToHashSet(ReferenceEqualityComparer.Instance as IEqualityComparer<AuditLog>));

        private void After(DbContext context)
        {
            _before.TryGetValue(context, out var before);
            Saves.Enqueue(context.ChangeTracker.Entries<AuditLog>()
                .Where(e => before is null || !before.Contains(e.Entity))
                .Select(e => e.Entity.Field == "Status"
                    ? $"{e.Entity.EntityType}.Status={e.Entity.NewValue}"
                    : $"{e.Entity.EntityType}.{e.Entity.Field}")
                .ToList());
        }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Before(eventData.Context!);
            return base.SavingChanges(eventData, result);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Before(eventData.Context!);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            After(eventData.Context!);
            return base.SavedChanges(eventData, result);
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            After(eventData.Context!);
            return base.SavedChangesAsync(eventData, result, cancellationToken);
        }
    }
}

/// <summary>Serial: it swaps the process-wide Serilog logger to read the BREAK-GLASS line.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class StaticLogCaptureCollection
{
    public const string Name = "Static Serilog capture";
}

/// <summary>
/// T496 (S66), finding 1: the BREAK-GLASS line names the user, the risk and the rules, never the justification — user
/// text has no place in a plain-text log line, and it is already in <c>audit_logs</c>.
/// </summary>
[TestSubject(typeof(RisksService))]
[Collection(StaticLogCaptureCollection.Name)]
public class RiskAdministratorOverrideLogLineTest() : RiskAdministratorOverrideTestBase(null)
{
    [Fact]
    public async Task TestTheBreakGlassLineCarriesNoJustification()
    {
        AddReviewRequestingAnotherReview();
        var events = new System.Collections.Concurrent.ConcurrentQueue<Serilog.Events.LogEvent>();
        var previous = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new QueueSink(events)).CreateLogger();
        try
        {
            await Risks.SaveRiskAsync(Closing(), new GovernanceOverride(Holder, Justification.Trim()));
        }
        finally
        {
            Serilog.Log.Logger = previous;
        }

        var line = Assert.Single(events, e => e.MessageTemplate.Text.StartsWith("BREAK-GLASS", StringComparison.Ordinal));
        Assert.Contains(GovernanceOverrideRules.ReviewRequested, line.RenderMessage());
        Assert.DoesNotContain("minute 42", line.RenderMessage());
        Assert.DoesNotContain(line.Properties.Values, v => v.ToString().Contains("minute 42"));
    }

    private void AddReviewRequestingAnotherReview() => AddReview(ReviewCodes.RequestRiskReview, countersignaturePending: false);

    private sealed class QueueSink(System.Collections.Concurrent.ConcurrentQueue<Serilog.Events.LogEvent> events)
        : Serilog.Core.ILogEventSink
    {
        public void Emit(Serilog.Events.LogEvent logEvent) => events.Enqueue(logEvent);
    }
}
