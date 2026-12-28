using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Auditing;
using DAL.Context;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ServerServices.Interfaces;
using ServerServices.Services;
using ServerServices.Tests.Mock;
using ServerServices.Tests.ServiceTests;
using Xunit;

namespace ServerServices.Tests.Track8;

/// <summary>
/// T658: every deletion an agent tool can cause leaves a durable delete row that names who did it, agent included. Before,
/// a finding, an assessment, a run, a response plan and a plan's task reached only the 90-day JSON <c>audit</c> table, and
/// what the database removed with a risk left nothing at all.
/// </summary>
[TestSubject(typeof(CascadeDeletionTrail))]
[TestSubject(typeof(GovernanceAuditInterceptor))]
public class DeletionAuditTrailInMemoryTest : InMemoryServiceTestBase
{
    private const string Agent = "ann via agent claude-code";
    private const string Private = "free text about a person";
    private const int Unit = 7, OtherUnit = 8, RiskId = 1, OtherRiskId = 2;
    private static readonly DateTime When = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static ActingDal? _building;
    private readonly ActingDal _dal;

    public DeletionAuditTrailInMemoryTest() : base(name => _building = new ActingDal(name))
    {
        _dal = _building!;
    }

    /// <summary>The DAL service of a request an agent tool sent for a user: the actor <c>AgentAttribution</c> gives it.</summary>
    private sealed class ActingDal(string databaseName) : IDalService
    {
        private readonly InMemoryDalService _inner = new(databaseName);

        public void ScopeTo(params int[] entityIds) => _inner.Scope = EntityScope.ForEntities(entityIds);

        public AuditableContext GetContext(bool withIdentity = true, bool bypassEntityScope = false)
        {
            var context = _inner.GetContext(withIdentity, bypassEntityScope);
            context.AuditActor = Agent;
            return context;
        }

        public EntityScope GetCurrentEntityScope() => _inner.GetCurrentEntityScope();
    }

    private List<AuditLog> Rows(params string[] types)
    {
        using var db = OpenContext();
        return db.AuditLogs.AsNoTracking().Where(a => types.Length == 0 || types.Contains(a.EntityType)).ToList();
    }

    private static Risk NewRisk(int id, int entityId = Unit) => new()
    {
        Id = id, Status = "New", Subject = $"Risk {id}", ReferenceId = "", Assessment = "", Notes = "",
        RiskCatalogMapping = "", ThreatCatalogMapping = "", EntityId = entityId, SubmissionDate = When, LastUpdate = When
    };

    private static IncidentResponsePlan NewPlan(int id) => new()
    {
        Id = id, Name = $"Plan {id}", Description = Private, Notes = Private, CreationDate = When, LastUpdate = When
    };

    // ---- the five types recorded for their removal only ---------------------------------------------------------------

