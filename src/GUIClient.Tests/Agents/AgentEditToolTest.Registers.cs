using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.DecisionCycle;
using Model.Exceptions;
using Model.Monitoring;
using Model.TailRisk;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M102 (T642–T646, T659, S80): what every write tool of the risk-level registers has in common — the version its M101 read
/// hands out is the one it takes, a declined dialog and a refusal write nothing, an answer that never came is told apart from
/// a refusal, and every dialog line exists in the three languages — then the correlations and the backtesting.
/// </summary>
public partial class AgentEditToolTest
{
    /// <summary>The fourteen tools M102 adds, the five of M103, the five of M104, the nine of M105 and the eight of M106.</summary>
    public static TheoryData<string> RegisterTools() => new()
    {
        "save_risk_correlation", "delete_risk_correlation", "create_kri", "update_kri", "retire_kri", "record_kri_reading",
        "void_kri_reading", "link_kri_risk", "unlink_kri_risk", "declare_reassessment_event", "add_reassessment_event_risks",
        "assess_incident_backtest", "archive_risk", "reopen_risk_archive", "create_committee", "update_committee", "retire_committee",
        "add_committee_member", "remove_committee_member", "create_third_party", "update_third_party", "delete_third_party",
        "link_third_party", "unlink_third_party", "save_data_catalogue_record", "create_legal_requirement", "update_legal_requirement",
        "delete_legal_requirement", "create_dpia", "update_dpia", "link_dpia", "unlink_dpia", "retire_dpia", "create_ai_model",
        "update_ai_model", "set_ai_model_data", "retire_ai_model", "record_ai_model_reading", "void_ai_model_reading", "link_ai_model_risk",
        "unlink_ai_model_risk"
    };

    /// <summary>
    /// The register tools that name something classified (T362). An impact report and a legal requirement belong to no entity
    /// (M101), so drafting or changing a report and deleting a requirement name nothing that can be withheld:
    /// <see cref="TestTheRegisterToolsWithNothingClassifiedNameNoItemThatIs"/> pins that.
    /// </summary>
    public static TheoryData<string> ClassifiedRegisterTools()
    {
        var data = new TheoryData<string>();
        foreach (var tool in RegisterTools().Select(row => row.Data).Except(UnclassifiedRegisterTools)) data.Add(tool);
        return data;
    }

    private static readonly string[] UnclassifiedRegisterTools = { "delete_legal_requirement", "create_dpia", "update_dpia" };

    /// <summary>The Risk Governance reads over the same rows the write tools change.</summary>
    private static AgentReadRig RegisterReads(AgentEditFixtures f, Model.Authentication.AuthenticatedUserInfo? user = null)
    {
        var services = new AgentReadServices(f.Risks, f.Mitigations, f.Findings, f.Incidents, f.Plans, f.Assessments,
            f.Evidence, f.Entities, f.Hosts, f.Users, f.Signals, f.RiskFlags) { Workspace = f.Register.Services() };
        return AgentReadRig.OverTools(AgentReadToolCatalog.Create(services, Array.Empty<IAgentTool>()), user);
    }

    private static async Task<JsonNode> ReadAsync(AgentEditFixtures f, string tool, JsonObject arguments)
    {
        var answer = await RegisterReads(f).CallAsync(tool, arguments);
        Assert.False(answer.IsError, answer.Body);
        return answer.Data!;
    }

    private static Task<JsonNode> KriNowAsync(AgentEditFixtures f, int id = 1) => ReadAsync(f, "get_kri", new JsonObject { ["kri_id"] = id });

    private static (string Field, string? Before, string? After)[] Rows(WritePrompt prompt) =>
        prompt.Changes.Select(c => (c.Field, c.Before, c.After)).ToArray();

    // ---- the version and the count the reads hand out ------------------------------------------------------------------

