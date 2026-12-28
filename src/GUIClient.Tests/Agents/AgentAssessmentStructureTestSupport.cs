using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M87: the server side of the assessment structure routes behind a substituted <see cref="IAssessmentsService"/> — the
/// questions with their options, the usage counts and every write, landing in memory as the server would. Each read
/// answers fresh copies, as the REST client deserializes one per call. Writes are recorded, with the agent scope they ran
/// in, and can be made to fail before landing, to land and then fail, or to answer success without landing.
/// </summary>
internal sealed class AgentStructureFake
{
    private int _nextQuestion = 500;
    private int _nextOption = 900;

    /// <param name="ownsAssessmentList">Answer <c>GET /Assessments</c> from <see cref="Assessments"/> too (the edit fixtures).</param>
    public AgentStructureFake(IAssessmentsService service, List<(string Call, string? Agent)>? scopes = null,
        bool ownsAssessmentList = true)
    {
        Scopes = scopes ?? new List<(string, string?)>();
        if (ownsAssessmentList)
            service.GetAssessmentsAsync().Returns(_ => Task.FromResult<List<Assessment>?>(Assessments.Values.Select(Copy).ToList()));
        service.GetStructureQuestionsAsync(Arg.Any<int>()).Returns(c =>
        {
            var id = c.Arg<int>();
            if (QuestionsFailure is { } failure) throw failure;
            if (ReadBackFails && Writes.Count > 0) throw Failure("read-back");
            if (!Assessments.ContainsKey(id)) throw new DataNotFoundException("assessment_structure", "/Assessments/" + id + "/questions");
            return Task.FromResult(QuestionsOf(id).Select(Copy).ToList());
        });
        service.GetStructureUsageAsync(Arg.Any<int>()).Returns(c => Task.FromResult(UsageOf(c.Arg<int>())));
        service.PreviewEntityFilterAsync(Arg.Any<string?>()).Returns(c =>
        {
            Previews.Add(c.Arg<string?>());
            if (RefusedFilter) throw new InvalidParameterException("entityFilterJson", "server text vault:v1:9:c2VjcmV0");
            return Task.FromResult(new AssessmentEntityFilterPreview { Count = 3 });
        });
        service.SaveAssessmentAsync(Arg.Any<Assessment>()).Returns(c => Write("PUT assessment " + c.Arg<Assessment>().Id, () =>
        {
            var sent = c.Arg<Assessment>();
            Assessments[sent.Id].Name = sent.Name;
            return true;
        }));
        service.AddQuestionAsync(Arg.Any<int>(), Arg.Any<AssessmentQuestion>()).Returns(c =>
        {
            var sent = c.ArgAt<AssessmentQuestion>(1);
            return Write("POST question " + sent.Question, () =>
            {
                Sent.Add(Copy(sent));
                var stored = Copy(sent);
                (stored.Id, stored.AssessmentId) = (_nextQuestion++, c.ArgAt<int>(0));
                stored.AssessmentAnswers = new List<AssessmentAnswer>();
                Questions.Add(stored);
                return Copy(stored);
            });
        });
        service.SaveQuestionAsync(Arg.Any<int>(), Arg.Any<AssessmentQuestion>()).Returns(c =>
        {
            var sent = c.ArgAt<AssessmentQuestion>(1);
            return Write("PUT question " + sent.Id, () =>
            {
                Sent.Add(Copy(sent));
                var stored = Questions.Single(q => q.Id == sent.Id);
                (stored.Question, stored.Order, stored.PageNumber, stored.ConditionJson, stored.ExplanationMarkdown) =
                    (sent.Question, sent.Order, sent.PageNumber, sent.ConditionJson, sent.ExplanationMarkdown);
                (stored.AnswerType, stored.MinValue, stored.MaxValue, stored.EntityFilterJson) =
                    (sent.AnswerType, sent.MinValue, sent.MaxValue, sent.EntityFilterJson);
                return Copy(stored);
            });
        });
        service.DeleteQuestionAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var questionId = c.ArgAt<int>(1);
            return Write("DELETE question " + questionId, () =>
            {
                var stored = Questions.Single(q => q.Id == questionId);
                // AssessmentsService.DeleteQuestion: the options one by one, then the question.
                stored.AssessmentAnswers.Clear();
                if (DeleteStopsAfterOptions) throw Failure("delete");
                Questions.Remove(stored);
                return true;
            });
        });
        service.AddOptionsAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<IReadOnlyList<AssessmentAnswer>>()).Returns(c =>
        {
            var questionId = c.ArgAt<int>(1);
            return Write("POST options " + questionId, () =>
            {
                var stored = Questions.Single(q => q.Id == questionId);
                var created = new List<AssessmentAnswer>();
                foreach (var sent in c.ArgAt<IReadOnlyList<AssessmentAnswer>>(2))
                {
                    SentOptions.Add(Copy(sent));
                    var option = Copy(sent);
                    (option.Id, option.QuestionId, option.AssessmentId) = (_nextOption++, questionId, c.ArgAt<int>(0));
                    stored.AssessmentAnswers.Add(option);
                    created.Add(Copy(option));
                    if (OptionsStopAfterFirst) throw Failure("options");
                }
                return created;
            });
        });
        service.SaveOptionsAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<IReadOnlyList<AssessmentAnswer>>()).Returns(c =>
        {
            var questionId = c.ArgAt<int>(1);
            return Write("PUT options " + questionId, () =>
            {
                var stored = Questions.Single(q => q.Id == questionId);
                foreach (var sent in c.ArgAt<IReadOnlyList<AssessmentAnswer>>(2))
                {
                    SentOptions.Add(Copy(sent));
                    var list = (List<AssessmentAnswer>)stored.AssessmentAnswers;
                    list[list.FindIndex(o => o.Id == sent.Id)] = Copy(sent);
                }
                return stored.AssessmentAnswers.Select(Copy).ToList();
            });
        });
        service.DeleteOptionAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(c =>
        {
            var (questionId, optionId) = (c.ArgAt<int>(1), c.ArgAt<int>(2));
            return Write("DELETE option " + optionId, () =>
            {
                ((List<AssessmentAnswer>)Questions.Single(q => q.Id == questionId).AssessmentAnswers).RemoveAll(o => o.Id == optionId);
                return true;
            });
        });
        // M100 (T637, T638): POST /Assessments as the screen's create lands (the id and date are the server's), and
        // DELETE /Assessments/{id}, which takes the questions, options and runs with it in one transaction.
        service.CreateAssessmentAsync(Arg.Any<Assessment>()).Returns(c =>
        {
            var sent = c.Arg<Assessment>();
            return Write("POST assessment " + sent.Name, () =>
            {
                SentAssessments.Add(Copy(sent));
                var stored = new Assessment
                {
                    Id = _nextAssessment++, Name = sent.Name, EntityId = CreatedAssessmentEntity ?? sent.EntityId,
                    Created = new DateTime(2026, 12, 22)
                };
                Assessments[stored.Id] = stored;
                return Copy(stored);
            });
        });
        service.DeleteAssessmentAsync(Arg.Any<int>()).Returns(c =>
        {
            var id = c.Arg<int>();
            return (Task)Write("DELETE assessment " + id, () =>
            {
                Assessments.Remove(id);
                Questions.RemoveAll(q => q.AssessmentId == id);
                Runs.Remove(id);
                return true;
            });
        });
    }

    private int _nextAssessment = 600;

    /// <summary>T637: what reached <c>POST /Assessments</c>, in order.</summary>
    public List<Assessment> SentAssessments { get; } = new();

    /// <summary>T637: the entity the server files a new assessment under (Track 2 scope); null keeps the one sent (none).</summary>
    public int? CreatedAssessmentEntity { get; set; }

    public Dictionary<int, Assessment> Assessments { get; } = new();

    /// <summary>Every assessment's questions, each holding its own options (as GET …/questions includes them).</summary>
    public List<AssessmentQuestion> Questions { get; } = new();

    /// <summary>The runs by status, per assessment; and the counts per question and per option (zeros when absent).</summary>
    public Dictionary<int, AssessmentRunTotals> Runs { get; } = new();
    public Dictionary<int, AssessmentQuestionUsage> QuestionUsage { get; } = new();
    public Dictionary<int, AssessmentOptionUsage> OptionUsage { get; } = new();

    /// <summary>Each write as it was attempted ("POST question …", "DELETE option 101"), refused or not.</summary>
    public List<string> Writes { get; } = new();

    /// <summary>The questions and options as the tools sent them.</summary>
    public List<AssessmentQuestion> Sent { get; } = new();
    public List<AssessmentAnswer> SentOptions { get; } = new();

    public List<string?> Previews { get; } = new();
    public List<(string Call, string? Agent)> Scopes { get; }

    /// <summary>Writes (by their <see cref="Writes"/> line) that fail before landing, land and then fail, or answer OK unlanded.</summary>
    public HashSet<string> FailBefore { get; } = new(StringComparer.Ordinal);
    public HashSet<string> FailAfter { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Ignored { get; } = new(StringComparer.Ordinal);

    /// <summary>T658: writes that never reach the server and get no answer: nothing lands, and nothing says so.</summary>
    public HashSet<string> LostBefore { get; } = new(StringComparer.Ordinal);

    public bool DeleteStopsAfterOptions { get; set; }
    public bool OptionsStopAfterFirst { get; set; }
    public bool RefusedFilter { get; set; }

    /// <summary>When set, the questions read fails once a write has been attempted: the read-back after it, not the reads before.</summary>
    public bool ReadBackFails { get; set; }

    /// <summary>When set, the questions read fails with it (a 403 or an outage through the REST client).</summary>
    public Exception? QuestionsFailure { get; set; }

    public IEnumerable<AssessmentQuestion> QuestionsOf(int assessmentId) => Questions.Where(q => q.AssessmentId == assessmentId);

    public AssessmentQuestion QuestionOf(int id) => Questions.Single(q => q.Id == id);

    public AssessmentAnswer OptionOf(int id) => Questions.SelectMany(q => q.AssessmentAnswers).Single(o => o.Id == id);

    /// <summary>The structure version get_assessment_structure hands out now.</summary>
    public string Version(int assessmentId, IReadOnlySet<int>? withheldRoots = null) =>
        AgentVersions.AssessmentStructure(Assessments[assessmentId], QuestionsOf(assessmentId).Select(Copy).ToList(),
            withheldRoots ?? new HashSet<int>());

    public AssessmentStructureUsage UsageOf(int assessmentId) => new()
    {
        AssessmentId = assessmentId,
        Runs = Runs.TryGetValue(assessmentId, out var runs)
            ? new AssessmentRunTotals { Total = runs.Total, Open = runs.Open, Submitted = runs.Submitted, Cancelled = runs.Cancelled }
            : new AssessmentRunTotals(),
        Questions = QuestionsOf(assessmentId).Select(q => new AssessmentQuestionUsage
        {
            QuestionId = q.Id, Answers = Q(q.Id).Answers, Runs = Q(q.Id).Runs, SubmittedRuns = Q(q.Id).SubmittedRuns,
            EvidenceFiles = Q(q.Id).EvidenceFiles, RiskLinks = Q(q.Id).RiskLinks,
            Options = q.AssessmentAnswers.Select(o => new AssessmentOptionUsage
            {
                OptionId = o.Id, Chosen = O(o.Id).Chosen, Runs = O(o.Id).Runs, SubmittedRuns = O(o.Id).SubmittedRuns,
                PendingRisks = O(o.Id).PendingRisks
            }).ToList()
        }).ToList()
    };

    private AssessmentQuestionUsage Q(int id) => QuestionUsage.GetValueOrDefault(id) ?? new AssessmentQuestionUsage();

    private AssessmentOptionUsage O(int id) => OptionUsage.GetValueOrDefault(id) ?? new AssessmentOptionUsage();

    private Task<T> Write<T>(string line, Func<T> land)
    {
        Writes.Add(line);
        Scopes.Add((line, ClientServices.Http.AgentCallContext.Current));
        if (FailBefore.Contains(line)) throw Failure(line);
        if (LostBefore.Contains(line)) throw new TaskCanceledException("The request timed out.");
        if (Ignored.Contains(line)) return Task.FromResult(default(T)!);
        var result = land();
        if (FailAfter.Contains(line)) throw new TaskCanceledException("The request timed out.");
        return Task.FromResult(result);
    }

    /// <summary>A server failure as the awaited structure calls raise it; its text must never reach the agent.</summary>
    public static Exception Failure(string what) =>
        new RestComunicationException("server text vault:v1:9:c2VjcmV0 " + what,
            new HttpRequestException("failed", null, HttpStatusCode.InternalServerError));

    public static AssessmentQuestion Question(int id, int assessmentId, int page, int order, string text,
        AssessmentAnswerType type = AssessmentAnswerType.MultipleChoice, string? condition = null, params AssessmentAnswer[] options) =>
        new()
        {
            Id = id, AssessmentId = assessmentId, PageNumber = page, Order = order, Question = text, AnswerType = type,
            ConditionJson = condition, AssessmentAnswers = options.Select(o =>
            {
                (o.QuestionId, o.AssessmentId) = (id, assessmentId);
                return o;
            }).ToList()
        };

    public static AssessmentAnswer Option(int id, string text, float score = 0, string subject = "", int order = 0) => new()
    {
        Id = id, Answer = text, RiskScore = score, RiskSubject = Encoding.UTF8.GetBytes(subject), Order = order,
        SubmitRisk = true, AssessmentScoringId = 7, RiskOwner = 4
    };

    public static string Rule(int source, string op, string? value) => new AssessmentCondition(source, op, value).ToJson();

    public static Assessment Copy(Assessment a) => new() { Id = a.Id, Name = a.Name, Created = a.Created, EntityId = a.EntityId };

    public static AssessmentQuestion Copy(AssessmentQuestion q) => new()
    {
        Id = q.Id, AssessmentId = q.AssessmentId, Question = q.Question, Order = q.Order, PageNumber = q.PageNumber,
        ParentQuestionId = q.ParentQuestionId, ConditionJson = q.ConditionJson, ExplanationMarkdown = q.ExplanationMarkdown,
        AnswerType = q.AnswerType, MinValue = q.MinValue, MaxValue = q.MaxValue, EntityFilterJson = q.EntityFilterJson,
        AssessmentAnswers = (q.AssessmentAnswers ?? new List<AssessmentAnswer>()).Select(Copy).ToList()
    };

    public static AssessmentAnswer Copy(AssessmentAnswer o) => new()
    {
        Id = o.Id, AssessmentId = o.AssessmentId, QuestionId = o.QuestionId, Answer = o.Answer, SubmitRisk = o.SubmitRisk,
        RiskSubject = o.RiskSubject?.ToArray() ?? Array.Empty<byte>(), RiskScore = o.RiskScore,
        AssessmentScoringId = o.AssessmentScoringId, RiskOwner = o.RiskOwner, Order = o.Order
    };
}
