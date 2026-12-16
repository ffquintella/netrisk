using System;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.Assessments;
using Model.Exceptions;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// M85 (T535, S71 D9–D11): an entity answer names one entity inside the caller's entity scope and the question's
/// filter — on the options offered and, independently, on the value saved — and a filter can only narrow the scope.
/// The entity map carries no query filter, so these are the tests that establish the scope rule for this feature.
/// </summary>
[TestSubject(typeof(AssessmentsService))]
public class AssessmentEntityAnswerInMemoryTest : InMemoryServiceTestBase
{
    // FGV (1) ─┬─ Rio (2) ─┬─ App Rio (4, application)
    //          │           └─ Server Rio (5, server, inactive)
    //          └─ SP (3) ──── App SP (6, application)
    private const int Fgv = 1, Rio = 2, Sp = 3, AppRio = 4, ServerRio = 5, AppSp = 6;
    private const int AssessmentId = 1, OtherAssessment = 2, RunId = 10;
    private const int QAny = 301, QRioApps = 302, QActive = 303, QText = 304, QOther = 305;

    private static readonly DateTime Created = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly IAssessmentsService _svc;

    public AssessmentEntityAnswerInMemoryTest()
    {
        _svc = GetService<IAssessmentsService>();
        Seed(ctx =>
        {
            AddEntity(ctx, Fgv, null, "organization", "FGV");
            AddEntity(ctx, Rio, Fgv, "unit", "Rio");
            AddEntity(ctx, Sp, Fgv, "unit", "SP");
            AddEntity(ctx, AppRio, Rio, "application", "App Rio");
            AddEntity(ctx, ServerRio, Rio, "server", "Server Rio", "inactive");
            AddEntity(ctx, AppSp, Sp, "application", "App SP");

            ctx.Assessments.Add(new Assessment { Id = AssessmentId, Name = "Inventory", Created = Created, EntityId = Fgv });
            ctx.Assessments.Add(new Assessment { Id = OtherAssessment, Name = "Other", Created = Created, EntityId = Fgv });
            ctx.AssessmentQuestions.Add(Question(QAny, null));
            ctx.AssessmentQuestions.Add(Question(QRioApps, $"{{\"rootEntityId\":{Rio},\"types\":[\"application\"]}}"));
            ctx.AssessmentQuestions.Add(Question(QActive, "{\"filter\":\"status==active\"}"));
            ctx.AssessmentQuestions.Add(new AssessmentQuestion
            {
                Id = QText, AssessmentId = AssessmentId, Question = "Notes", AnswerType = AssessmentAnswerType.Text
            });
            ctx.AssessmentQuestions.Add(new AssessmentQuestion
            {
                Id = QOther, AssessmentId = OtherAssessment, Question = "Elsewhere", AnswerType = AssessmentAnswerType.Entity
            });
            ctx.AssessmentRuns.Add(new AssessmentRun
            {
                Id = RunId, AssessmentId = AssessmentId, EntityId = Fgv, RunDate = Created, Status = (int)AssessmentStatus.Open
            });
        });
    }

    private static void AddEntity(DAL.Context.NRDbContext ctx, int id, int? parent, string type, string name, string status = "active")
    {
        ctx.Entities.Add(new Entity
        {
            Id = id, Parent = parent, DefinitionName = type, DefinitionVersion = "1", Status = status, Created = Created,
            Updated = Created
        });
        ctx.EntitiesProperties.Add(new EntitiesProperty { Id = id, Entity = id, Type = "name", Value = name, OldValue = "", Name = "name" });
    }

    private static AssessmentQuestion Question(int id, string? filter) => new()
    {
        Id = id, AssessmentId = AssessmentId, Question = $"Q{id}", AnswerType = AssessmentAnswerType.Entity, EntityFilterJson = filter
    };

    private AssessmentRunAnswer? StoredAnswer(int question)
    {
        using var db = OpenContext();
        return db.AssessmentRunAnswers.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefault(a => a.AssessmentRunId == RunId && a.AssessmentQuestionId == question);
    }