    [Fact]
    public async Task TestEveryRegisterWriteTakesTheVersionAndTheCountItsReadToolHandsOut()
    {
        var f = new AgentEditFixtures();
        var correlation = (await ReadAsync(f, "list_risk_correlations", new JsonObject()))["items"]![0]!;
        var kri = await KriNowAsync(f);
        var reassessment = (await ReadAsync(f, "list_reassessment_events", new JsonObject()))["items"]!.AsArray().Single(e => (int)e!["id"]! == 1)!;
        var archive = (await ReadAsync(f, "list_risk_archives", new JsonObject()))["items"]![0]!;
        var backtest = await ReadAsync(f, "get_incident_backtest", new JsonObject { ["incident_id"] = 1 });

        var committee = await ReadAsync(f, "get_committee", new JsonObject { ["committee_id"] = 1 });
        var supplier = await ReadAsync(f, "get_third_party", new JsonObject { ["third_party_id"] = 1 });
        var candidate = await ReadAsync(f, "get_third_party", new JsonObject { ["third_party_id"] = 2 });

        Assert.Equal((string?)correlation["version"], (string?)f.ArgumentsFor("save_risk_correlation")["version"]);
        Assert.Equal((string?)correlation["version"], (string?)f.ArgumentsFor("delete_risk_correlation")["version"]);
        Assert.Equal((int)correlation["total_dependants"]!, (int)f.ArgumentsFor("delete_risk_correlation")["expected_dependant_count"]!);
        foreach (var tool in new[] { "update_kri", "retire_kri", "record_kri_reading", "void_kri_reading" })
            Assert.Equal((string?)kri["version"], (string?)f.ArgumentsFor(tool)["version"]);
        Assert.Equal((int)kri["total_dependants"]!, (int)f.ArgumentsFor("retire_kri")["expected_dependant_count"]!);
        Assert.Equal((string?)reassessment["version"], (string?)f.ArgumentsFor("add_reassessment_event_risks")["version"]);
        Assert.Equal((string?)archive["version"], (string?)f.ArgumentsFor("reopen_risk_archive")["version"]);
        Assert.Equal((string?)backtest["version"], (string?)f.ArgumentsFor("assess_incident_backtest")["version"]);
        foreach (var tool in new[] { "update_committee", "retire_committee", "add_committee_member", "remove_committee_member" })
            Assert.Equal((string?)committee["version"], (string?)f.ArgumentsFor(tool)["version"]);
        Assert.Equal((int)committee["total_dependants"]!, (int)f.ArgumentsFor("retire_committee")["expected_dependant_count"]!);
        foreach (var tool in new[] { "update_third_party", "unlink_third_party" })
            Assert.Equal((string?)supplier["version"], (string?)f.ArgumentsFor(tool)["version"]);
        foreach (var tool in new[] { "delete_third_party", "link_third_party" })
            Assert.Equal((string?)candidate["version"], (string?)f.ArgumentsFor(tool)["version"]);
        Assert.Equal((int)candidate["total_dependants"]!, (int)f.ArgumentsFor("delete_third_party")["expected_dependant_count"]!);

        var record = await ReadAsync(f, "get_data_record", new JsonObject { ["entity_id"] = AgentRegisterFake.RecordEntityId });
        var requirements = (await ReadAsync(f, "list_legal_requirements", new JsonObject()))["items"]!.AsArray();
        var report = await ReadAsync(f, "get_dpia", new JsonObject { ["dpia_id"] = 1 });
        Assert.Equal((string?)record["version"], (string?)f.ArgumentsFor("save_data_catalogue_record")["version"]);
        Assert.Equal((string?)requirements.Single(r => (int)r!["id"]! == 1)!["version"], (string?)f.ArgumentsFor("update_legal_requirement")["version"]);
        var uncited = requirements.Single(r => (int)r!["id"]! == 2)!;
        Assert.Equal((string?)uncited["version"], (string?)f.ArgumentsFor("delete_legal_requirement")["version"]);
        Assert.Equal((int)uncited["total_dependants"]!, (int)f.ArgumentsFor("delete_legal_requirement")["expected_dependant_count"]!);
        foreach (var tool in new[] { "update_dpia", "link_dpia", "unlink_dpia", "retire_dpia" })
            Assert.Equal((string?)report["version"], (string?)f.ArgumentsFor(tool)["version"]);
        Assert.Equal((int)report["total_dependants"]!, (int)f.ArgumentsFor("retire_dpia")["expected_dependant_count"]!);

        var screening = await ReadAsync(f, "get_ai_model", new JsonObject { ["model_id"] = 1 });
        var triage = await ReadAsync(f, "get_ai_model", new JsonObject { ["model_id"] = 2 });
        foreach (var tool in new[] { "update_ai_model", "set_ai_model_data", "record_ai_model_reading", "void_ai_model_reading", "unlink_ai_model_risk" })
            Assert.Equal((string?)screening["version"], (string?)f.ArgumentsFor(tool)["version"]);
        foreach (var tool in new[] { "retire_ai_model", "link_ai_model_risk" })
            Assert.Equal((string?)triage["version"], (string?)f.ArgumentsFor(tool)["version"]);
        Assert.Equal((int)triage["total_dependants"]!, (int)f.ArgumentsFor("retire_ai_model")["expected_dependant_count"]!);
        Assert.Contains(screening["readings"]!["items"]!.AsArray(), r => (int)r!["id"]! == (int)f.ArgumentsFor("void_ai_model_reading")["reading_id"]!);
    }

