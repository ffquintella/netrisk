using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M87 (T554, S73): the builder's side of co-work, driven through the real dispatcher and the structure tools. From the
/// moment an approved structure write starts until presence records what landed, a builder copy is refused (it is older
/// than a write <see cref="AgentPresence.ChangedSince"/> cannot know yet); after it landed, a copy from before it is
/// refused; and each tool lights the cards of the questions it changed.
/// </summary>
public partial class AgentEditToolTest
{
    private static readonly AgentItemRef BuilderAssessment = new(AgentItemKinds.Assessment, 1);

    [Fact]
    public async Task TestABuilderCopyIsRefusedWhileAnApprovedStructureWriteIsAppliedAndAfterItLands()
    {
        var (rig, f, _) = StructureRig();
        var cowork = new AssessmentBuilderCowork(rig.Rig.Presence, 1);
        var copy = rig.Rig.Time.GetUtcNow(); // the builder read its copy before the agent's write
        rig.Rig.Time.Advance(TimeSpan.FromSeconds(1));
        AssessmentBuilderConflict? whileSending = null;
        f.Assessments.When(s => s.SaveAssessmentAsync(Arg.Any<Assessment>()))
            .Do(_ => whileSending = cowork.Conflict(new[] { new AssessmentBuilderCopy(copy) }));

        var answer = await rig.CallAsync("update_assessment", f.ArgumentsFor("update_assessment"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("PUT assessment 1", Assert.Single(f.Structure.Writes));
        // While the PUT was being sent nothing had landed yet, and the builder was still refused.
        Assert.NotNull(whileSending);
        Assert.True(whileSending!.InFlight);
        Assert.Equal(new[] { "assessment.name", "impact.runs" }, whileSending.Change.Fields); // the rows the user approved
        Assert.Equal(rig.Agent.Name, whileSending.Change.AgentName);
        // Landed: no longer in flight, and the copy from before it is still refused; a copy read after it is not.
        Assert.Null(rig.Rig.Presence.WriteInFlight(BuilderAssessment));
        var landed = cowork.Conflict(new[] { new AssessmentBuilderCopy(copy) });
        Assert.False(landed!.InFlight);
        Assert.Null(cowork.Conflict(new[] { new AssessmentBuilderCopy(rig.Rig.Time.GetUtcNow()) }));
    }

    [Fact]
    public async Task TestAStructureWriteThatFailsLeavesNothingInFlightAndNoConflict()
    {
        var (rig, f, _) = StructureRig();
        var cowork = new AssessmentBuilderCowork(rig.Rig.Presence, 1);
        var copy = rig.Rig.Time.GetUtcNow();
        rig.Rig.Time.Advance(TimeSpan.FromSeconds(1));
        f.Structure.FailBefore.Add("PUT assessment 1");

        var answer = await rig.CallAsync("update_assessment", f.ArgumentsFor("update_assessment"));

        Assert.True(answer.IsError, answer.Body);
        Assert.Null(rig.Rig.Presence.WriteInFlight(BuilderAssessment));
        Assert.Null(cowork.Conflict(new[] { new AssessmentBuilderCopy(copy) })); // nothing landed: the user's save goes through
    }

    [Fact]
    public async Task TestADeclinedStructureWriteNeverMarksTheAssessment()
    {
        var (rig, f, _) = StructureRig((_, _) => false);
        var cowork = new AssessmentBuilderCowork(rig.Rig.Presence, 1);
        var copy = rig.Rig.Time.GetUtcNow();
        rig.Rig.Time.Advance(TimeSpan.FromSeconds(1));

        var answer = await rig.CallAsync("update_assessment_question", f.ArgumentsFor("update_assessment_question"));

        Assert.True(answer.IsError, answer.Body);
        Assert.Empty(f.Structure.Writes);
        Assert.Null(rig.Rig.Presence.WriteInFlight(BuilderAssessment));
        Assert.Null(cowork.Conflict(new[] { new AssessmentBuilderCopy(copy) }));
    }

    /// <summary>
    /// Review #6: a write whose outcome is unknown (it failed after its first request and the structure could not be read
    /// back) may have landed in part, so builder copies read before it are stale like after a landed write.
    /// </summary>
    [Fact]
    public async Task TestAStructureWriteWithAnUnknownOutcomeMakesOlderBuilderCopiesStale()
    {
        var (rig, f, _) = StructureRig();
        var cowork = new AssessmentBuilderCowork(rig.Rig.Presence, 1);
        var copy = rig.Rig.Time.GetUtcNow();
        rig.Rig.Time.Advance(TimeSpan.FromSeconds(1));
        f.Structure.OptionsStopAfterFirst = true; // the first option lands, then the request fails
        f.Structure.ReadBackFails = true;         // and the structure cannot be read back

        var answer = await rig.CallAsync("add_assessment_options", f.ArgumentsFor("add_assessment_options"));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.ServerError, answer.Status);
        Assert.Contains("POST options 10", f.Structure.Writes);
        Assert.Null(rig.Rig.Presence.WriteInFlight(BuilderAssessment));
        var conflict = cowork.Conflict(new[] { new AssessmentBuilderCopy(copy) });
        Assert.NotNull(conflict);
        Assert.False(conflict!.InFlight);
        Assert.Null(cowork.Conflict(new[] { new AssessmentBuilderCopy(rig.Rig.Time.GetUtcNow().AddSeconds(1)) }));
    }

    /// <summary>(tool, the questions whose cards its fixture call lights; empty for none).</summary>
    public static TheoryData<string, int[]> LitCards() => new()
    {
        { "update_assessment", Array.Empty<int>() },
        { "create_assessment_questions", Array.Empty<int>() },
        { "update_assessment_question", new[] { 11 } },
        { "arrange_assessment_questions", new[] { 12, 13 } },
        { "delete_assessment_question", new[] { 12 } },
        { "add_assessment_options", new[] { 10 } },
        { "update_assessment_option", new[] { 10 } },
        { "delete_assessment_option", new[] { 10 } }
    };

    [Theory]
    [MemberData(nameof(LitCards))]
    public async Task TestEachStructureToolLightsTheCardsOfTheQuestionsItChanged(string tool, int[] lit)
    {
        var (rig, f, _) = StructureRig();
        // The builder's option → question map, as its load before the write saw it.
        var owners = f.Structure.QuestionsOf(1).SelectMany(q => q.AssessmentAnswers).ToDictionary(o => o.Id, o => o.QuestionId);

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        var pending = rig.Rig.Presence.Unacknowledged(BuilderAssessment)!.Fields;
        var cards = AssessmentBuilderCowork.ChangedQuestions(pending, owners);
        Assert.Superset(new HashSet<int>(lit), new HashSet<int>(cards));
        if (lit.Length == 0) Assert.Empty(cards);
        foreach (var id in lit) Assert.Contains(id, cards);
        // A batch creation names its questions by position only: the builder lights the questions new to it instead.
        Assert.Equal(tool == "create_assessment_questions", AssessmentBuilderCowork.CreatesQuestions(pending));
    }
}