    private async Task<int[]> OptionIds(int question, string? search = null) =>
        (await _svc.GetEntityOptionsAsync(RunId, question, search, null)).Select(o => o.Id).OrderBy(id => id).ToArray();

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    // --- options --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestWithoutAFilterEveryEntityOfTheCallersScopeIsOffered()
    {
        Assert.Equal(new[] { Fgv, Rio, Sp, AppRio, ServerRio, AppSp }, await OptionIds(QAny));

        var first = (await _svc.GetEntityOptionsAsync(RunId, QAny, "app rio", null)).Single();
        Assert.Equal("App Rio (#4)", first.Label);
        Assert.Equal("application", first.Type);
    }

    /// <summary>Security (S71 D10): the options are the caller's scope first — an entity outside it is never offered.</summary>
    [Fact]
    public async Task TestOptionsNeverIncludeAnEntityOutsideTheCallersScope()
    {
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        Assert.Equal(new[] { Fgv, Rio, AppRio, ServerRio }, await OptionIds(QAny));
        Assert.Empty(await OptionIds(QAny, "SP"));
        Assert.Empty(await OptionIds(QAny, AppSp.ToString()));
    }

    [Fact]
    public async Task TestTheFilterRestrictsToASubtreeAndAType()
    {
        Assert.Equal(new[] { AppRio }, await OptionIds(QRioApps));
    }

    [Fact]
    public async Task TestTheSieveFilterNarrowsTheOptions()
    {
        Assert.Equal(new[] { Fgv, Rio, Sp, AppRio, AppSp }, await OptionIds(QActive));
    }

    [Fact]
    public async Task TestTheSearchMatchesPartOfTheNameOrTheId()
    {
        Assert.Equal(new[] { AppRio, AppSp }, await OptionIds(QAny, "app"));
        Assert.Equal(new[] { ServerRio }, await OptionIds(QAny, "#5"));
    }