    [Fact]
    public async Task TestTheReadsCountDependantsOnlyForAUserWhoMayDeleteOrRetire()
    {
        // total_dependants serves delete_risk_correlation (submit_risks), retire_kri and retire_committee (an administrator) and
        // delete_third_party (third_party_manage), delete_legal_requirement and retire_dpia (data_catalogue_manage), and
        // retire_ai_model (ai_governance_manage): no other user gets it.
        var f = new AgentEditFixtures();
        var reader = RegisterReads(f, AgentRig.DefaultUser("riskmanagement"));

        var correlations = await reader.CallAsync("list_risk_correlations");
        var kri = await reader.CallAsync("get_kri", new JsonObject { ["kri_id"] = 1 });
        var committee = await reader.CallAsync("get_committee", new JsonObject { ["committee_id"] = 1 });
        var submitter = await RegisterReads(f, AgentRig.DefaultUser("riskmanagement", "submit_risks")).CallAsync("list_risk_correlations");
        var party = new JsonObject { ["third_party_id"] = 1 };
        f.Register.PartyOf(1).Assessments.Add(new Model.ThirdParties.ThirdPartyAssessmentDto { Id = 31 });
        f.Register.PartyOf(1).Sboms.Add(new Model.ThirdParties.ThirdPartySbomDto { Id = 41 });
        var supplier = await reader.CallAsync("get_third_party", party);
        var managed = await RegisterReads(f, AgentRig.DefaultUser("third_party_manage")).CallAsync("get_third_party", party);

        Assert.Null(correlations.Data!["items"]![0]!["total_dependants"]);
        Assert.Null(kri.Data!["total_dependants"]);
        Assert.False(committee.IsError, committee.Body);
        Assert.Null(committee.Data!["total_dependants"]);
        Assert.Equal(2, (int)submitter.Data!["items"]![0]!["total_dependants"]!);
        Assert.False(supplier.IsError, supplier.Body);
        Assert.Null(supplier.Data!["total_dependants"]);
        Assert.Equal(3, (int)managed.Data!["total_dependants"]!); // its link, its assessment and its bill of materials

        var catalogue = RegisterReads(f, AgentRig.DefaultUser("data_catalogue_manage"));
        var dpia = new JsonObject { ["dpia_id"] = 1 };
        foreach (var other in new[] { reader, RegisterReads(f, AgentRig.DefaultUser("data_catalogue_manage",
                     Model.DecisionCycle.ThirdLineAssurance.PermissionKey)) })
        {
            var (requirements, report) = (await other.CallAsync("list_legal_requirements"), await other.CallAsync("get_dpia", dpia));
            Assert.False(requirements.IsError || report.IsError, requirements.Body + report.Body);
            Assert.All(requirements.Data!["items"]!.AsArray(), r => Assert.Null(r!["total_dependants"]));
            Assert.Null(report.Data!["total_dependants"]);
        }
        Assert.Equal(new[] { 3, 0 }, (await catalogue.CallAsync("list_legal_requirements")).Data!["items"]!.AsArray()
            .OrderBy(r => (int)r!["id"]!).Select(r => (int)r!["total_dependants"]!)); // a risk, a purpose and a retention rule; nothing
        Assert.Equal(1, (int)(await catalogue.CallAsync("get_dpia", dpia)).Data!["total_dependants"]!);

        // The risks linked to a model, one this user may not see counted too: retire_ai_model asks a box for them all.
        f.Register.ModelOf(1).HiddenRiskCount = 2;
        var model = new JsonObject { ["model_id"] = 1 };
        foreach (var other in new[] { reader, RegisterReads(f, AgentRig.DefaultUser("ai_governance_manage",
                     Model.DecisionCycle.ThirdLineAssurance.PermissionKey)) })
        {
            var read = await other.CallAsync("get_ai_model", model);
            Assert.False(read.IsError, read.Body);
            Assert.Null(read.Data!["total_dependants"]);
        }
        var maintainer = RegisterReads(f, AgentRig.DefaultUser("ai_governance_manage"));
        Assert.Equal(3, (int)(await maintainer.CallAsync("get_ai_model", model)).Data!["total_dependants"]!);
    }