    [Theory]
    [InlineData(nameof(Vulnerability), "Title=Outdated library", "EntityId=7")]
    [InlineData(nameof(Assessment), "Name=Supplier review", "EntityId=7")]
    [InlineData(nameof(AssessmentRun), "AssessmentId=20", "EntityId=7")]
    [InlineData(nameof(IncidentResponsePlan), "Name=Plan 40", "Status=0")]
    [InlineData(nameof(IncidentResponsePlanTask), "Name=Isolate the server", "PlanId=40")]
    public async Task TestADeletionLeavesOneDurableRowNamingTheAgentAndWhatWasDeletedWithoutItsFreeText(string type,
        string what, string where)
    {
        Seed(ctx =>
        {
            ctx.Vulnerabilities.Add(new Vulnerability
            {
                Id = 10, Title = "Outdated library", Description = Private, Comments = Private, Details = Private,
                EntityId = Unit, FirstDetection = When, LastDetection = When
            });
            ctx.Assessments.Add(new Assessment { Id = 20, Name = "Supplier review", EntityId = Unit, Created = When });
            ctx.AssessmentRuns.Add(new AssessmentRun { Id = 30, AssessmentId = 20, EntityId = Unit, Comments = Private });
            ctx.IncidentResponsePlans.Add(NewPlan(40));
            ctx.IncidentResponsePlanTasks.Add(new IncidentResponsePlanTask
            {
                Id = 50, PlanId = 40, Name = "Isolate the server", Description = Private, Notes = Private
            });
        });
        await using (var db = OpenContext())
        {
            (await db.Vulnerabilities.SingleAsync()).Title = "Outdated library";
            (await db.Vulnerabilities.SingleAsync()).Severity = "4";
            (await db.IncidentResponsePlans.SingleAsync()).Status = 0;
            await db.SaveChangesAsync();
        }
        // Creating and changing them is still not recorded: an import would write a row per finding.
        Assert.Empty(Rows(type));
        Assert.DoesNotContain(type, GovernanceAuditInterceptor.AuditedTypes);

        var id = 0;
        switch (type)
        {
            case nameof(Vulnerability): GetService<IVulnerabilitiesService>().Delete(id = 10); break;
            case nameof(AssessmentRun): GetService<IAssessmentsService>().DeleteRun(id = 30); break;
            case nameof(Assessment): GetService<IAssessmentsService>().DeleteAssessment(id = 20); break;
            case nameof(IncidentResponsePlan):
                await GetService<IIncidentResponsePlansService>().DeleteAsync(id = 40, new User { Value = 1, Name = "Ann" });
                break;
            case nameof(IncidentResponsePlanTask):
                await GetService<IIncidentResponsePlansService>().DeleteTaskAsync(40, id = 50);
                break;
        }

        var row = Assert.Single(Rows(type));
        Assert.Equal((id, AuditLogAction.Delete, Agent), (row.EntityId, row.Action, row.Actor));
        Assert.Contains($"Id={id};", row.OldValue, StringComparison.Ordinal);
        Assert.Contains(what, row.OldValue, StringComparison.Ordinal);
        Assert.Contains(where, row.OldValue, StringComparison.Ordinal);
        Assert.Null(row.NewValue);
        Assert.DoesNotContain(Rows(), r => (r.OldValue + r.NewValue).Contains(Private, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestAPlansTasksAreRecordedWithIt()
    {
        Seed(ctx =>
        {
            ctx.IncidentResponsePlans.AddRange(NewPlan(40), NewPlan(41));
            ctx.IncidentResponsePlanTasks.AddRange(
                new IncidentResponsePlanTask { Id = 50, PlanId = 40, Name = "Isolate" },
                new IncidentResponsePlanTask { Id = 51, PlanId = 40, Name = "Restore" },
                new IncidentResponsePlanTask { Id = 52, PlanId = 41, Name = "Another plan's" });
        });

        await GetService<IIncidentResponsePlansService>().DeleteAsync(40, new User { Value = 1, Name = "Ann" });

        var plan = Assert.Single(Rows(nameof(IncidentResponsePlan)));
        var tasks = Rows(nameof(IncidentResponsePlanTask));
        Assert.Equal(new[] { 50, 51 }, tasks.Select(t => t.EntityId).Order());
        Assert.All(tasks, t => Assert.Equal((AuditLogAction.Delete, Agent, plan.CorrelationId), (t.Action, t.Actor, t.CorrelationId)));
    }

    // ---- T660–T662: a document, an evidence file and a timeline entry ---------------------------------------------------

    private static NrFile NewFile(int id, string uniqueName) => new()
    {
        Id = id, Name = Private + ".pdf", UniqueName = uniqueName, Type = "7", Size = 1234, Timestamp = When, User = 1,
        Content = [1, 2, 3], EntityId = Unit
    };

    /// <summary>What it hung off, its type and size, and who removed it; never the content, its name or an entry's text.</summary>
    [Fact]
    public async Task TestAFileOrATimelineEntryLeavesOneDurableRowThatNamesWhereItHungAndNeverItsNameOrText()
    {
        var ann = new User { Value = 1, Name = "Ann", Type = "local", Lang = "en" };
        Seed(ctx =>
        {
            ctx.Entities.Add(new Entity
            {
                Id = Unit, DefinitionName = Model.Entities.EntityDocumentPolicy.BusinessProcessDefinition, DefinitionVersion = "1", Status = "active", Created = When, Updated = When
            });
            ctx.Assessments.Add(new Assessment { Id = 20, Name = "Supplier review", EntityId = Unit, Created = When });
            ctx.AssessmentQuestions.Add(new AssessmentQuestion { Id = 21, AssessmentId = 20, Question = "Backups?" });
            ctx.AssessmentRuns.Add(new AssessmentRun { Id = 30, AssessmentId = 20, EntityId = Unit });
            ctx.AssessmentRunAnswers.Add(new AssessmentRunAnswer { Id = 31, AssessmentRunId = 30, AssessmentQuestionId = 21 });
            ctx.Incidents.Add(new Incident { Id = 70, Name = "I70", Description = "d", EntityId = Unit, Status = 1 });
            ctx.NrActions.Add(new NrAction
                { Id = 71, ObjectType = nameof(Incident), IncidentId = 70, UserId = 1, DateTime = When, Message = Private });
            var document = NewFile(80, "doc-80");
            document.DocumentedEntityId = Unit;
            var evidence = NewFile(81, "evidence-81");
            evidence.AssessmentRunAnswerId = 31;
            ctx.NrFiles.AddRange(document, evidence);
        });
        Assert.Empty(Rows(nameof(NrFile), nameof(NrAction)));

        await GetService<IEntityDocumentsService>().DeleteDocumentAsync(Unit, "doc-80", ann);
        await GetService<IAssessmentRunEvidenceService>().DeleteEvidenceAsync(30, 21, "evidence-81", ann);
        await GetService<IIncidentsService>().DeleteTimelineEntryAsync(70, 71, ann);

        var files = Rows(nameof(NrFile)).ToDictionary(r => r.EntityId);
        Assert.Equal(new[] { 80, 81 }, files.Keys.Order());
        Assert.Contains($"DocumentedEntityId={Unit}", files[80].OldValue, StringComparison.Ordinal);
        Assert.Contains("AssessmentRunAnswerId=31", files[81].OldValue, StringComparison.Ordinal);
        Assert.All(files.Values, r => Assert.Contains("Size=1234; Timestamp=2026-01-01", r.OldValue, StringComparison.Ordinal));
        var entry = Assert.Single(Rows(nameof(NrAction)));
        Assert.Equal(71, entry.EntityId);
        Assert.Contains("IncidentId=70", entry.OldValue, StringComparison.Ordinal);
        Assert.All(files.Values.Append(entry), r => Assert.Equal((AuditLogAction.Delete, Agent, null), (r.Action, r.Actor, r.NewValue)));
        Assert.All(files.Values.Append(entry), r =>
        {
            Assert.DoesNotContain(Private, r.OldValue, StringComparison.Ordinal);
            Assert.DoesNotContain("Name=", r.OldValue, StringComparison.Ordinal);
            Assert.DoesNotContain("Content=", r.OldValue, StringComparison.Ordinal);
            Assert.DoesNotContain("Message=", r.OldValue, StringComparison.Ordinal);
        });
    }

    // ---- what the database removes with a risk ------------------------------------------------------------------------

    /// <summary>
    /// The audited types under an <c>ON DELETE CASCADE</c> from <c>risks</c>, as <c>DB/Structure</c> declares them (the key
    /// that ties one to the risk, or to the row above it). Written out rather than read from the model, which is what the
    /// code under test reads.
    /// </summary>
    private static readonly (Type Type, string Key, int Parent)[] GoesWithTheRisk =
    [
        (typeof(MgmtReview), nameof(MgmtReview.RiskId), RiskId),
        (typeof(Mitigation), nameof(Mitigation.RiskId), RiskId),
        (typeof(MitigationTask), nameof(MitigationTask.MitigationId), IdOf<Mitigation>()),
        (typeof(MitigationEconomics), nameof(MitigationEconomics.MitigationId), IdOf<Mitigation>()),
        (typeof(MitigationDependency), nameof(MitigationDependency.MitigationId), IdOf<Mitigation>()),
        (typeof(RiskAcceptance), nameof(RiskAcceptance.RiskId), RiskId),
        (typeof(RiskReviewCampaignItem), nameof(RiskReviewCampaignItem.RiskId), RiskId),
        (typeof(RiskChainLink), nameof(RiskChainLink.RiskId), RiskId),
        (typeof(RiskAttackTechnique), nameof(RiskAttackTechnique.RiskId), RiskId),
        (typeof(RiskFlag), nameof(RiskFlag.RiskId), RiskId),
        (typeof(RiskDecision), nameof(RiskDecision.RiskId), RiskId),
        (typeof(RiskTarget), nameof(RiskTarget.RiskId), RiskId),
        (typeof(RiskLossComponent), nameof(RiskLossComponent.RiskId), RiskId),
        (typeof(RiskCorrelation), nameof(RiskCorrelation.RiskBId), RiskId),
        (typeof(KriRisk), nameof(KriRisk.RiskId), RiskId),
        (typeof(RiskReassessmentTrigger), nameof(RiskReassessmentTrigger.RiskId), RiskId),
        (typeof(RiskArchive), nameof(RiskArchive.RiskId), RiskId),
        (typeof(RiskArchiveCondition), nameof(RiskArchiveCondition.ArchiveId), IdOf<RiskArchive>()),
        (typeof(RiskArchiveReview), nameof(RiskArchiveReview.ArchiveId), IdOf<RiskArchive>()),
        (typeof(IncidentBacktestRisk), nameof(IncidentBacktestRisk.RiskId), RiskId),
        (typeof(RiskCommitteeDecision), nameof(RiskCommitteeDecision.RiskId), RiskId),
        (typeof(RiskCommitteeVote), nameof(RiskCommitteeVote.DecisionId), IdOf<RiskCommitteeDecision>()),
        (typeof(RiskLegalRequirement), nameof(RiskLegalRequirement.RiskId), RiskId),
        (typeof(AiModelRisk), nameof(AiModelRisk.RiskId), RiskId)
    ];

    /// <summary>One id per type, so a row can only be matched to its own type's.</summary>
    private static int IdOf<T>() => IdOf(typeof(T));

    private static int IdOf(Type type) => 1000 + type.Name.Sum(c => c) % 997;

    /// <summary>A row of the type with its key, its parent and a value in every column the store requires.</summary>
    private static object NewRow(IModel model, Type type, int id, string key, int parent)
    {
        var row = Activator.CreateInstance(type)!;
        var mapped = model.FindEntityType(type)!;
        foreach (var property in mapped.GetProperties().Where(p => p.PropertyInfo is { CanWrite: true }))
        {
            if (property.IsPrimaryKey()) property.PropertyInfo!.SetValue(row, id);
            else if (property.Name == key) property.PropertyInfo!.SetValue(row, parent);
            else if (property is { ClrType: var clr, IsNullable: false } && clr == typeof(string))
                property.PropertyInfo!.SetValue(row, "x");
            else if (property is { ClrType: var bytes, IsNullable: false } && bytes == typeof(byte[]))
                property.PropertyInfo!.SetValue(row, Array.Empty<byte>());
        }
        return row;
    }

    [Fact]
    public void TestEveryAuditedRowTheDatabaseRemovesWithARiskLeavesADeleteRowOfTheSameActionAndActor()
    {
        SeedUnscoped(ctx =>
        {
            ctx.Risks.AddRange(NewRisk(RiskId), NewRisk(OtherRiskId, OtherUnit));
            ctx.Vulnerabilities.Add(new Vulnerability
            {
                Id = 10, Title = "Linked finding", EntityId = Unit, FirstDetection = When, LastDetection = When
            });
        });
        // One at a time: a review or a decision saved with a Gate A flag, say, would meet the save guards of another feature.
        foreach (var (type, key, parent) in GoesWithTheRisk)
            SeedUnscoped(ctx => ctx.Add(NewRow(ctx.Model, type, IdOf(type), key, parent)));
        // Another risk's review stays, and so does its trail.
        SeedUnscoped(ctx => ctx.Add(NewRow(ctx.Model, typeof(MgmtReview), 1, nameof(MgmtReview.RiskId), OtherRiskId)));
        _dal.ScopeTo(Unit);

        using (var db = _dal.GetContext())
        {
            CascadeDeletionTrail.RecordRiskDeletion(db, RiskId);
            db.Risks.Remove(db.Risks.Single(r => r.Id == RiskId));
            db.SaveChanges();
        }

        var deleted = Rows().Where(r => r.Action == AuditLogAction.Delete).ToList();
        var risk = Assert.Single(deleted, r => r.EntityType == nameof(Risk));
        Assert.Equal((RiskId, Agent), (risk.EntityId, risk.Actor));
        Assert.Equal(GoesWithTheRisk.Select(g => (g.Type.Name, IdOf(g.Type))).Order(),
            deleted.Where(r => r != risk).Select(r => (r.EntityType, r.EntityId)).Order());
        Assert.All(deleted, r =>
        {
            Assert.Equal((Agent, risk.CorrelationId, null), (r.Actor, r.CorrelationId, r.NewValue));
            Assert.Contains($"Id={r.EntityId}", r.OldValue, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// The model says nothing the list above does not: a cascade it alone declared would put rows in the trail as deleted
    /// that the database keeps, and a new audited table under a risk has to be added there with its key.
    /// </summary>
    [Fact]
    public void TestTheModelDeclaresNoOtherCascadeOfAnAuditedTypeUnderARisk()
    {
        using var db = OpenContext();
        var principals = GoesWithTheRisk.Select(g => g.Type).Append(typeof(Risk)).ToHashSet();

        var inTheModel = db.Model.GetEntityTypes()
            .Where(t => GovernanceAuditInterceptor.AuditedTypes.Contains(t.ClrType.Name) &&
                        t.GetForeignKeys().Any(k => k.DeleteBehavior == DeleteBehavior.Cascade &&
                                                    principals.Contains(k.PrincipalEntityType.ClrType)))
            .Select(t => t.ClrType.Name);

        Assert.Equal(GoesWithTheRisk.Select(g => g.Type.Name).Order(), inTheModel.Order());
    }

    [Fact]
    public void TestDeletingARiskRecordsItsTreatmentAndReviewsEvenOnesTheCallerCannotSeeOnce()
    {
        SeedUnscoped(ctx =>
        {
            ctx.Risks.AddRange(NewRisk(RiskId), NewRisk(OtherRiskId, OtherUnit));
            ctx.Mitigations.Add(new Mitigation
            {
                Id = 60, RiskId = RiskId, CurrentSolution = "Patch it", SecurityRequirements = "", SecurityRecommendations = ""
            });
            ctx.MitigationTasks.Add(new MitigationTask { Id = 61, MitigationId = 60, Title = "Patch the server" });
            ctx.MgmtReviews.Add(new MgmtReview { Id = 62, RiskId = RiskId, Comments = "Reviewed" });
            // Both ends are risks, the second one outside the caller's scope: it goes with either, once.
            ctx.RiskCorrelations.Add(new RiskCorrelation
                { Id = 63, RiskAId = RiskId, RiskBId = OtherRiskId, Rationale = "Same supplier" });
        });
        _dal.ScopeTo(Unit);

        GetService<IRisksService>().DeleteRisk(RiskId);

        var deleted = Rows().Where(r => r.Action == AuditLogAction.Delete).ToList();
        Assert.Equal(new[]
        {
            (nameof(MgmtReview), 62), (nameof(Mitigation), 60), (nameof(MitigationTask), 61), (nameof(Risk), RiskId),
            (nameof(RiskCorrelation), 63)
        }, deleted.Select(r => (r.EntityType, r.EntityId)).Order());
        Assert.Contains("Title=Patch the server", deleted.Single(r => r.EntityType == nameof(MitigationTask)).OldValue,
            StringComparison.Ordinal);
        Assert.Single(deleted.Select(r => (r.Actor, r.CorrelationId)).Distinct());
        Assert.Equal(Agent, deleted[0].Actor);
    }

    [Fact]
    public void TestARiskThatIsNotDeletedLeavesNoDeleteRow()
    {
        SeedUnscoped(ctx =>
        {
            ctx.Risks.Add(NewRisk(RiskId, OtherUnit));
            ctx.MgmtReviews.Add(new MgmtReview { Id = 62, RiskId = RiskId, Comments = "Reviewed" });
        });
        _dal.ScopeTo(Unit);

        Assert.Throws<Model.Exceptions.DataNotFoundException>(() => GetService<IRisksService>().DeleteRisk(RiskId));

        Assert.DoesNotContain(Rows(), r => r.Action == AuditLogAction.Delete);
    }
}