    [Fact]
    public async Task TestOptionsAreRefusedForAQuestionThatIsNotAnEntityQuestionOfTheRun()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.GetEntityOptionsAsync(RunId, QText, null, null));
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.GetEntityOptionsAsync(RunId, QOther, null, null));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetEntityOptionsAsync(999, QAny, null, null));
    }

    /// <summary>A run outside the caller's scope is not found, so its questions' options are not either.</summary>
    [Fact]
    public async Task TestTheOptionsOfARunOutsideTheCallersScopeAreNotFound()
    {
        ScopeTo(Rio, AppRio);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetEntityOptionsAsync(RunId, QAny, null, null));
    }

    // --- saving ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAnEntityInsideTheFilterAndScopeIsStoredWithItsLabel()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QRioApps, Json(""), entityId: AppRio);

        var stored = StoredAnswer(QRioApps)!;
        Assert.Equal(AppRio, stored.EntityId);
        Assert.Equal(Json("App Rio (#4)"), stored.AnswerContentJson);
        Assert.Null(stored.AssessmentAnswerId);
    }

    /// <summary>Security (S71 D10): the value saved is checked on the server, not only hidden from the picker.</summary>
    [Fact]
    public async Task TestAnEntityOutsideTheCallersScopeIsRefusedOnSave()
    {
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp));

        Assert.Equal("entityId", ex.ParameterName);
        Assert.Null(StoredAnswer(QAny));
    }

    [Fact]
    public async Task TestAnEntityOutsideTheQuestionsFilterIsRefusedOnSave()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QRioApps, Json(""), entityId: AppSp));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QRioApps, Json(""), entityId: Rio));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QActive, Json(""), entityId: ServerRio));

        Assert.Null(StoredAnswer(QRioApps));
        Assert.Null(StoredAnswer(QActive));
    }

    /// <summary>
    /// Security (S71 D10): an entity that does not exist gets the very refusal an out-of-scope one gets, so a refusal
    /// tells the caller nothing about entities it cannot see.
    /// </summary>
    [Fact]
    public async Task TestANonexistentEntityIsRefusedLikeAnOutOfScopeOne()
    {
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        var missing = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: 999));
        var outside = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp));

        Assert.Equal(missing.Message.Replace("999", "N"), outside.Message.Replace(AppSp.ToString(), "N"));
    }

    [Fact]
    public async Task TestAnEntityQuestionTakesOnlyAnEntity()
    {
        var text = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json("App Rio")));
        Assert.Equal("answerContentJson", text.ParameterName);

        var option = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), assessmentAnswerId: 1, entityId: AppRio));
        Assert.Equal("assessmentAnswerId", option.ParameterName);
    }

    [Fact]
    public async Task TestNoEntityClearsTheAnswer()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppRio);
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""));

        var stored = StoredAnswer(QAny)!;
        Assert.Null(stored.EntityId);
        Assert.Equal(Json(""), stored.AnswerContentJson);
    }

    /// <summary>
    /// S71 D9: deleting the entity keeps the answer — its recorded label, comment and evidence — and drops the link,
    /// as the database's ON DELETE SET NULL does; the entities service does it in the same save.
    /// </summary>
    [Fact]
    public async Task TestDeletingTheEntityKeepsTheAnswerLabelAndDropsTheLink()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppRio);

        GetService<IEntitiesService>().DeleteEntity(AppRio);

        var stored = StoredAnswer(QAny)!;
        Assert.Null(stored.EntityId);
        Assert.Equal(Json("App Rio (#4)"), stored.AnswerContentJson);
        Assert.Equal(new[] { Fgv, Rio, Sp, ServerRio, AppSp }, await OptionIds(QAny));
    }

    // --- reading an answer (S71 D16) ----------------------------------------------------------------------------------

    private async Task<AssessmentRunAnswer> ReadBack(int question) =>
        (await _svc.GetDraftAnswersAsync(RunId)).Single(a => a.AssessmentQuestionId == question);

    /// <summary>
    /// Security (S71 D16): an assessor with a wider scope chose an entity; a reader whose scope does not hold it gets
    /// neither its id nor its label — only that the question is answered.
    /// </summary>
    [Fact]
    public async Task TestADraftDoesNotRevealAnEntityOutsideTheReadersScope()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp);
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        var read = await ReadBack(QAny);

        Assert.True(read.EntityRedacted);
        Assert.Null(read.EntityId);
        Assert.Null(read.AnswerContentJson);
        // Withheld from the reader, not erased: the stored answer is untouched.
        Assert.Equal(AppSp, StoredAnswer(QAny)!.EntityId);
    }

    [Fact]
    public async Task TestADraftShowsAnEntityInsideTheReadersScope()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppRio);
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        var read = await ReadBack(QAny);

        Assert.False(read.EntityRedacted);
        Assert.Equal(AppRio, read.EntityId);
        Assert.Equal(Json("App Rio (#4)"), read.AnswerContentJson);
    }

    /// <summary>
    /// Security (S71 D16): once the entity is deleted its label is all that is left, and no scope holds a deleted entity —
    /// only a global reader sees the label; it does not get around the scope.
    /// </summary>
    [Fact]
    public async Task TestTheLabelOfADeletedEntityIsShownOnlyToAGlobalReader()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppRio);
        GetService<IEntitiesService>().DeleteEntity(AppRio);

        Assert.Equal(Json("App Rio (#4)"), (await ReadBack(QAny)).AnswerContentJson);

        ScopeTo(Fgv, Rio, ServerRio);
        var scoped = await ReadBack(QAny);
        Assert.True(scoped.EntityRedacted);
        Assert.Null(scoped.AnswerContentJson);
    }

    /// <summary>
    /// Security (S71 D16, D18): saving a comment answers with the row, a read like any other — and on an answer whose
    /// entity the caller may not see, the save is refused (D18) without naming the entity.
    /// </summary>
    [Fact]
    public async Task TestACommentSaveDoesNotRevealAnEntityOutsideTheReadersScope()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp);
        ScopeTo(Fgv, Rio, AppRio, ServerRio);
        var evidence = new AssessmentRunEvidenceService(Serilog.Log.Logger, GetService<IDalService>(),
            NSubstitute.Substitute.For<IFilesService>());

        var refused = await Assert.ThrowsAsync<RuleBrokenException>(() => evidence.SaveCommentAsync(RunId, QAny, "Checked on site"));

        Assert.DoesNotContain("App SP", refused.Message);
        Assert.DoesNotContain($"#{AppSp}", refused.Message);
    }

    // --- writing over a withheld answer (S71 D18) --------------------------------------------------------------------

    private const int LegacyOption = 50;

    /// <summary>A wider-scoped assessor answered QAny with App SP; the reader below sees only Rio.</summary>
    private async Task AnsweredOutsideTheNarrowScope()
    {
        Seed(ctx => ctx.AssessmentAnswers.Add(new AssessmentAnswer
        {
            Id = LegacyOption, AssessmentId = AssessmentId, QuestionId = QAny, Answer = "Legacy", RiskSubject = [], Order = 1
        }));
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp);
        ScopeTo(Fgv, Rio, AppRio, ServerRio);
    }

    private static void AssertOutsideScope(RuleBrokenException ex) =>
        Assert.Equal(ServerServices.Assessments.AssessmentEntityAnswerVisibility.OutsideScopeRule, ex.RuleName);

    /// <summary>Security (S71 D18): the reader cannot replace an answer it is not allowed to see.</summary>
    [Fact]
    public async Task TestAReaderCannotOverwriteAnEntityAnswerOutsideItsScope()
    {
        await AnsweredOutsideTheNarrowScope();

        AssertOutsideScope(await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppRio)));

        Assert.Equal(AppSp, StoredAnswer(QAny)!.EntityId);
    }

    [Fact]
    public async Task TestAReaderCannotClearAnEntityAnswerOutsideItsScope()
    {
        await AnsweredOutsideTheNarrowScope();

        AssertOutsideScope(await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""))));

        Assert.Equal(AppSp, StoredAnswer(QAny)!.EntityId);
    }

    /// <summary>Security (S71 D18): the legacy routes, the comment and the evidence follow the same rule.</summary>
    [Fact]
    public async Task TestNoOtherRouteWritesOverAnEntityAnswerOutsideTheCallersScope()
    {
        await AnsweredOutsideTheNarrowScope();
        SeedUnscoped(ctx => ctx.AssessmentRunsAnswers.Add(new AssessmentRunsAnswer
        {
            Id = 70, RunId = RunId, QuestionId = QAny, AnswerId = LegacyOption
        }));
        var evidence = new AssessmentRunEvidenceService(Serilog.Log.Logger, GetService<IDalService>(),
            NSubstitute.Substitute.For<IFilesService>());

        AssertOutsideScope(Assert.Throws<RuleBrokenException>(() =>
            _svc.CreateRunAnswer(new AssessmentRunsAnswer { RunId = RunId, QuestionId = QAny, AnswerId = LegacyOption })));
        AssertOutsideScope(Assert.Throws<RuleBrokenException>(() => _svc.DeleteRunAnswer(AssessmentId, RunId, 70)));
        AssertOutsideScope(Assert.Throws<RuleBrokenException>(() => _svc.DeleteAllRunAnswer(AssessmentId, RunId)));
        AssertOutsideScope(await Assert.ThrowsAsync<RuleBrokenException>(() =>
            evidence.SaveCommentAsync(RunId, QAny, "Not mine to annotate")));
        AssertOutsideScope(await Assert.ThrowsAsync<RuleBrokenException>(() =>
            evidence.DeleteEvidenceAsync(RunId, QAny, "any", new User { Value = 1 })));

        using var db = OpenContext();
        Assert.True(db.AssessmentRunsAnswers.IgnoreQueryFilters().Any(a => a.Id == 70));
        Assert.Null(StoredAnswer(QAny)!.Comment);
    }

    /// <summary>
    /// Security (S71 D18): a reader is refused alike whether the hidden entity still exists or only its label is left,
    /// so the refusal reveals nothing the read did not.
    /// </summary>
    [Fact]
    public async Task TestTheRefusalIsTheSameWhetherTheHiddenEntityExistsOrNot()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp);
        await _svc.SaveDraftAnswerAsync(RunId, QActive, Json(""), entityId: AppRio);
        GetService<IEntitiesService>().DeleteEntity(AppRio);
        ScopeTo(Fgv, Rio, ServerRio);

        var exists = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.SaveDraftAnswerAsync(RunId, QAny, Json("")));
        var deleted = await Assert.ThrowsAsync<RuleBrokenException>(() => _svc.SaveDraftAnswerAsync(RunId, QActive, Json("")));

        Assert.Equal(exists.RuleName, deleted.RuleName);
        Assert.Equal(exists.Message.Replace(QAny.ToString(), "Q"), deleted.Message.Replace(QActive.ToString(), "Q"));
    }

    /// <summary>A reader whose scope holds the entity, and a global reader, still change the answer.</summary>
    [Fact]
    public async Task TestAReaderInsideTheScopeAndAGlobalReaderCanStillWrite()
    {
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppRio);

        ScopeTo(Fgv, Rio, AppRio, ServerRio);
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: ServerRio);
        Assert.Equal(ServerRio, StoredAnswer(QAny)!.EntityId);

        ScopeToEverything();
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""), entityId: AppSp);
        ScopeToEverything();
        await _svc.SaveDraftAnswerAsync(RunId, QAny, Json(""));
        Assert.Null(StoredAnswer(QAny)!.EntityId);
    }

    // --- the filter on save (S71 D10) -------------------------------------------------------------------------------------

    private AssessmentQuestion EntityQuestion(string? filter) => new()
    {
        AssessmentId = AssessmentId, Question = "Which system?", AnswerType = AssessmentAnswerType.Entity,
        EntityFilterJson = filter
    };

    [Fact]
    public void TestAValidFilterIsStoredInCanonicalForm()
    {
        var saved = _svc.SaveQuestion(EntityQuestion(
            "{ \"Types\": [\" application \", \"APPLICATION\"], \"rootEntityId\": 2, \"filter\": \" status==active \" }"))!;

        using var db = OpenContext();
        var stored = db.AssessmentQuestions.AsNoTracking().Single(q => q.Id == saved.Id).EntityFilterJson;
        Assert.Equal("{\"rootEntityId\":2,\"includeRoot\":false,\"types\":[\"application\"],\"filter\":\"status==active\"}", stored);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"owner\":\"me\"}")]
    [InlineData("{\"filter\":\"owner==alice\"}")]
    [InlineData("{\"filter\":\"name=App\"}")]
    [InlineData("{\"filter\":\"id==abc\"}")]
    [InlineData("{\"rootEntityId\":0}")]
    [InlineData("{\"rootEntityId\":999}")]
    [InlineData("{\"types\":[\"\"]}")]
    public void TestAnUnparseableOrUnsupportedFilterIsRefusedOnSave(string filter)
    {
        var ex = Assert.Throws<InvalidParameterException>(() => _svc.SaveQuestion(EntityQuestion(filter)));

        Assert.Equal("entityFilterJson", ex.ParameterName);
    }

    [Fact]
    public void TestAFilterLongerThanTheColumnIsRefused()
    {
        var filter = "{\"filter\":\"name@=" + new string('x', AssessmentEntityFilter.MaxJsonLength) + "\"}";

        Assert.Throws<InvalidParameterException>(() => _svc.SaveQuestion(EntityQuestion(filter)));
    }

    /// <summary>Security (S71 D10): an author cannot root a filter at an entity outside the author's own scope.</summary>
    [Fact]
    public void TestAFilterRootOutsideTheAuthorsScopeIsRefused()
    {
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        var ex = Assert.Throws<InvalidParameterException>(() =>
            _svc.SaveQuestion(EntityQuestion($"{{\"rootEntityId\":{Sp}}}")));

        Assert.Contains("not an entity you can see", ex.Message);
    }

    /// <summary>
    /// Security (S71 D10): a filter can only narrow — one naming an entity outside the assessor's scope offers nothing,
    /// and saving that entity is still refused.
    /// </summary>
    [Fact]
    public async Task TestAFilterCannotReachOutsideTheCallersScope()
    {
        Seed(ctx => ctx.AssessmentQuestions.Add(Question(306, $"{{\"filter\":\"id=={AppSp}\"}}")));
        ScopeTo(Fgv, Rio, AppRio, ServerRio);

        Assert.Empty(await OptionIds(306));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.SaveDraftAnswerAsync(RunId, 306, Json(""), entityId: AppSp));
    }

    // --- preview (S71 D11) -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TestThePreviewCountsWhatTheFilterOffersTheCaller()
    {
        Assert.Equal(2, (await _svc.PreviewEntityFilterAsync("{\"types\":[\"application\"]}")).Count);
        Assert.Equal(6, (await _svc.PreviewEntityFilterAsync(null)).Count);

        ScopeTo(Fgv, Rio, AppRio, ServerRio);
        Assert.Equal(1, (await _svc.PreviewEntityFilterAsync("{\"types\":[\"application\"]}")).Count);
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.PreviewEntityFilterAsync("{\"filter\":\"bogus==1\"}"));
    }
}