    [Fact]
    public async Task TestTheVersionARegisterWriteAnswersIsTheOneTheNextWriteTakes()
    {
        var f = new AgentEditFixtures();
        var (rig, _, _) = Approved(f);
        async Task<string?> WroteAsync(string tool, JsonObject arguments)
        {
            var answer = await rig.CallAsync(tool, arguments);
            Assert.False(answer.IsError, tool + ": " + answer.Body);
            return (string?)answer.Data!["version"];
        }

        var saved = await WroteAsync("save_risk_correlation", f.ArgumentsFor("save_risk_correlation"));
        Assert.Equal(saved, (string?)f.ArgumentsFor("delete_risk_correlation")["version"]);
        var updated = await WroteAsync("update_kri", f.ArgumentsFor("update_kri"));
        Assert.Equal(updated, (string?)(await KriNowAsync(f))["version"]);
        var recorded = await WroteAsync("record_kri_reading", f.ArgumentsFor("record_kri_reading"));
        Assert.Equal(recorded, (string?)(await KriNowAsync(f))["version"]);
        var applied = await WroteAsync("add_reassessment_event_risks", f.ArgumentsFor("add_reassessment_event_risks"));
        Assert.Equal(applied, f.Register.EventVersion());
        var assessed = await WroteAsync("assess_incident_backtest", f.ArgumentsFor("assess_incident_backtest"));
        Assert.Equal(assessed, AgentVersions.IncidentBacktest(f.Register.Backtest));
        var archived = await WroteAsync("archive_risk", f.ArgumentsFor("archive_risk"));
        Assert.Equal(archived, f.RiskVersion(f.Risk));
        var reopened = await WroteAsync("reopen_risk_archive", f.ArgumentsFor("reopen_risk_archive"));
        Assert.Equal(reopened, f.RiskVersion(f.ClosedRisk));
        foreach (var tool in new[] { "update_committee", "add_committee_member", "remove_committee_member" })
            Assert.Equal(await WroteAsync(tool, f.ArgumentsFor(tool)), f.Register.CommitteeVersion());
        foreach (var (tool, party) in new[] { ("update_third_party", 1), ("unlink_third_party", 1), ("link_third_party", 2) })
            Assert.Equal(await WroteAsync(tool, f.ArgumentsFor(tool)), f.Register.ThirdPartyVersion(party));
        Assert.Equal(await WroteAsync("save_data_catalogue_record", f.ArgumentsFor("save_data_catalogue_record")), f.Register.RecordVersion());
        Assert.Equal(await WroteAsync("update_legal_requirement", f.ArgumentsFor("update_legal_requirement")), f.Register.RequirementVersion());
        foreach (var tool in new[] { "update_dpia", "link_dpia", "unlink_dpia" })
            Assert.Equal(await WroteAsync(tool, f.ArgumentsFor(tool)), f.Register.DpiaVersion());
        foreach (var (tool, model) in new[]
                 {
                     ("update_ai_model", 1), ("set_ai_model_data", 1), ("record_ai_model_reading", 1), ("void_ai_model_reading", 1),
                     ("unlink_ai_model_risk", 1), ("link_ai_model_risk", 2)
                 })
            Assert.Equal(await WroteAsync(tool, f.ArgumentsFor(tool)), f.Register.AiModelVersion(model));
    }

