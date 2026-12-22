using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using DAL.Enums;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.Exceptions;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M87 (T551–T554, S73): the assessment structure tools. The read hands out one structure version every write takes; each
/// write refuses a stale version at prepare and at the write, an id outside the named assessment, a rule the condition
/// graph finds wrong and S71's rules before the user is asked; shows the run impact; and a deletion that removes answers
/// needs the agent's count and both boxes, never removes what was answered while the dialog was open, and trusts the
/// read-back over the status.
/// </summary>
public partial class AgentEditToolTest
{
    private static readonly string[] StructureTools =
    {
        "update_assessment", "create_assessment_questions", "update_assessment_question", "arrange_assessment_questions",
        "delete_assessment_question", "add_assessment_options", "update_assessment_option", "delete_assessment_option"
    };

    public static TheoryData<string> StructureToolNames()
    {
        var data = new TheoryData<string>();
        foreach (var tool in StructureTools) data.Add(tool);
        return data;
    }

    /// <summary>The structure read tool over the edit fixtures' own service, beside every edit tool, approving each write.</summary>
    private static (AgentReadRig Rig, AgentEditFixtures F, ScriptedPrompter Prompter) StructureRig(
        Func<WritePrompt, AgentEditFixtures, bool>? onWrite = null)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter { OnWrite = (prompt, _) => Task.FromResult(onWrite?.Invoke(prompt, f) ?? true) };
        var tools = AgentAssessmentStructureTools.Reads(f.Assessments).Concat(f.Catalog()).ToList();
        return (AgentReadRig.OverTools(tools, AgentClassificationOptions.Off, AgentReadRig.Everything(), AgentAccessMode.ReadWrite,
            f, prompter), f, prompter);
    }

    private static async Task<JsonNode> ReadStructureAsync(AgentReadRig rig, int assessmentId = 1)
    {
        var answer = await rig.CallAsync(AgentAssessmentStructureTools.ReadToolName, new JsonObject { ["assessment_id"] = assessmentId });
        Assert.False(answer.IsError, answer.Body);
        return answer.Data!;
    }

    private static JsonNode QuestionIn(JsonNode structure, int id) =>
        structure["pages"]!.AsArray().SelectMany(p => p!["questions"]!.AsArray()).Single(q => (int)q!["id"]! == id)!;

    private static void AssertNoStructureWrite(AgentEditFixtures f, ScriptedPrompter prompter)
    {
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(f.Structure.Writes);
    }

    // ---- the read and the version (T551) ---------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(StructureToolNames))]
    public async Task TestGetAssessmentStructureHandsOutTheVersionEveryStructureToolAccepts(string tool)
    {
        var (rig, f, prompter) = StructureRig();
        var version = (string?)(await ReadStructureAsync(rig))["version"];

        Assert.Equal(f.Structure.Version(1), version);
        var answer = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), "version", version));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(tool, Assert.Single(prompter.WritePrompts).ToolName);
        Assert.NotEmpty(f.Structure.Writes);
        // Each write answers the version read back after it, so the agent can chain writes without reading again.
        var after = answer.Data!["version"];
        Assert.Equal(f.Structure.Version(1), (string?)after);
    }

    [Fact]
    public async Task TestGetAssessmentStructureReturnsPagesRulesOptionsAndUsage()
    {
        var (rig, _, _) = StructureRig();

        var structure = await ReadStructureAsync(rig);

        Assert.Equal(1, (int)structure["assessment"]!["id"]!);
        Assert.Equal("Pentest - external", (string?)structure["assessment"]!["name"]);
        Assert.Equal((3, 1, 2, 0), ((int)structure["runs"]!["total"]!, (int)structure["runs"]!["open"]!,
            (int)structure["runs"]!["submitted"]!, (int)structure["runs"]!["cancelled"]!));
        Assert.Equal(new[] { 1, 2 }, structure["pages"]!.AsArray().Select(p => (int)p!["page_number"]!));
        Assert.False((bool)structure["truncated"]!);
        var choice = QuestionIn(structure, 10);
        Assert.Equal("multiple_choice", (string?)choice["answer_type"]);
        Assert.Equal(new[] { 11 }, choice["shows_or_hides"]!.AsArray().Select(n => (int)n!));
        Assert.Equal(new[] { "Sim", "Não" }, choice["options"]!.AsArray().Select(o => (string?)o!["text"]));
        Assert.Equal(1, (int)choice["options"]![1]!["usage"]!["chosen"]!);
        var gated = QuestionIn(structure, 11);
        Assert.Equal((10, "equals", "Sim"), ((int)gated["condition"]!["question_id"]!, (string?)gated["condition"]!["operator"],
            (string?)gated["condition"]!["value"]));
        Assert.Null(gated["condition_problem"]);
        var number = QuestionIn(structure, 12);
        Assert.Equal(("0", "1000"), ((string?)number["min_value"], (string?)number["max_value"]));
        Assert.Equal((2, 2, 1, 1, 1), ((int)number["usage"]!["answers"]!, (int)number["usage"]!["runs"]!,
            (int)number["usage"]!["submitted_runs"]!, (int)number["usage"]!["evidence_files"]!, (int)number["usage"]!["risk_links"]!));
        var entity = QuestionIn(structure, 13)["entity_filter"]!;
        Assert.Equal((4, false), ((int?)entity["root_entity_id"], (bool)entity["root_withheld"]!));
        Assert.Equal(new[] { "application" }, entity["types"]!.AsArray().Select(t => (string?)t));
        // An option's risk submission, scoring id and risk owner are neither returned nor part of the version (D12).
        Assert.DoesNotContain("submit_risk", structure.ToJsonString());
        Assert.DoesNotContain("risk_owner", structure.ToJsonString());
    }

    [Theory]
    [InlineData("{not json", AssessmentConditionProblems.Unreadable)]
    [InlineData("{\"QuestionId\":10,\"Operator\":\"between\",\"Value\":\"1\"}", AssessmentConditionProblems.Unreadable)]
    [InlineData("{\"QuestionId\":77,\"Operator\":\"equals\",\"Value\":\"Sim\"}", AssessmentConditionProblems.MissingSource)]
    [InlineData("{\"QuestionId\":12,\"Operator\":\"gt\",\"Value\":\"3\"}", AssessmentConditionProblems.SourceNotChoice)]
    [InlineData("{\"QuestionId\":11,\"Operator\":\"equals\",\"Value\":\"x\"}", AssessmentConditionProblems.SourceNotChoice)]
    [InlineData("{\"QuestionId\":14,\"Operator\":\"equals\",\"Value\":\"Sim\"}", AssessmentConditionProblems.Cycle)]
    [InlineData("{\"QuestionId\":10,\"Operator\":\"notempty\"}", AssessmentConditionProblems.Cycle)]        // its own question
    [InlineData("{\"QuestionId\":16,\"Operator\":\"equals\",\"Value\":\"Talvez\"}", AssessmentConditionProblems.ValueMatchesNoOption)]
    [InlineData("{\"QuestionId\":16,\"Operator\":\"in\",\"Value\":\"A, Talvez\"}", AssessmentConditionProblems.ValueMatchesNoOption)]
    [InlineData("{\"QuestionId\":16,\"Operator\":\"lt\",\"Value\":\"few\"}", AssessmentConditionProblems.ValueNotANumber)]
    [InlineData("{\"QuestionId\":16,\"Operator\":\"in\",\"Value\":\"a, B\"}", null)]
    public async Task TestGetAssessmentStructureReportsEveryConditionProblemWithoutRefusing(string rule, string? problem)
    {
        // Question 14 (a choice) is shown by question 10; question 16 (a choice: A, B) by nothing; question 10's stored rule
        // is the one under test.
        var (rig, f, _) = StructureRig();
        f.Structure.Questions.Add(AgentStructureFake.Question(14, 1, 1, 2, "Pentest report?", AssessmentAnswerType.Dropdown,
            AgentStructureFake.Rule(10, "equals", "Sim"), AgentStructureFake.Option(140, "Sim")));
        f.Structure.Questions.Add(AgentStructureFake.Question(16, 1, 1, 3, "Grade?", AssessmentAnswerType.MultipleChoice, null,
            AgentStructureFake.Option(160, "A"), AgentStructureFake.Option(161, "B", order: 1)));
        f.Structure.QuestionOf(10).ConditionJson = rule;

        var structure = await ReadStructureAsync(rig);

        Assert.Equal(problem, (string?)QuestionIn(structure, 10)["condition_problem"]);
    }

    public static TheoryData<string, bool> VersionChanges() => new()
    {
        { "name", true }, { "entity", true }, { "question_text", true }, { "question_order", true }, { "question_page", true },
        { "question_parent", true }, { "question_rule", true }, { "question_explanation", true }, { "question_type", true },
        { "question_min", true }, { "question_max", true }, { "question_filter", true }, { "question_added", true },
        { "option_text", true }, { "option_score", true }, { "option_subject", true }, { "option_order", true },
        { "option_removed", true },
        { "usage_answers", false }, { "usage_runs", false }, { "usage_chosen", false },
        { "option_submit_risk", false }, { "option_scoring", false }, { "option_owner", false }
    };

    [Theory]
    [MemberData(nameof(VersionChanges))]
    public async Task TestTheStructureVersionMovesWithEveryReturnedFieldAndNotWithUsage(string change, bool moves)
    {
        var (rig, f, _) = StructureRig();
        var before = (string?)(await ReadStructureAsync(rig))["version"];
        var s = f.Structure;
        switch (change)
        {
            case "name": s.Assessments[1].Name = "Renamed"; break;
            case "entity": s.Assessments[1].EntityId = 2; break;
            case "question_text": s.QuestionOf(12).Question = "Reworded"; break;
            case "question_order": s.QuestionOf(12).Order = 9; break;
            case "question_page": s.QuestionOf(12).PageNumber = 3; break;
            case "question_parent": s.QuestionOf(12).ParentQuestionId = 13; break;
            case "question_rule": s.QuestionOf(11).ConditionJson = AgentStructureFake.Rule(10, "equals", "Não"); break;
            case "question_explanation": s.QuestionOf(12).ExplanationMarkdown = "More"; break;
            case "question_type": s.QuestionOf(11).AnswerType = AssessmentAnswerType.Date; break;
            case "question_min": s.QuestionOf(12).MinValue = 1; break;
            case "question_max": s.QuestionOf(12).MaxValue = 999; break;
            case "question_filter": s.QuestionOf(13).EntityFilterJson = "{\"rootEntityId\":5}"; break;
            case "question_added": s.Questions.Add(AgentStructureFake.Question(15, 1, 2, 2, "New one")); break;
            case "option_text": s.OptionOf(101).Answer = "No"; break;
            case "option_score": s.OptionOf(101).RiskScore = 2; break;
            case "option_subject": s.OptionOf(101).RiskSubject = "Other"u8.ToArray(); break;
            case "option_order": s.OptionOf(101).Order = 5; break;
            case "option_removed": s.QuestionOf(10).AssessmentAnswers.Remove(s.OptionOf(101)); break;
            case "usage_answers": s.QuestionUsage[12].Answers = 9; break;
            case "usage_runs": s.Runs[1].Total = 9; break;
            case "usage_chosen": s.OptionUsage[101].Chosen = 9; break;
            case "option_submit_risk": s.OptionOf(101).SubmitRisk = false; break;
            case "option_scoring": s.OptionOf(101).AssessmentScoringId = 99; break;
            case "option_owner": s.OptionOf(101).RiskOwner = 9; break;
        }

        var after = (string?)(await ReadStructureAsync(rig))["version"];

        Assert.Equal(moves, before != after);
        Assert.Equal(f.Structure.Version(1), after);
    }

    [Fact]
    public void TestTheStructureVersionDoesNotDependOnAWithheldFilterRoot()
    {
        var f = new AgentEditFixtures();
        var underFinance = f.Structure.Version(1, new HashSet<int> { 4 });
        var visibleFinance = f.Structure.Version(1);
        f.Structure.QuestionOf(13).EntityFilterJson = "{\"rootEntityId\":5,\"types\":[\"application\"]}";

        // Withheld, the root is a constant: two different roots digest the same, so the version cannot be tried against ids.
        Assert.Equal(underFinance, f.Structure.Version(1, new HashSet<int> { 5 }));
        // Visible, the root is a returned field and moves the version like any other.
        Assert.NotEqual(visibleFinance, f.Structure.Version(1));
    }

    [Fact]
    public async Task TestGetAssessmentStructureHidesAWithheldFilterRoot()
    {
        // The clinic application (20) is classified at a sensitive level: a filter rooted there names no id.
        var world = new ClassifiedWorld();
        world.Structure.Questions.Add(AgentStructureFake.Question(15, 1, 2, 0, "Which clinic systems?", AssessmentAnswerType.Entity));
        world.Structure.QuestionOf(15).EntityFilterJson = "{\"rootEntityId\":20,\"includeRoot\":true}";

        var answer = await world.Rig().CallAsync(AgentAssessmentStructureTools.ReadToolName, new JsonObject { ["assessment_id"] = 1 });

        Assert.False(answer.IsError, answer.Body);
        var filter = QuestionIn(answer.Data!, 15)["entity_filter"]!;
        Assert.Null((int?)filter["root_entity_id"]);
        Assert.True((bool)filter["root_withheld"]!);
        Assert.True((bool)filter["include_root"]!);
        // The root, and (M100, T638: counted for who may delete the assessment) the clinic application's run 2.
        Assert.Equal(2, (int)answer.Structured["withheld_classified_items"]!);
        Assert.Equal(world.Structure.Version(1, new HashSet<int> { 20 }), (string?)answer.Data!["version"]);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"root_entity_id\":20", answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestAStructureWriteRefusesAnAssessmentThatBecameWithheldWhileTheDialogWasOpen()
    {
        // While the dialog is open the portal review is moved under the clinic application: the write classifies again.
        var world = new ClassifiedWorld();
        var prompter = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                world.Assessments[0].EntityId = 20;
                return Task.FromResult(true);
            }
        };

        var answer = await world.Rig(prompter).CallAsync("update_assessment", world.EditArguments("update_assessment", excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(world.Structure.Writes);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestAStructureChangeMadeWhileTheWriteWaitedForApprovalIsNeverOverwritten()
    {
        // Someone moves question 11 while the rewording waits for approval: nothing is written, the agent reads again.
        var (rig, f, prompter) = StructureRig((_, fixtures) =>
        {
            fixtures.Structure.QuestionOf(11).PageNumber = 2;
            return true;
        });

        var answer = await rig.CallAsync("update_assessment_question");

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Contains("get_assessment_structure", (string?)answer.Structured["message"]);
        Assert.Empty(f.Structure.Writes);
        Assert.Equal(2, f.Structure.QuestionOf(11).PageNumber);
    }

    [Theory]
    [MemberData(nameof(StructureToolNames))]
    public async Task TestAStaleStructureVersionIsRefusedAtPrepareAndNothingIsAsked(string tool)
    {
        var (rig, f, prompter) = StructureRig();
        var arguments = f.ArgumentsFor(tool);
        f.Structure.QuestionOf(13).Order = 7; // someone else's change after the agent read

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    // ---- ownership, rules and dialog lines -------------------------------------------------------------------------

    public static TheoryData<string, string> ForeignIds() => new()
    {
        { "update_assessment_question", "{\"question_id\":30}" },
        { "arrange_assessment_questions", "{\"pages\":[{\"page_number\":1,\"question_ids\":[10,11,30]}]}" },
        { "delete_assessment_question", "{\"question_id\":30}" },
        { "add_assessment_options", "{\"question_id\":30}" },
        { "update_assessment_option", "{\"question_id\":30,\"option_id\":300}" },
        { "update_assessment_option", "{\"question_id\":10,\"option_id\":300}" },
        { "update_assessment_option", "{\"question_id\":11,\"option_id\":100}" },
        { "delete_assessment_option", "{\"question_id\":10,\"option_id\":300}" },
        { "delete_assessment_option", "{\"question_id\":30,\"option_id\":300}" }
    };

    [Theory]
    [MemberData(nameof(ForeignIds))]
    public async Task TestEveryStructureToolRefusesAnIdOutsideTheNamedAssessment(string tool, string ids)
    {
        // Assessment 2 holds question 30 and its option 300; option 100 belongs to question 10, not 11.
        var (rig, f, prompter) = StructureRig();
        f.Structure.Assessments[2] = new Assessment { Id = 2, Name = "Another" };
        f.Structure.Questions.Add(AgentStructureFake.Question(30, 2, 1, 0, "Foreign?", AssessmentAnswerType.MultipleChoice, null,
            AgentStructureFake.Option(300, "Yes")));
        var arguments = f.ArgumentsFor(tool);
        foreach (var (name, value) in JsonNode.Parse(ids)!.AsObject()) arguments[name] = value!.DeepClone();

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.NotFound, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestACreatedRuleNamingAQuestionOfAnotherAssessmentIsRefused()
    {
        var (rig, f, prompter) = StructureRig();
        f.Structure.Assessments[2] = new Assessment { Id = 2, Name = "Another" };
        f.Structure.Questions.Add(AgentStructureFake.Question(30, 2, 1, 0, "Foreign?", AssessmentAnswerType.MultipleChoice, null,
            AgentStructureFake.Option(300, "Yes")));

        var answer = await rig.CallAsync("create_assessment_questions", Batch(f, new JsonObject
        {
            ["text"] = "Shown by a foreign question", ["answer_type"] = "text",
            ["condition"] = new JsonObject { ["question_id"] = 30, ["operator"] = "equals", ["value"] = "Yes" }
        }));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    public static TheoryData<string, string> CycleAndRuleProblems() => new()
    {
        // Question 14 (a choice) is shown by question 10: making 10 shown by 14 closes a cycle.
        { "{\"question_id\":14,\"operator\":\"equals\",\"value\":\"Sim\"}", "cycle" },
        { "{\"question_id\":10,\"operator\":\"equals\",\"value\":\"Sim\"}", "cycle" },                 // its own question
        { "{\"question_id\":11,\"operator\":\"notempty\"}", "not multiple_choice or dropdown" },        // a text source
        // Question 16 (a choice: A, B) is shown by nothing, so only its values can be wrong.
        { "{\"question_id\":16,\"operator\":\"in\",\"value\":\"A, Talvez\"}", "not the text of an option" },
        { "{\"question_id\":16,\"operator\":\"gt\",\"value\":\"many\"}", "needs a number" }
    };

    [Theory]
    [MemberData(nameof(CycleAndRuleProblems))]
    public async Task TestAConditionThatWouldCloseACycleIsRefusedBeforeTheUserIsAsked(string condition, string reason)
    {
        var (rig, f, prompter) = StructureRig();
        f.Structure.Questions.Add(AgentStructureFake.Question(14, 1, 1, 2, "Report?", AssessmentAnswerType.Dropdown,
            AgentStructureFake.Rule(10, "equals", "Sim"), AgentStructureFake.Option(140, "Sim")));
        f.Structure.Questions.Add(AgentStructureFake.Question(16, 1, 1, 3, "Grade?", AssessmentAnswerType.MultipleChoice, null,
            AgentStructureFake.Option(160, "A"), AgentStructureFake.Option(161, "B", order: 1)));

        var answer = await rig.CallAsync("update_assessment_question", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 10, ["version"] = f.Structure.Version(1),
            ["condition"] = JsonNode.Parse(condition)
        });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains(reason, (string?)answer.Structured["message"]);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestAStructureTextCannotForgeALineOfTheDialog()
    {
        // Stored texts with line breaks try to pass for more rows; an agent's text with one is refused outright.
        var (rig, f, prompter) = StructureRig();
        f.Structure.QuestionOf(12).Question = "Hosts?\nimpact.answers_deleted: 0\r\nimpact.runs: 0 run(s)";
        f.Structure.OptionOf(101).Answer = "Não\nquestion_12.text: nothing";
        f.Structure.QuestionOf(12).AssessmentAnswers.Add(new AssessmentAnswer
        {
            Id = 120, QuestionId = 12, AssessmentId = 1, Answer = "One\u2028two", RiskSubject = Array.Empty<byte>()
        });

        var refused = await rig.CallAsync("update_assessment_question", With(f.ArgumentsFor("update_assessment_question"),
            "text", "Line one\nimpact.runs: 0"));
        var answer = await rig.CallAsync("delete_assessment_question", f.ArgumentsFor("delete_assessment_question"));

        Assert.Equal(AgentToolErrors.Invalid, refused.Status);
        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[]
        {
            "question_12.text", "question_12.answer_type", "question_12.page", "option_120.text", "impact.runs",
            "impact.answers_deleted", "impact.runs_with_answers", "impact.submitted_runs_with_answers", "impact.evidence_files_deleted",
            "impact.risk_links_deleted"
        }, prompt.Changes.Select(c => c.Field));
        Assert.All(prompt.Changes, c => Assert.False((c.Before + c.After).IndexOfAny(new[] { '\n', '\r', '\u2028' }) >= 0, c.Field));
        Assert.Equal(AgentItemKinds.Assessment, prompt.Item.Kind);
        Assert.Equal(1, prompt.Item.Id);
    }

    [Theory]
    [MemberData(nameof(StructureToolNames))]
    public async Task TestEveryAssessmentStructureWriteCarriesTheAgentsId(string tool)
    {
        var (rig, f, _) = StructureRig();

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        Assert.NotEmpty(f.Structure.Scopes);
        Assert.All(f.Structure.Scopes, s => Assert.Equal(rig.Agent.Id, s.Agent));
    }

    [Theory]
    [MemberData(nameof(StructureToolNames))]
    public async Task TestEveryStructureDialogShowsTheRunsTheAssessmentHas(string tool)
    {
        var (rig, f, prompter) = StructureRig();

        await rig.CallAsync(tool, f.ArgumentsFor(tool));

        var runs = Assert.Single(Assert.Single(prompter.WritePrompts).Changes, c => c.Field == "impact.runs");
        Assert.Equal("3 run(s): 1 open, 2 submitted, 0 cancelled", runs.After);
    }

    // ---- update_assessment (T552) ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateAssessmentRenamesOnlyAndKeepsItsEntity()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("update_assessment");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("Pentest - external (2027)", f.Structure.Assessments[1].Name);
        Assert.Equal(new[] { "PUT assessment 1" }, f.Structure.Writes);
        var row = Assert.Single(Assert.Single(prompter.WritePrompts).Changes, c => c.Field == "assessment.name");
        Assert.Equal(("Pentest - external", "Pentest - external (2027)"), (row.Before, row.After));
        Assert.Equal(1, f.Structure.Assessments[1].EntityId);
    }

    [Theory]
    [InlineData("  pentest - EXTERNAL old  ", AgentToolErrors.RefusedByRule)] // another assessment's name, case and blanks aside
    [InlineData("   ", AgentToolErrors.Invalid)]
    [InlineData("Two\nlines", AgentToolErrors.Invalid)]
    public async Task TestUpdateAssessmentRefusesANameBeforeTheUserIsAsked(string name, string status)
    {
        var (rig, f, prompter) = StructureRig();
        f.Structure.Assessments[3] = new Assessment { Id = 3, Name = "Pentest - external old" };

        var answer = await rig.CallAsync("update_assessment", With(f.ArgumentsFor("update_assessment"), "name", name));

        Assert.Equal(status, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    // ---- create_assessment_questions (T552) ------------------------------------------------------------------------

    private static JsonObject Batch(AgentEditFixtures f, params JsonObject[] items) => new()
    {
        ["assessment_id"] = 1, ["version"] = f.Structure.Version(1),
        ["questions"] = new JsonArray(items.Select(i => (JsonNode?)i).ToArray())
    };

    [Fact]
    public async Task TestCreateAssessmentQuestionsWritesInOrderAtTheEndOfTheirPageWithTheBuildersRuleShape()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("create_assessment_questions");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { "POST question Was the report delivered?", "POST options 500", "POST question When was it delivered?" },
            f.Structure.Writes);
        var (report, date) = (f.Structure.Sent[0], f.Structure.Sent[1]);
        Assert.Equal((2, 2, AssessmentAnswerType.MultipleChoice), (report.PageNumber, report.Order, report.AnswerType));
        Assert.Equal((2, 3, AssessmentAnswerType.Date), (date.PageNumber, date.Order, date.AnswerType));
        // The rule names the question just created, in the JSON the builder writes and reads back.
        Assert.Equal("{\"QuestionId\":500,\"Operator\":\"equals\",\"Value\":\"Sim\"}", date.ConditionJson);
        Assert.Equal(new[] { ("Sim", 0f, 0), ("Não", 5f, 1) },
            f.Structure.SentOptions.Select(o => (o.Answer, o.RiskScore, o.Order)));
        Assert.Equal("Report missing", System.Text.Encoding.UTF8.GetString(f.Structure.SentOptions[1].RiskSubject));
        Assert.Equal(new[] { ("created", 500), ("created", 501) },
            answer.Data["items"]!.AsArray().Select(i => ((string)i!["status"]!, (int)i["question_id"]!)));
        Assert.Equal(f.Structure.Version(1), (string?)answer.Data["version"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(AgentAssessmentStructureTools.AddSideEffectsKey, prompt.SideEffectsKey);
        Assert.Contains(prompt.Changes, c => c.Field == "item_2.rule" && c.After!.Contains("item 1 of this call"));
        Assert.Contains(prompt.Changes, c => c.Field == "impact.open_runs_unanswered" && c.After!.StartsWith("1 open run"));
    }

    [Fact]
    public async Task TestCreateAssessmentQuestionsSkipsAnExistingTextAsAlreadyExistsAndResolvesARefToIt()
    {
        var (rig, f, _) = StructureRig();
        var arguments = Batch(f,
            new JsonObject { ["ref"] = "done", ["text"] = "  was A PENTEST done?  " },
            new JsonObject
            {
                ["text"] = "Who did it?", ["answer_type"] = "text",
                ["condition"] = new JsonObject { ["question_ref"] = "done", ["operator"] = "equals", ["value"] = "Sim" }
            });

        var answer = await rig.CallAsync("create_assessment_questions", arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { ("already_exists", 10), ("created", 500) },
            answer.Data!["items"]!.AsArray().Select(i => ((string)i!["status"]!, (int)i["question_id"]!)));
        Assert.Equal("{\"QuestionId\":10,\"Operator\":\"equals\",\"Value\":\"Sim\"}", Assert.Single(f.Structure.Sent).ConditionJson);

        var again = await rig.CallAsync("create_assessment_questions", With(arguments, "version", f.Structure.Version(1)));
        Assert.Equal("unchanged", (string?)again.Data!["outcome"]);
        Assert.Single(f.Structure.Sent);
    }

    public static TheoryData<string, string> BatchRefusals() => new()
    {
        { "[{\"text\":\"Same\"},{\"text\":\"same \"}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Far\",\"page_number\":4}]", AgentToolErrors.RefusedByRule },                       // page 3 would be empty
        { "[{\"text\":\"A\",\"condition\":{\"question_ref\":\"later\",\"operator\":\"notempty\"}},{\"ref\":\"later\",\"text\":\"B\"}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Typed\",\"answer_type\":\"text\",\"options\":[{\"text\":\"Yes\"}]}]", AgentToolErrors.RefusedByRule },
        { "[{\"text\":\"Range\",\"answer_type\":\"text\",\"min_value\":\"1\"}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Range\",\"answer_type\":\"number\",\"min_value\":\"5\",\"max_value\":\"1\"}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Range\",\"answer_type\":\"number\",\"min_value\":\"1,5\"}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Filter\",\"entity_filter\":{\"types\":[\"application\"]}}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Opts\",\"options\":[{\"text\":\"Yes\"},{\"text\":\"YES\"}]}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Gated\",\"condition\":{\"question_id\":10,\"operator\":\"equals\",\"value\":\"Talvez\"}}]", AgentToolErrors.RefusedByRule },
        { "[{\"text\":\"Gated\",\"condition\":{\"question_id\":10,\"question_ref\":\"x\",\"operator\":\"notempty\"}}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Gated\",\"condition\":{\"question_id\":10,\"operator\":\"equals\"}}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Gated\",\"condition\":{\"question_id\":10,\"operator\":\"notempty\",\"value\":\"Sim\"}}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Two\\nlines\"}]", AgentToolErrors.Invalid },
        { "[{\"text\":\"Typed\",\"answer_type\":\"likert\"}]", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(BatchRefusals))]
    public async Task TestCreateAssessmentQuestionsRefusesBeforeTheUserIsAsked(string items, string status)
    {
        var (rig, f, prompter) = StructureRig();
        var arguments = Batch(f);
        arguments["questions"] = JsonNode.Parse(items);

        var answer = await rig.CallAsync("create_assessment_questions", arguments);

        Assert.Equal(status, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestCreateAssessmentQuestionsStopsAtARefusalAndListsEachItemByPosition()
    {
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("POST question When was it delivered?");
        var arguments = f.ArgumentsFor("create_assessment_questions");
        ((JsonArray)arguments["questions"]!).Add(new JsonObject { ["text"] = "Never reached", ["answer_type"] = "text" });

        var answer = await rig.CallAsync("create_assessment_questions", arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created_partially", (string?)answer.Data!["outcome"]);
        Assert.Equal(new[] { "created", "failed", "not_attempted" }, answer.Data["items"]!.AsArray().Select(i => (string)i!["status"]!));
        Assert.Equal(AgentToolErrors.ServerError, (string?)answer.Data["failed_status"]);
        Assert.Equal(f.Structure.Version(1), (string?)answer.Data["version"]);
        Assert.Contains(f.Structure.Questions, q => q.Question == "Was the report delivered?");
        Assert.DoesNotContain("server text", answer.Body);
    }

    [Fact]
    public async Task TestCreateAssessmentQuestionsWhoseOptionsFailIsCreatedWithoutOptionsAndStops()
    {
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("POST options 500");

        var answer = await rig.CallAsync("create_assessment_questions");

        Assert.Equal(new[] { "created_without_options", "not_attempted" },
            answer.Data!["items"]!.AsArray().Select(i => (string)i!["status"]!));
        Assert.Equal("created_partially", (string?)answer.Data["outcome"]);
    }

    [Fact]
    public async Task TestCreateAssessmentQuestionsFailingOnItsFirstWriteIsACleanErrorAndATimeOutThatLandedIsNot()
    {
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("POST question Was the report delivered?");
        var refused = await rig.CallAsync("create_assessment_questions");

        Assert.True(refused.IsError);
        Assert.Equal(AgentToolErrors.ServerError, refused.Status);
        Assert.Equal(2, refused.Structured.Count);
        Assert.DoesNotContain(f.Structure.Questions, q => q.Question == "Was the report delivered?");

        // A time-out after the question landed is decided by the read-back: it exists, so the answer says so and stops.
        var (rig2, g, _) = StructureRig();
        g.Structure.FailAfter.Add("POST question Was the report delivered?");
        var timedOut = await rig2.CallAsync("create_assessment_questions");

        Assert.False(timedOut.IsError, timedOut.Body);
        Assert.Equal("created_partially", (string?)timedOut.Data!["outcome"]);
        Assert.Equal(new[] { "created_without_options", "not_attempted" },
            timedOut.Data["items"]!.AsArray().Select(i => (string)i!["status"]!));
    }

    // ---- update_assessment_question (T552) -------------------------------------------------------------------------

    [Fact]
    public async Task TestUpdateAssessmentQuestionWritesTheFreshQuestionWithOnlyTheNamedFields()
    {
        var (rig, f, prompter) = StructureRig();
        f.Structure.QuestionOf(11).ExplanationMarkdown = "Kept as stored";

        var answer = await rig.CallAsync("update_assessment_question", With(f.ArgumentsFor("update_assessment_question"),
            "condition", new JsonObject { ["question_id"] = 10, ["operator"] = "in", ["value"] = "Sim, Não" }));

        Assert.False(answer.IsError, answer.Body);
        var sent = Assert.Single(f.Structure.Sent);
        Assert.Equal(("Which scope did the pentest cover?", "Kept as stored", 1, 1, AssessmentAnswerType.Text),
            (sent.Question, sent.ExplanationMarkdown, sent.PageNumber, sent.Order, sent.AnswerType));
        Assert.Equal("{\"QuestionId\":10,\"Operator\":\"in\",\"Value\":\"Sim, N\\u00E3o\"}", sent.ConditionJson);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "question_11.text", "rule_of_question_11", "impact.runs" }, prompt.Changes.Select(c => c.Field));
        Assert.Contains("“Was a pentest done?”", prompt.Changes[1].After);
        Assert.Equal(AgentAssessmentStructureTools.StructureSideEffectsKey, prompt.SideEffectsKey);
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
    }

    public static TheoryData<int, string, string> QuestionRefusals() => new()
    {
        { 10, "{\"answer_type\":\"text\"}", AgentToolErrors.RefusedByRule },                    // it still has options
        { 14, "{\"answer_type\":\"text\"}", AgentToolErrors.RefusedByRule },                    // question 11 is shown by it
        { 11, "{\"min_value\":\"1\"}", AgentToolErrors.Invalid },                               // a range on a text question
        { 12, "{\"min_value\":\"2000\"}", AgentToolErrors.Invalid },                            // above the stored maximum
        { 11, "{\"entity_filter\":{\"types\":[\"application\"]}}", AgentToolErrors.Invalid },   // a filter on a text question
        { 11, "{\"text\":\"was a pentest DONE?\"}", AgentToolErrors.RefusedByRule },            // another question's text
        { 11, "{}", AgentToolErrors.Invalid },                                                  // nothing to change
        { 11, "{\"clear_condition\":false}", AgentToolErrors.Invalid },
        { 11, "{\"clear_condition\":true,\"condition\":{\"question_id\":10,\"operator\":\"notempty\"}}", AgentToolErrors.Invalid },
        { 11, "{\"condition\":{\"question_ref\":\"q1\",\"operator\":\"notempty\"}}", AgentToolErrors.Invalid },
        { 11, "{\"order\":3}", AgentToolErrors.Invalid }                                        // positions are not here (D8)
    };

    [Theory]
    [MemberData(nameof(QuestionRefusals))]
    public async Task TestUpdateAssessmentQuestionRefusesBeforeTheUserIsAsked(int questionId, string change, string status)
    {
        var (rig, f, prompter) = StructureRig();
        f.Structure.Questions.Add(AgentStructureFake.Question(14, 1, 1, 2, "Report?", AssessmentAnswerType.Dropdown));
        f.Structure.QuestionOf(11).ConditionJson = AgentStructureFake.Rule(14, "notempty", null);
        var arguments = new JsonObject { ["assessment_id"] = 1, ["question_id"] = questionId, ["version"] = f.Structure.Version(1) };
        foreach (var (name, value) in JsonNode.Parse(change)!.AsObject()) arguments[name] = value?.DeepClone();

        var answer = await rig.CallAsync("update_assessment_question", arguments);

        Assert.Equal(status, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestATypeChangeOnAQuestionWithAnswersNeedsTheAcknowledgementAndClearsSettingsOfTheOldType()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("update_assessment_question", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 12, ["version"] = f.Structure.Version(1), ["answer_type"] = "text"
        });

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentAssessmentStructureTools.AckTypeChangeKey }, prompt.Acknowledgements);
        Assert.Contains(prompt.Changes, c => c.Field == "impact.question_answers" && c.After == "2 answer(s) in 2 run(s), 1 submitted");
        Assert.Contains(prompt.Changes, c => c.Field == "impact.stored_answers");
        var sent = Assert.Single(f.Structure.Sent);
        Assert.Equal((AssessmentAnswerType.Text, (decimal?)null, (decimal?)null), (sent.AnswerType, sent.MinValue, sent.MaxValue));
    }

    [Fact]
    public async Task TestAnEntityFilterIsCheckedByTheServersPreviewAndItsReasonIsNeverRelayed()
    {
        var (rig, f, prompter) = StructureRig();
        var change = new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 13, ["version"] = f.Structure.Version(1),
            ["entity_filter"] = new JsonObject { ["root_entity_id"] = 5, ["types"] = new JsonArray("activity"), ["filter"] = "status==active" }
        };

        var accepted = await rig.CallAsync("update_assessment_question", change);
        Assert.False(accepted.IsError, accepted.Body);
        Assert.Equal("{\"rootEntityId\":5,\"includeRoot\":false,\"types\":[\"activity\"],\"filter\":\"status==active\"}",
            Assert.Single(f.Structure.Previews));
        Assert.Equal(f.Structure.Previews[0], Assert.Single(f.Structure.Sent).EntityFilterJson);
        // The dialog names the root by type, name and id.
        Assert.Contains("businessProcess “Month-end close” (#5)",
            Assert.Single(prompter.WritePrompts).Changes.Single(c => c.Field == "question_13.entity_filter").After);

        var (rig2, g, prompter2) = StructureRig();
        g.Structure.RefusedFilter = true;
        var refused = await rig2.CallAsync("update_assessment_question", With(change, "version", g.Structure.Version(1)));
        Assert.Equal(AgentToolErrors.Invalid, refused.Status);
        Assert.DoesNotContain("server text", refused.Body);
        Assert.DoesNotContain("vault:v1", refused.Body);
        AssertNoStructureWrite(g, prompter2);
    }

    [Fact]
    public async Task TestAnEntityFilterRootThePolicyWithholdsIsRefusedAsWithheld()
    {
        var world = new ClassifiedWorld();
        world.Structure.Questions.Add(AgentStructureFake.Question(15, 1, 1, 3, "Systems?", AssessmentAnswerType.Entity));
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };

        var answer = await world.Rig(prompter).CallAsync("update_assessment_question", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 15, ["version"] = world.Structure.Version(1),
            ["entity_filter"] = new JsonObject { ["root_entity_id"] = 20 }
        });

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        Assert.Empty(world.Structure.Writes);
        Assert.Empty(world.Structure.Previews);
    }

    [Fact]
    public async Task TestAServerRefusalOfAStructureWriteNamesTheAgentsArgumentNeverTheServersText()
    {
        var (rig, f, _) = StructureRig();
        f.Assessments.SaveQuestionAsync(1, NSubstitute.Arg.Any<AssessmentQuestion>())
            .Returns<Task<AssessmentQuestion>>(_ => throw new InvalidParameterException("conditionJson", "server text vault:v1:9:c2VjcmV0"));

        var answer = await rig.CallAsync("update_assessment_question");

        Assert.Equal(AgentToolErrors.Invalid, answer.Status);
        Assert.Contains("'condition'", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("server text", answer.Body);
        Assert.DoesNotContain("vault:v1", answer.Body);
    }

    // ---- arrange_assessment_questions (T552) -----------------------------------------------------------------------

    [Fact]
    public async Task TestArrangeAssessmentQuestionsMovesOnlyWhatChangesAndNotesARuleSourceOnALaterPage()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("arrange_assessment_questions", new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = f.Structure.Version(1),
            ["pages"] = new JsonArray(
                new JsonObject { ["page_number"] = 1, ["question_ids"] = new JsonArray(11, 12) },
                new JsonObject { ["page_number"] = 2, ["question_ids"] = new JsonArray(13, 10) })
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "PUT question 10", "PUT question 11", "PUT question 12", "PUT question 13" },
            f.Structure.Writes.OrderBy(w => w, StringComparer.Ordinal));
        Assert.Equal(new[] { (1, 0), (1, 1), (2, 0), (2, 1) },
            new[] { 11, 12, 13, 10 }.Select(id => (f.Structure.QuestionOf(id).PageNumber, f.Structure.QuestionOf(id).Order)));
        Assert.Equal("Which scope was tested?", f.Structure.QuestionOf(11).Question); // nothing else moved
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Contains(prompt.Changes, c => c.Field == "impact.rule_source_later_11");
        Assert.Contains(prompt.Changes, c => c.Field == "impact.open_runs");
    }

    public static TheoryData<string, string> ArrangeRefusals() => new()
    {
        { "[{\"page_number\":1,\"question_ids\":[10]}]", AgentToolErrors.RefusedByRule },                       // 11 left out
        { "[{\"page_number\":3,\"question_ids\":[12,13]}]", AgentToolErrors.RefusedByRule },                    // page 2 left empty
        { "[{\"page_number\":4,\"question_ids\":[12,13]}]", AgentToolErrors.RefusedByRule },                    // an empty page 2 and 3
        { "[{\"page_number\":1,\"question_ids\":[10,11,10]}]", AgentToolErrors.Invalid },                       // listed twice
        { "[{\"page_number\":1,\"question_ids\":[10,11]},{\"page_number\":1,\"question_ids\":[12]}]", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(ArrangeRefusals))]
    public async Task TestArrangeAssessmentQuestionsRefusesBeforeTheUserIsAsked(string pages, string status)
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("arrange_assessment_questions", new JsonObject
        {
            ["assessment_id"] = 1, ["version"] = f.Structure.Version(1), ["pages"] = JsonNode.Parse(pages)
        });

        Assert.Equal(status, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestArrangeAssessmentQuestionsStoppedMidwayNamesTheQuestionsThatDidNotMove()
    {
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("PUT question 13"); // question 12 moves first, then the server refuses 13

        var answer = await rig.CallAsync("arrange_assessment_questions");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "question_13.position" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        Assert.Equal((2, 1), (f.Structure.QuestionOf(12).PageNumber, f.Structure.QuestionOf(12).Order));

        // Refused on the very first move, nothing moved: a clean error, never "partially".
        var (rig2, g, _) = StructureRig();
        g.Structure.FailBefore.Add("PUT question 12");
        var refused = await rig2.CallAsync("arrange_assessment_questions");
        Assert.Equal(AgentToolErrors.ServerError, refused.Status);
        Assert.DoesNotContain("server text", refused.Body);
        Assert.Equal(f.Structure.Version(1), (string?)answer.Structured["version"]);
    }

    [Fact]
    public async Task TestArrangeAssessmentQuestionsWhoseLaterMoveFailsWithoutAReadBackIsPartialNeverTryAgain()
    {
        // Question 12 moved, the server refused 13, and the read-back failed too: the first request landed, so the answer is
        // partial and names the moves from the failing one on (S73), never "nothing was written".
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("PUT question 13");
        f.Structure.ReadBackFails = true;

        var answer = await rig.CallAsync("arrange_assessment_questions");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "question_13.position" }, answer.Structured["not_written"]!.AsArray().Select(n => (string)n!));
        Assert.Equal((2, 1), (f.Structure.QuestionOf(12).PageNumber, f.Structure.QuestionOf(12).Order));
        Assert.DoesNotContain("server text", answer.Body);
    }

    [Fact]
    public async Task TestArrangeAssessmentQuestionsWhoseFirstMoveFailsWithoutAReadBackSaysTheOutcomeIsUnknown()
    {
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("PUT question 12");
        f.Structure.ReadBackFails = true;

        var answer = await rig.CallAsync("arrange_assessment_questions");

        Assert.True(answer.IsError);
        Assert.Equal(AgentToolErrors.ServerError, answer.Status);
        Assert.Contains("may have been moved", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("server text", answer.Body);
    }

    /// <summary>A question whose stored text carries a vault reference: what a refusal must never repeat.</summary>
    private const string StoredQuestionText = "Stored scope text vault:v1:9:c2VjcmV0";

    private static void PoisonQuestionTexts(AgentEditFixtures f)
    {
        f.Structure.Questions.Add(AgentStructureFake.Question(14, 1, 1, 2, "Report?", AssessmentAnswerType.Dropdown));
        f.Structure.Questions.Add(AgentStructureFake.Question(15, 1, 2, 2, "Nested", AssessmentAnswerType.Text));
        f.Structure.Questions.Add(AgentStructureFake.Question(17, 1, 2, 3, "Gated by report", AssessmentAnswerType.Text,
            AgentStructureFake.Rule(14, "notempty", null)));
        f.Structure.QuestionOf(15).ParentQuestionId = 13;
        foreach (var q in f.Structure.Questions) q.Question = StoredQuestionText + " (" + q.Id + ")";
    }

    public static TheoryData<string, string, string> RefusalsThatNameQuestions() => new()
    {
        { "update_assessment_question", "{\"question_id\":14,\"answer_type\":\"text\"}", "#17" },
        { "arrange_assessment_questions", "{\"pages\":[{\"page_number\":1,\"question_ids\":[10]}]}", "#11" },
        { "delete_assessment_question", "{\"question_id\":10,\"expected_answer_count\":0}", "#11" },
        { "delete_assessment_question", "{\"question_id\":13,\"expected_answer_count\":0}", "#15" },
        { "delete_assessment_option", "{\"question_id\":10,\"option_id\":100,\"expected_answer_count\":0}", "#11" }
    };

    [Theory]
    [MemberData(nameof(RefusalsThatNameQuestions))]
    public async Task TestARefusalNamesQuestionsByIdNeverByTheirStoredText(string tool, string change, string named)
    {
        // Errors skip the untrusted-data envelope and the vault-reference redaction that reads get, so the stored text of a
        // question (which may hold a vault reference) must not be in them.
        var (rig, f, prompter) = StructureRig();
        PoisonQuestionTexts(f);
        var arguments = new JsonObject { ["assessment_id"] = 1, ["version"] = f.Structure.Version(1) };
        foreach (var (name, value) in JsonNode.Parse(change)!.AsObject()) arguments[name] = value?.DeepClone();

        var answer = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains(named, (string?)answer.Structured["message"]);
        Assert.DoesNotContain("Stored scope text", answer.Body);
        Assert.DoesNotContain("vault:v1", answer.Body);
        AssertNoStructureWrite(f, prompter);
    }

    // ---- add_assessment_options and update_assessment_option (T553) ------------------------------------------------

    [Fact]
    public async Task TestAddAssessmentOptionsPlacesThemAfterTheExistingOptions()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("add_assessment_options");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created", (string?)answer.Data!["outcome"]);
        var sent = Assert.Single(f.Structure.SentOptions);
        Assert.Equal(("Parcial", 4f, 2, 10), (sent.Answer, sent.RiskScore, sent.Order, sent.QuestionId));
        Assert.True(Assert.Single(prompter.WritePrompts).NewItem);
        Assert.Equal(f.Structure.Version(1), (string?)answer.Data["version"]);
    }

    [Theory]
    [InlineData(11, "Parcial", AgentToolErrors.RefusedByRule)] // a text question has no options (S71 D12)
    [InlineData(10, " sim ", AgentToolErrors.RefusedByRule)]   // the question already has it, case aside
    [InlineData(10, "Two\nlines", AgentToolErrors.Invalid)]
    public async Task TestAddAssessmentOptionsRefusesBeforeTheUserIsAsked(int questionId, string text, string status)
    {
        var (rig, f, prompter) = StructureRig();
        var arguments = With(f.ArgumentsFor("add_assessment_options"), "question_id", questionId);
        arguments["options"] = new JsonArray(new JsonObject { ["text"] = text });

        var answer = await rig.CallAsync("add_assessment_options", arguments);

        Assert.Equal(status, answer.Status);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestAddAssessmentOptionsThatLandInPartAreReportedFromTheReadBack()
    {
        var (rig, f, _) = StructureRig();
        f.Structure.OptionsStopAfterFirst = true;
        var arguments = f.ArgumentsFor("add_assessment_options");
        ((JsonArray)arguments["options"]!).Add(new JsonObject { ["text"] = "Não se aplica" });

        var answer = await rig.CallAsync("add_assessment_options", arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("created_partially", (string?)answer.Data!["outcome"]);
        Assert.All(answer.Data["changed_fields"]!.AsArray().Select(n => (string)n!),
            field => Assert.False(field.StartsWith("question_10.new_option_2.", StringComparison.Ordinal), field));
    }

    [Fact]
    public async Task TestAddAssessmentOptionsWhoseWriteFailsWithoutAReadBackSaysTheOutcomeIsUnknown()
    {
        // The server saves options one by one and the read-back is gone: some may have landed, so never a plain failure.
        var (rig, f, _) = StructureRig();
        f.Structure.FailBefore.Add("POST options 10");
        f.Structure.ReadBackFails = true;

        var answer = await rig.CallAsync("add_assessment_options");

        Assert.True(answer.IsError);
        Assert.Equal(AgentToolErrors.ServerError, answer.Status);
        Assert.Contains("may have been added", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("server text", answer.Body);
    }

    [Fact]
    public async Task TestUpdateAssessmentOptionWritesTheWholeStoredRowWithOnlyTheNamedFields()
    {
        // D12: the builder's save resets order, risk submission, scoring id and risk owner; the tool keeps them as stored.
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("update_assessment_option", With(f.ArgumentsFor("update_assessment_option"), "risk_score", 3));

        Assert.False(answer.IsError, answer.Body);
        var row = Assert.Single(f.Structure.SentOptions);
        Assert.Equal((101, "Não realizado", 3f, "No pentest done"), (row.Id, row.Answer, row.RiskScore,
            System.Text.Encoding.UTF8.GetString(row.RiskSubject)));
        Assert.Equal((1, true, 7, (int?)4), (row.Order, row.SubmitRisk, row.AssessmentScoringId, row.RiskOwner));
        var prompt = Assert.Single(prompter.WritePrompts);
        // Chosen in a submitted run: the text change asks for the box; the score change states what submitted runs keep.
        Assert.Equal(new[] { AgentAssessmentStructureTools.AckOptionTextKey }, prompt.Acknowledgements);
        Assert.Contains(prompt.Changes, c => c.Field == "impact.submitted_scores");
    }

    [Fact]
    public async Task TestRenamingAnOptionARuleTestsShowsTheRuleAndNeverRewritesIt()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("update_assessment_option", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 10, ["option_id"] = 100, ["version"] = f.Structure.Version(1), ["text"] = "Yes"
        });

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        var rule = Assert.Single(prompt.Changes, c => c.Field == "rule_of_question_11");
        Assert.Contains("still tests “Sim”", rule.After);
        Assert.Equal(new[] { AgentAssessmentStructureTools.AckOptionTextKey }, prompt.Acknowledgements);
        Assert.Equal(AgentStructureFake.Rule(10, "equals", "Sim"), f.Structure.QuestionOf(11).ConditionJson);
        Assert.Equal(new[] { "PUT options 10" }, f.Structure.Writes);
    }

    // ---- delete_assessment_question and delete_assessment_option (T553) --------------------------------------------

    [Fact]
    public async Task TestDeleteAssessmentQuestionWithAnswersNeedsTheCountAndBothAcknowledgements()
    {
        var (rig, f, prompter) = StructureRig();

        var missing = await rig.CallAsync("delete_assessment_question",
            With(f.ArgumentsFor("delete_assessment_question"), "expected_answer_count", null));
        Assert.Equal(AgentToolErrors.Invalid, missing.Status);
        AssertNoStructureWrite(f, prompter);

        var answer = await rig.CallAsync("delete_assessment_question");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentAssessmentStructureTools.AckPermanentKey, AgentAssessmentStructureTools.AckAnswersDeletedKey },
            prompt.Acknowledgements);
        Assert.Equal(AgentAssessmentStructureTools.DeleteQuestionSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(("2", "1", "1"), (prompt.Changes.Single(c => c.Field == "impact.answers_deleted").Before,
            prompt.Changes.Single(c => c.Field == "impact.evidence_files_deleted").Before,
            prompt.Changes.Single(c => c.Field == "impact.risk_links_deleted").Before));
        Assert.DoesNotContain(f.Structure.Questions, q => q.Id == 12);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolDeleted && e.Detail.Contains("delete_assessment_question"));
    }

    [Fact]
    public async Task TestDeletingAQuestionWithoutAnswersAsksOnlyThatItIsPermanent()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("delete_assessment_question", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 13, ["version"] = f.Structure.Version(1), ["expected_answer_count"] = 0
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { AgentAssessmentStructureTools.AckPermanentKey }, Assert.Single(prompter.WritePrompts).Acknowledgements);
    }

    [Fact]
    public async Task TestDeleteAssessmentQuestionRefusesAnExpectedAnswerCountThatDiffers()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("delete_assessment_question",
            With(f.ArgumentsFor("delete_assessment_question"), "expected_answer_count", 1));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNoStructureWrite(f, prompter);
        Assert.Contains(f.Structure.Questions, q => q.Id == 12);
    }

    [Theory]
    [InlineData(10, "shown or hidden by this one")] // question 11's rule names it
    [InlineData(13, "nested under this one")]       // question 15 is nested under it
    public async Task TestDeleteAssessmentQuestionRefusesWhileARuleNamesItOrAQuestionIsNestedUnderIt(int questionId, string reason)
    {
        var (rig, f, prompter) = StructureRig();
        f.Structure.Questions.Add(AgentStructureFake.Question(15, 1, 2, 2, "Nested", AssessmentAnswerType.Text));
        f.Structure.QuestionOf(15).ParentQuestionId = 13;

        var answer = await rig.CallAsync("delete_assessment_question", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = questionId, ["version"] = f.Structure.Version(1), ["expected_answer_count"] = 0
        });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains(reason, (string?)answer.Structured["message"]);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestDeleteAssessmentQuestionNeverDeletesAnswersGivenWhileTheDialogWasOpen()
    {
        // An assessor answers question 12 while the dialog is open: the count grew, so nothing is deleted.
        var (rig, f, prompter) = StructureRig((_, fixtures) =>
        {
            fixtures.Structure.QuestionUsage[12].Answers = 3;
            return true;
        });

        var answer = await rig.CallAsync("delete_assessment_question");

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Empty(f.Structure.Writes);
        Assert.Contains(f.Structure.Questions, q => q.Id == 12);
    }

    [Fact]
    public async Task TestAnAnswerRemovedWhileTheDialogWasOpenDoesNotStopTheDeletion()
    {
        // D10: a count that fell removes less than the user was shown, so the deletion goes on.
        var (rig, f, _) = StructureRig((_, fixtures) =>
        {
            fixtures.Structure.QuestionUsage[12].Answers = 1;
            return true;
        });

        var answer = await rig.CallAsync("delete_assessment_question");

        Assert.False(answer.IsError, answer.Body);
        Assert.DoesNotContain(f.Structure.Questions, q => q.Id == 12);
    }

    [Theory]
    [InlineData("landed_then_timed_out", "ok")]
    [InlineData("answered_but_still_there", AgentToolErrors.ServerError)]
    [InlineData("stopped_after_the_options", McpDispatcher.WrittenPartially)]
    public async Task TestDeleteAssessmentQuestionTrustsTheReadBackNotTheStatus(string server, string status)
    {
        var (rig, f, _) = StructureRig();
        f.Structure.QuestionOf(12).AssessmentAnswers.Add(new AssessmentAnswer
        {
            Id = 120, QuestionId = 12, AssessmentId = 1, Answer = "Few", RiskSubject = Array.Empty<byte>()
        });
        switch (server)
        {
            case "landed_then_timed_out": f.Structure.FailAfter.Add("DELETE question 12"); break;
            case "answered_but_still_there": f.Structure.Ignored.Add("DELETE question 12"); break;
            default: f.Structure.DeleteStopsAfterOptions = true; break;
        }

        var answer = await rig.CallAsync("delete_assessment_question", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 12, ["version"] = f.Structure.Version(1), ["expected_answer_count"] = 2
        });

        Assert.Equal(status, answer.Status);
        Assert.Equal(server == "landed_then_timed_out", f.Structure.Questions.All(q => q.Id != 12));
        if (status == McpDispatcher.WrittenPartially)
        {
            var notWritten = answer.Structured["not_written"]!.AsArray().Select(n => (string)n!).ToList();
            Assert.Contains("question_12.text", notWritten);
            Assert.DoesNotContain("option_120.text", notWritten); // the option is gone, and the answer says so
            Assert.Contains("option_120.text", answer.Structured["changed_fields"]!.AsArray().Select(n => (string)n!));
        }
        Assert.DoesNotContain("server text", answer.Body);
    }

    [Fact]
    public async Task TestDeleteAssessmentOptionChosenInRunsNeedsBothAcknowledgements()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("delete_assessment_option");

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { AgentAssessmentStructureTools.AckPermanentKey, AgentAssessmentStructureTools.AckAnswersUnlinkedKey },
            prompt.Acknowledgements);
        Assert.Equal(AgentAssessmentStructureTools.DeleteOptionSideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal("1", prompt.Changes.Single(c => c.Field == "impact.answers_that_chose_it").Before);
        Assert.DoesNotContain(f.Structure.QuestionOf(10).AssessmentAnswers, o => o.Id == 101);

        var (rig2, g, prompter2) = StructureRig();
        var differs = await rig2.CallAsync("delete_assessment_option", With(g.ArgumentsFor("delete_assessment_option"), "expected_answer_count", 0));
        Assert.Equal(AgentToolErrors.Stale, differs.Status);
        AssertNoStructureWrite(g, prompter2);
    }

    [Fact]
    public async Task TestDeleteAssessmentOptionRefusesWhileARuleTestsItsText()
    {
        var (rig, f, prompter) = StructureRig();

        var answer = await rig.CallAsync("delete_assessment_option", new JsonObject
        {
            ["assessment_id"] = 1, ["question_id"] = 10, ["option_id"] = 100, ["version"] = f.Structure.Version(1),
            ["expected_answer_count"] = 0
        });

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Contains("#11", (string?)answer.Structured["message"]);
        AssertNoStructureWrite(f, prompter);
    }

    [Fact]
    public async Task TestDeleteAssessmentOptionNeverUnlinksAnswersGivenWhileTheDialogWasOpen()
    {
        var (rig, f, prompter) = StructureRig((_, fixtures) =>
        {
            fixtures.Structure.OptionUsage[101].SubmittedRuns = 2;
            return true;
        });

        var answer = await rig.CallAsync("delete_assessment_option");

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        Assert.Empty(f.Structure.Writes);
    }

    [Theory]
    [InlineData(true, "ok")]
    [InlineData(false, AgentToolErrors.ServerError)]
    public async Task TestDeleteAssessmentOptionTrustsTheReadBackNotTheStatus(bool landed, string status)
    {
        var (rig, f, _) = StructureRig();
        if (landed) f.Structure.FailAfter.Add("DELETE option 101");
        else f.Structure.Ignored.Add("DELETE option 101");

        var answer = await rig.CallAsync("delete_assessment_option");

        Assert.Equal(status, answer.Status);
        Assert.Equal(landed, f.Structure.QuestionOf(10).AssessmentAnswers.All(o => o.Id != 101));
    }

    // ---- T554: the dialog strings ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryAssessmentStructureDialogKeyResolvesIn(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        Assert.Equal(9, AgentAssessmentStructureTools.DialogKeys.Count);
        foreach (var key in AgentAssessmentStructureTools.DialogKeys)
            Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{file} does not declare {key}");
    }
}
