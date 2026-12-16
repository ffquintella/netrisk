using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents.ReadTools;
using JetBrains.Annotations;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M85 (S71 D16): get_assessment_run_answers never hands an agent the entity of an answer that the server withheld from
/// the signed-in user — not its id, not its label — even when a row still carries them.
/// </summary>
[TestSubject(typeof(AgentReadMap))]
public class AgentAssessmentEntityRedactionTest
{
    private const string Secret = "Secret Unit";

    private static AgentReadFixtures Fixtures(bool redacted)
    {
        var fixtures = new AgentReadFixtures();
        fixtures.Questions.Add(new AssessmentQuestion
        {
            Id = 7, AssessmentId = 1, Question = "Which unit?", AnswerType = AssessmentAnswerType.Entity
        });
        fixtures.DraftAnswers.Add(new AssessmentRunAnswer
        {
            Id = 1, AssessmentRunId = 1, AssessmentQuestionId = 7, EntityId = 6,
            AnswerContentJson = $"\"{Secret} (#6)\"", EntityRedacted = redacted
        });
        return fixtures;
    }

    private static async Task<JsonObject> OnlyResponse(AgentReadFixtures fixtures)
    {
        var answer = await AgentReadRig.OverFixtures(fixtures, AgentReadRig.Everything())
            .CallAsync("get_assessment_run_answers", new JsonObject { ["assessment_id"] = 1, ["run_id"] = 1 });

        Assert.DoesNotContain(Secret, answer.Body);
        return answer.Data!["responses"]!["items"]!.AsArray().Single()!.AsObject();
    }

    [Fact]
    public async Task TestTheAgentDoesNotRevealAnEntityOutsideTheReadersScope()
    {
        var response = await OnlyResponse(Fixtures(redacted: true));

        Assert.True((bool)response["entity_redacted"]!);
        Assert.Null(response["entity_id"]);
        Assert.Null(response["value"]);
        Assert.Equal("entity", (string?)response["answer_type"]);
    }

    /// <summary>An entity the user may see is named by its id; its name stays with get_entity and the data policy.</summary>
    [Fact]
    public async Task TestTheAgentGetsTheIdOfAnEntityInsideTheReadersScope()
    {
        var response = await OnlyResponse(Fixtures(redacted: false));

        Assert.False((bool)response["entity_redacted"]!);
        Assert.Equal(6, (int)response["entity_id"]!);
    }
}