    // ---- nothing written ---------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(RegisterTools))]
    public async Task TestADeclinedRegisterWriteWritesNothing(string tool)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter(); // denies
        var answer = await AgentReadRig.OverAllFixtures(edits: f, prompter: prompter).CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        AssertNothingWritten(f);
    }

    [Theory]
    [MemberData(nameof(RegisterTools))]
    public async Task TestARegisterWriteTheServersRulesRefuseIsSaidWithoutTheServersOwnText(string tool)
    {
        // The rule may name what the policy withholds (a hidden risk, another incident's event): only a fixed sentence travels.
        foreach (var refusal in new Exception[]
                 {
                     new RuleBrokenException("server text about risk 77", "some_rule"),
                     new InvalidHttpRequestException("server text about risk 77", "/x", "PUT") { StatusCode = HttpStatusCode.Conflict }
                 })
        {
            var (rig, f, prompter) = Approved();
            f.Register.Refusal = refusal;

            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

            Assert.Single(prompter.WritePrompts);
            Assert.Single(f.WriteScopes);                      // the write was sent, once
            Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
            Assert.DoesNotContain("server text", answer.Body, StringComparison.Ordinal);
            // The status and the sentence; a deletion also names the item the agent asked about, by kind and id (T658).
            Assert.Equal(tool.StartsWith("delete_", StringComparison.Ordinal)
                    ? new[] { "item_id", "item_type", "message", "status" }
                    : new[] { "message", "status" },
                answer.Structured.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Empty(f.Register.Writes);
        }
    }

    [Theory]
    [MemberData(nameof(RegisterTools))]
    public async Task TestARegisterWriteWithNoAnswerIsNeverCalledNothingWritten(string tool)
    {
        // The call failed on the way out and nothing landed: the client cannot know, so it says so and asks for a read.
        var (rig, f, _) = Approved();
        f.Register.Refusal = new HttpRequestException("connection reset");

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
        Assert.Contains("Do not assume nothing changed", (string?)answer.Structured["message"]);
        Assert.Single(f.WriteScopes); // sent once, never again
    }

    [Theory]
    [MemberData(nameof(RegisterTools))]
    public async Task TestARegisterWriteThatLandedWithItsAnswerLostIsFoundOrSaidToBeUnconfirmed(string tool)
    {
        // The server saves a reading and only then evaluates the indicator, so a 500 may hide a write that landed (T644).
        foreach (var lost in new Exception[]
                 {
                     new HttpRequestException("timed out"),
                     new InvalidHttpRequestException("failed", "/x", "POST") { StatusCode = HttpStatusCode.InternalServerError }
                 })
        {
            var (rig, f, _) = Approved();
            f.Register.LostAnswer = lost;

            var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

            Assert.Single(f.Register.Writes);
            // A link answers nothing to compare: it is reported as unconfirmed, never as refused. A deletion answers nothing
            // either, but reads the item again and finds it gone (T658).
            if (tool is "link_kri_risk" or "unlink_kri_risk" or "update_kri" or "update_committee"
                or "remove_committee_member" or "update_third_party" or "unlink_third_party"
                or "save_data_catalogue_record" or "update_legal_requirement" or "update_dpia" or "unlink_dpia"
                or "update_ai_model" or "set_ai_model_data" or "unlink_ai_model_risk")
                Assert.Equal(AgentAssessmentRunTools.WriteUnconfirmed, answer.Status);
            else Assert.False(answer.IsError, answer.Body);
        }
    }

    [Theory]
    [MemberData(nameof(RegisterTools))]
    public async Task TestARegisterWriteCarriesTheAgentOnItsHeaderAndSendsItsRequestOnce(string tool)
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(tool, f.ArgumentsFor(tool));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(rig.Agent.Id, Assert.Single(f.WriteScopes).Agent); // T358
        Assert.Single(f.Register.Writes);
        Assert.NotNull(Assert.Single(prompter.WritePrompts).SideEffectsKey);
        // Ids to the agent, names in the dialog only (S80 D3).
        foreach (var name in new[] { "Ransomware on payroll", "Payroll fraud", "Old payroll risk", "Phishing click rate", "2026-7",
                     "Same payroll supplier", "Mail gateway report", "Breach notification rule", AgentRegisterFake.ReasonText,
                     "Payroll risk committee", "Supplier risk committee", "Constituted by the board", "Ana Lima", "Bruno Reis",
                     "Supplier A", "Supplier B", "Supplier C", "Supplier D", "Month-end close", AgentRegisterFake.TaxId,
                     "Payroll records", "Pay salaries", "Employees", "REQ-1", "REQ-9", "CON-7", "Keep the payroll", "Payroll hosting contract",
                     "Payroll impact report", "Mail impact report", "Document 12", "Payment screening model", "Ticket triage model",
                     "Invoice matching model", "Flags unusual payments", "Matches invoices", "Screens the monthly run", "Sorts the fraud reports",
                     "Labelled sample", "Held-out sample", "Report 7", "Report 9" })
            Assert.DoesNotContain(name, answer.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void TestWithoutTheWorkspaceClientsNoRegisterWriteIsComposed()
    {
        // Their reads are not composed either: a write whose version no read hands out would be a guess.
        var f = new AgentEditFixtures();
        var names = AgentEditToolCatalog.Create(f.Services() with { Workspace = null }).Select(t => t.Name).ToHashSet();

        Assert.DoesNotContain(names, RegisterTools().Select(row => row.Data).Contains);
        Assert.Contains("close_risk", names);
    }

    // ---- the dialog's words ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Localization.resx")]
    [InlineData("Localization.en-US.resx")]
    [InlineData("Localization.pt-BR.resx")]
    public void TestEveryRegisterDialogLineIsInTheResourceFile(string file)
    {
        // A key that resolves nowhere renders as its own name: a box the user ticks without being told what it means.
        var values = System.Xml.Linq.XDocument.Load(GUIClient.Tests.Resources.EntityConfigurationSchema.ResourcePath(file)).Root!
            .Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
        var keys = AgentRiskCorrelationTools.DialogKeys.Concat(AgentKriTools.DialogKeys).Concat(AgentReassessmentTools.DialogKeys)
            .Concat(AgentBacktestTools.DialogKeys).Concat(AgentRiskArchiveTools.DialogKeys).Concat(AgentCommitteeTools.DialogKeys)
            .Concat(AgentThirdPartyTools.DialogKeys).Concat(AgentDataCatalogueTools.DialogKeys).Concat(AgentLegalRequirementTools.DialogKeys)
            .Concat(AgentDpiaTools.DialogKeys).Concat(AgentAiModelTools.DialogKeys).ToList();

        Assert.Equal(75, keys.Count); // the 22 of M102, the 10 of M103, the 10 of M104, the 17 of M105 and the 16 of M106
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), key + " is missing in " + file));
    }

    // ---- save_risk_correlation (T642) ------------------------------------------------------------------------------------

    private const string SaveCorrelation = AgentRiskCorrelationTools.SaveToolName;
    private const string DeleteCorrelation = AgentRiskCorrelationTools.DeleteToolName;

    [Fact]
    public async Task TestSaveCorrelationChangesOnlyWhatIsSentAndShowsBothRisksByName()
    {
        var (rig, f, prompter) = Approved();
        var rationale = f.Register.Correlations[0].Rationale;

        var answer = await rig.CallAsync(SaveCorrelation, f.ArgumentsFor(SaveCorrelation)); // the pair named 2, 1

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { (AgentRiskCorrelationTools.CoefficientField, (string?)"0.4", (string?)"0.6") }, Rows(prompt));
        Assert.Contains("Ransomware on payroll", prompt.ItemLabel);
        Assert.Contains("Payroll fraud", prompt.ItemLabel);
        var sent = Assert.IsType<RiskCorrelationRequest>(f.Register.LastRequest);
        Assert.Equal((1, 2, 0.6m, rationale), (sent.RiskAId, sent.RiskBId, sent.Coefficient, sent.Rationale)); // the pair as stored
        Assert.Equal("updated", (string?)answer.Data!["outcome"]);
    }

    [Fact]
    public async Task TestSaveCorrelationDeclaresANewPairOnceBothItsFieldsAreGiven()
    {
        var (rig, f, prompter) = Approved();
        var pair = new JsonObject { ["risk_a_id"] = 3, ["risk_b_id"] = 1 };

        var none = await rig.CallAsync(SaveCorrelation, pair);
        var noRationale = await rig.CallAsync(SaveCorrelation, With(pair, "coefficient", 0.25));
        var versioned = await rig.CallAsync(SaveCorrelation, With(f.ArgumentsFor(SaveCorrelation), "risk_a_id", 3));
        Assert.Equal((AgentToolErrors.Invalid, AgentToolErrors.Invalid, AgentToolErrors.Stale), (none.Status, noRationale.Status, versioned.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var answer = await rig.CallAsync(SaveCorrelation, With(With(pair, "coefficient", 0.25), "rationale", "Same office"));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(new[] { "risk #1", "risk #3", "coefficient", "rationale" }, prompt.Changes.Select(c => c.Field));
        Assert.Equal(new[] { "SAVE correlation 1-3" }, f.Register.Writes);
        var created = f.Register.Correlations.Single(c => c.RiskBId == 3);
        Assert.Equal(("created", created.Id, AgentVersions.RiskCorrelation(created)),
            ((string?)answer.Data!["outcome"], (int)answer.Data!["item_id"]!, (string?)answer.Data!["version"]));
    }

    [Theory]
    [InlineData("risk_b_id", "2", AgentToolErrors.Invalid)]       // a risk with itself
    [InlineData("risk_b_id", "99", AgentToolErrors.NotFound)]     // a risk this user is not shown
    [InlineData("coefficient", "1.2", AgentToolErrors.Invalid)]
    [InlineData("coefficient", "-0.1", AgentToolErrors.Invalid)]
    [InlineData("coefficient", "0.1234", AgentToolErrors.Invalid)] // never rounded: the user approves what is stored
    [InlineData("coefficient", "\"0.5\"", AgentToolErrors.Invalid)]
    [InlineData("rationale", "\"See vault:v1:3:c2VjcmV0LWlk for it\"", AgentToolErrors.Invalid)]
    [InlineData("version", "\"rev-0000000000000000\"", AgentToolErrors.Stale)]
    [InlineData("version", "null", AgentToolErrors.Invalid)]      // the pair has a correlation: its version is required
    public async Task TestSaveCorrelationRefusesABadPairOrValue(string argument, string value, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(SaveCorrelation);
        if (value == "null") arguments.Remove(argument);
        else arguments[argument] = JsonNode.Parse(value);

        var answer = await rig.CallAsync(SaveCorrelation, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestSavingACorrelationAsItIsWritesNothingAndAsksNobody()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(SaveCorrelation, With(f.ArgumentsFor(SaveCorrelation), "coefficient", 0.4));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal("unchanged", (string?)answer.Data!["outcome"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestACorrelationDeclaredOnAPairWhileTheDialogWasOpenIsNotOverwritten()
    {
        var (rig, f, prompter) = Approved();
        prompter.OnWrite = (_, _) =>
        {
            f.Register.Correlations.Add(new RiskCorrelationDto { Id = 9, RiskAId = 1, RiskBId = 3, Coefficient = 0.9m, Rationale = "Declared meanwhile" });
            return Task.FromResult(true);
        };

        var answer = await rig.CallAsync(SaveCorrelation, new JsonObject
        {
            ["risk_a_id"] = 1, ["risk_b_id"] = 3, ["coefficient"] = 0.2, ["rationale"] = "Same office"
        });

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    // ---- delete_risk_correlation (T642) ----------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteCorrelationShowsTheValueAndBothRisksAndKeepsTheRisks()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync(DeleteCorrelation, f.ArgumentsFor(DeleteCorrelation));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { "coefficient", "rationale", "risk #1", "risk #2" }, prompt.Changes.Select(c => c.Field));
        Assert.All(prompt.Changes, c => Assert.Null(c.After));
        Assert.Equal(new[] { AgentRiskCorrelationTools.AckDeletePermanentKey }, prompt.Acknowledgements);
        Assert.Equal(new[] { "DELETE correlation 1" }, f.Register.Writes);
        Assert.Empty(f.Register.Correlations);
        Assert.Equal("deleted", (string?)answer.Data!["outcome"]);
        Assert.Empty(f.DeletedRisks); // the two risks stay
    }

    [Fact]
    public async Task TestDeleteCorrelationRefusesAWrongCountAStaleVersionAndOneThatIsGone()
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(DeleteCorrelation);

        var count = await rig.CallAsync(DeleteCorrelation, With(arguments, "expected_dependant_count", 1));
        var stale = await rig.CallAsync(DeleteCorrelation, With(arguments, "version", "rev-0000000000000000"));
        var gone = await rig.CallAsync(DeleteCorrelation, With(arguments, "correlation_id", 77));

        Assert.Equal((AgentToolErrors.Stale, AgentToolErrors.Stale, AgentToolErrors.NotFound), (count.Status, stale.Status, gone.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- assess_incident_backtest (T646) ---------------------------------------------------------------------------------

    private const string Assess = AgentBacktestTools.AssessToolName;

    [Fact]
    public async Task TestAssessBacktestMatchesTheRisksByNameInTheDialogAndLeavesTheIncidentAsItIs()
    {
        var (rig, f, prompter) = Approved();
        var incidentVersion = AgentVersions.Incident(f.Incident);

        var answer = await rig.CallAsync(Assess, f.ArgumentsFor(Assess));

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[] { ("backtest risk #2", (string?)null, (string?)"“Payroll fraud” (#2)"), ("backtest note", null, "Same fraud pattern") }, Rows(prompt));
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>()); // nothing was answered before: nothing is replaced
        var sent = Assert.IsType<BacktestAssessmentRequest>(f.Register.LastRequest);
        Assert.Equal((new[] { 2 }, false, "Same fraud pattern"), (sent.RiskIds!.ToArray(), sent.NoCorrespondingScenario, sent.Note), new RequestComparer());
        Assert.Equal(AgentBacktestTools.Assessed, (string?)answer.Data!["outcome"]);
        Assert.Equal(incidentVersion, AgentVersions.Incident(f.Incident));
    }

    private sealed class RequestComparer : IEqualityComparer<(int[], bool, string?)>
    {
        public bool Equals((int[], bool, string?) x, (int[], bool, string?) y) =>
            x.Item1.SequenceEqual(y.Item1) && x.Item2 == y.Item2 && x.Item3 == y.Item3;
        public int GetHashCode((int[], bool, string?) x) => x.Item1.Length;
    }

    [Fact]
    public async Task TestAssessBacktestAgainAsksForTheReplacementAndNamesWhatItDropsAndWhatStaysHidden()
    {
        var (rig, f, prompter) = Approved();
        var b = f.Register.Backtest;
        (b.Outcome, b.Note, b.AssessedAt, b.HiddenRiskCount) = (BacktestOutcome.ForeseenTreated, "First look", AgentRegisterFake.Day(20), 2);
        b.Risks = new() { new() { RiskId = 1 }, new() { RiskId = 2 } };

        // The note is left out: it stays. Risk 2 stays matched, risk 1 is dropped, and the two hidden matches are kept.
        var answer = await rig.CallAsync(Assess, new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.IncidentBacktest(b), ["risk_ids"] = new JsonArray(2)
        });

        Assert.False(answer.IsError, answer.Body);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new[]
        {
            ("backtest risk #1", (string?)"“Ransomware on payroll” (#1)", (string?)null), (AgentBacktestTools.HiddenField, "2", "2, kept")
        }, Rows(prompt));
        Assert.Equal(new[] { AgentBacktestTools.AckReplacesKey }, prompt.Acknowledgements);
        Assert.Equal("First look", Assert.IsType<BacktestAssessmentRequest>(f.Register.LastRequest).Note);
        Assert.DoesNotContain(AgentBacktestTools.HiddenField, answer.Body, StringComparison.Ordinal); // it is not a change
    }

    [Fact]
    public async Task TestAssessBacktestRecordsThatNoRiskDescribesItAndClearsTheNoteWhenAsked()
    {
        var (rig, f, prompter) = Approved();
        f.Register.Backtest.Note = "Draft";

        var answer = await rig.CallAsync(Assess, new JsonObject
        {
            ["incident_id"] = 1, ["version"] = AgentVersions.IncidentBacktest(f.Register.Backtest), ["no_corresponding_scenario"] = true,
            ["note"] = ""
        });

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { (AgentBacktestTools.NoScenarioField, (string?)null, (string?)"yes"), (AgentBacktestTools.NoteField, "Draft", null) },
            Rows(Assert.Single(prompter.WritePrompts)));
        var sent = Assert.IsType<BacktestAssessmentRequest>(f.Register.LastRequest);
        Assert.True(sent.NoCorrespondingScenario);
        Assert.Empty(sent.RiskIds!);
        Assert.Null(sent.Note);
    }

    [Theory]
    [InlineData("neither", AgentToolErrors.Invalid)]
    [InlineData("both", AgentToolErrors.Invalid)]
    [InlineData("unknown_risk", AgentToolErrors.NotFound)]
    [InlineData("unknown_incident", AgentToolErrors.NotFound)]
    [InlineData("stale", AgentToolErrors.Stale)]
    public async Task TestAssessBacktestRefusesAnAnswerThatIsNeitherOrBothAndAnItemItCannotSee(string what, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(Assess);
        switch (what)
        {
            case "neither": arguments.Remove("risk_ids"); break;
            case "both": arguments["no_corresponding_scenario"] = true; break;
            case "unknown_risk": arguments["risk_ids"] = new JsonArray(99); break;
            case "unknown_incident": arguments["incident_id"] = 99; break;
            default: arguments["version"] = "rev-0000000000000000"; break;
        }

        var answer = await rig.CallAsync(Assess, arguments);

        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    // ---- T362: the registers in a classified world -------------------------------------------------------------------------

    [Theory]
    [InlineData("declare_reassessment_event")]
    [InlineData("create_kri")]
    [InlineData("create_committee")]
    [InlineData("create_third_party")]
    [InlineData("create_ai_model")]
    [InlineData("create_legal_requirement")] // the counterparty of a contract, a supplier of the health records
    public async Task TestARegisterCreationNamingAWithheldRiskOrEntityIsRefusedBeforeTheUserIsAsked(string tool)
    {
        var world = new ClassifiedWorld();
        var prompter = Approving();

        var answer = await world.Rig(prompter).CallAsync(tool, world.EditArguments(tool, excluded: true));

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.DoesNotContain(ClassifiedWorld.Marker, answer.Body, StringComparison.Ordinal);
        Assert.Empty(prompter.WritePrompts);
        world.AssertNothingWritten();
        Assert.Empty(world.RegisterWrites);
    }

    [Theory]
    [MemberData(nameof(ClassifiedRegisterTools))]
    public async Task TestARegisterItemThatBecameWithheldWhileTheDialogWasOpenIsNotWritten(string tool)
    {
        // The classification is read afresh after the approval, never from the call's cache. create_kri, create_committee,
        // create_third_party and create_ai_model name an entity; the others name the portal's risk, indicator, incident, archive,
        // committee, supplier (a legal requirement by its counterparty) or AI model, or a data record of the portal, the one an
        // impact report covers included.
        var world = new ClassifiedWorld();
        var prompter = Approving();
        prompter.OnWrite = (_, _) =>
        {
            world.Entities.First(e => e.Id == 12).EntitiesProperties.Single(p => p.Type == "sensitive").Value = "True";
            return Task.FromResult(true);
        };

        var answer = await world.Rig(prompter).CallAsync(tool, world.EditArguments(tool, excluded: false));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(world.RegisterWrites);
    }

    [Fact]
    public void TestTheRegisterToolsWithNothingClassifiedNameNoItemThatIs()
    {
        // The three left out above, and why it is safe: an argument naming a risk, an entity or a third party would need a check.
        foreach (var name in UnclassifiedRegisterTools)
        {
            var arguments = new AgentEditFixtures().Catalog().Single(t => t.Name == name).InputSchema()["properties"]!.AsObject()
                .Select(p => p.Key).Where(k => k.EndsWith("_id", StringComparison.Ordinal) || k.EndsWith("_ids", StringComparison.Ordinal));
            Assert.Equal((name, name switch { "create_dpia" => "", "update_dpia" => "dpia_id", _ => "requirement_id" }),
                (name, string.Join(",", arguments)));
        }
    }

    [Fact]
    public async Task TestADroppedMatchTheUserMayNotSeeRefusesTheAssessment()
    {
        // The earlier answer names withheld risk 2; replacing it would write on that match (T362).
        var world = new ClassifiedWorld();
        var arguments = world.EditArguments(Assess, excluded: false);
        world.Register.Backtest.Risks = new() { new() { RiskId = 2 } };
        world.Register.Backtest.Outcome = BacktestOutcome.ForeseenTreated;
        arguments["version"] = AgentVersions.IncidentBacktest(world.Register.Backtest);

        var answer = await world.Rig(Approving()).CallAsync(Assess, arguments);

        Assert.Equal(AgentToolErrors.Withheld, answer.Status);
        Assert.Empty(world.RegisterWrites);
    }
}
