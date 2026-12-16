using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using Model.Assessments;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M86 (S72 D8): get_assessment_run_answers carries the risk links of the run and of each answer, read-only, as the server
/// scoped them — the visible risks by id and subject, the others only as a count.
/// </summary>
[TestSubject(typeof(AgentReadMap))]
public class AgentAssessmentRiskLinksTest
{
    private static AssessmentLinkedRisk Linked(int id, string subject) => new() { RiskId = id, Subject = subject };

    private static AgentReadFixtures Fixtures(AssessmentRunRiskLinks? links, string? value = "\"Sim\"")
    {
        var fixtures = new AgentReadFixtures { RiskLinks = links };
        fixtures.Questions.Add(new AssessmentQuestion { Id = 7, AssessmentId = 1, Question = "Houveram achados críticos?" });
        fixtures.DraftAnswers.Add(new AssessmentRunAnswer
        {
            Id = 70, AssessmentRunId = 1, AssessmentQuestionId = 7, AnswerContentJson = value
        });
        return fixtures;
    }

    private static AssessmentRunRiskLinks Links() => new()
    {
        RunId = 1,
        Run = new AssessmentRiskLinkList { Risks = [Linked(500, "VPN sem MFA")], HiddenCount = 1 },
        Answers =
        [
            new AssessmentAnswerRiskLinks
            {
                AnswerId = 70, QuestionId = 7, Risks = [Linked(501, "Senha padrão")], HiddenCount = 2
            }
        ]
    };

    private static async Task<JsonObject> Call(AgentReadFixtures fixtures) =>
        (await AgentReadRig.OverFixtures(fixtures, AgentReadRig.Everything())
            .CallAsync("get_assessment_run_answers", new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1 })).Data!.AsObject();

    [Fact]
    public async Task TestTheAgentGetsTheRiskLinksOfTheRunAndOfEachAnswer()
    {
        var data = await Call(Fixtures(Links()));

        var run = data["risk_links"]!.AsObject();
        Assert.Equal(500, (int)run["risks"]!["items"]!.AsArray().Single()!["id"]!);
        Assert.Equal("VPN sem MFA", (string?)run["risks"]!["items"]!.AsArray().Single()!["subject"]);
        Assert.Equal(1, (int)run["hidden_count"]!);

        var answer = data["responses"]!["items"]!.AsArray().Single()!["risk_links"]!.AsObject();
        Assert.Equal(501, (int)answer["risks"]!["items"]!.AsArray().Single()!["id"]!);
        Assert.Equal(2, (int)answer["hidden_count"]!);
    }

    /// <summary>An answer that holds nothing but risk links is still listed, so its links reach the agent.</summary>
    [Fact]
    public async Task TestAnAnswerWithOnlyRiskLinksIsListed()
    {
        var data = await Call(Fixtures(Links(), value: null));

        var response = data["responses"]!["items"]!.AsArray().Single()!.AsObject();
        Assert.Null(response["value"]);
        Assert.Equal(501, (int)response["risk_links"]!["risks"]!["items"]!.AsArray().Single()!["id"]!);
    }

    /// <summary>When the links cannot be read the answers are still served, without links.</summary>
    [Fact]
    public async Task TestTheAnswersAreServedWhenTheLinksCannotBeRead()
    {
        var data = await Call(Fixtures(links: null));

        Assert.Null(data["risk_links"]);
        Assert.Null(data["responses"]!["items"]!.AsArray().Single()!["risk_links"]);
    }
}
