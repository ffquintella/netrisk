using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUIClient.Agents;
using Model.Exceptions;
using Model.ExploitationSignals;
using NSubstitute;
using NSubstitute.Extensions;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M72 (T464): add_risk_techniques and unlink_risk_techniques. Ids only, checked against the loaded catalogue before the
/// user is asked; the risk's techniques_version checked at prepare and at the write; one field per technique, so a write
/// that lands in part names what did not; every refusal writes nothing and shows no dialog.
/// </summary>
public partial class AgentEditToolTest
{
    private static JsonObject Techniques(AgentEditFixtures f, string tool, params string[] ids) => new()
    {
        ["risk_id"] = 1, ["techniques_version"] = f.TechniquesVersion(),
        ["technique_ids"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray())
    };

    private static List<string> Strings(JsonNode? array) => array!.AsArray().Select(n => (string)n!).ToList();

    [Fact]
    public async Task TestAddTechniquesWithoutALoadedCatalogueWritesNothing()
    {
        // Without a catalogue the server stores any well-formed id with whatever name it is sent: an agent never adds then.
        var (rig, f, prompter) = Approved();
        f.CatalogueLoaded = false;

        var answer = await rig.CallAsync("add_risk_techniques", f.ArgumentsFor("add_risk_techniques"));

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(AgentToolErrors.CatalogueUnavailable, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        await f.Signals.DidNotReceive().GetAttackTechniqueAsync(Arg.Any<string>());
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAddTechniquesLinksByIdOnlyAndShowsEachByTheCataloguesName()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("add_risk_techniques", Techniques(f, "add", "T1059.001", "t1110"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "POST T1059.001", "POST T1110" }, f.TechniqueWrites);
        // The agent never sends a name: with a catalogue loaded the server stores the catalogue's.
        await f.Signals.Received(2).AddRiskTechniqueAsync(1, Arg.Is<AttackTechniqueRequest>(r => r.TechniqueName == null));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(new (string, string?, string?)[]
        {
            ("added T1059.001", null, "T1059.001 PowerShell (catalogue v17.1)"),
            ("added T1110", null, "T1110 Brute Force (catalogue v17.1)")
        }, prompt.Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Equal(new[] { "added T1059.001", "added T1110" }, Strings(answer.Data!["changed_fields"]));
        Assert.Equal(f.TechniquesVersion(), (string?)answer.Data["version"]); // the new techniques_version
        Assert.Empty(prompt.Acknowledgements ?? Array.Empty<string>());
    }

    [Fact]
    public async Task TestUnlinkTechniquesDeletesEachAssociationAndShowsWhatGoes()
    {
        var (rig, f, prompter) = Approved();

        var answer = await rig.CallAsync("unlink_risk_techniques", Techniques(f, "unlink", "T1566", "T1078"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(new[] { "DELETE 1", "DELETE 2" }, f.TechniqueWrites); // by association id, as the server routes it
        Assert.Equal(new (string, string?, string?)[]
        {
            ("removed T1566", "T1566 Phishing (catalogue v17.1)", null),
            ("removed T1078", "T1078 Valid Accounts (catalogue v17.1)", null)
        }, Assert.Single(prompter.WritePrompts).Changes.Select(c => (c.Field, c.Before, c.After)));
        Assert.Empty(f.RiskTechniques[1]);
        await f.Signals.DidNotReceive().AddRiskTechniqueAsync(Arg.Any<int>(), Arg.Any<AttackTechniqueRequest>());
    }

    [Fact]
    public async Task TestUnlinkWithoutACatalogueStillWorksAndShowsTheLinkedName()
    {
        // Removing a link checks nothing against the catalogue; the dialog then names the technique as the link holds it.
        var (rig, f, prompter) = Approved();
        f.CatalogueLoaded = false;

        var answer = await rig.CallAsync("unlink_risk_techniques", f.ArgumentsFor("unlink_risk_techniques"));

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("removed T1566", "T1566 Phishing"),
            (Assert.Single(Assert.Single(prompter.WritePrompts).Changes).Field, prompter.WritePrompts[0].Changes[0].Before));
        Assert.Equal(new[] { "DELETE 1" }, f.TechniqueWrites);
    }

    public static TheoryData<string, string, string> TechniqueRefusals() => new()
    {
        { "add_risk_techniques", "[\"T9999\"]", AgentToolErrors.UnknownTechnique },     // not in the loaded catalogue
        { "add_risk_techniques", "[\"T1086\"]", AgentToolErrors.RevokedTechnique },     // revoked (by T1059.001)
        { "add_risk_techniques", "[\"T1566\"]", AgentToolErrors.Invalid },              // already linked
        { "add_risk_techniques", "[\"T1059\",\"t1059\"]", AgentToolErrors.Invalid },    // the same id twice in the call
        { "add_risk_techniques", "[\"X1059\"]", AgentToolErrors.Invalid },              // malformed
        { "add_risk_techniques", "[\"T1059 OR 1=1\"]", AgentToolErrors.Invalid },       // malformed, with extra text
        { "add_risk_techniques", "[\"T1059\",\"T1110\",\"T1190\",\"T1003\",\"T1059.001\",\"T1078\"]", AgentToolErrors.Invalid }, // 6 ids
        { "add_risk_techniques", "[]", AgentToolErrors.Invalid },
        { "add_risk_techniques", "\"T1059\"", AgentToolErrors.Invalid },                // not an array
        { "add_risk_techniques", "[1059]", AgentToolErrors.Invalid },                   // not a string
        { "unlink_risk_techniques", "[\"T1059\"]", AgentToolErrors.Invalid },           // not linked to the risk
        { "unlink_risk_techniques", "[\"T1566\",\"T1566\"]", AgentToolErrors.Invalid },
        { "unlink_risk_techniques", "[\"T1566.1\"]", AgentToolErrors.Invalid },
        { "unlink_risk_techniques", "[\"T1566\",\"T1078\",\"T1059\",\"T1110\",\"T1190\",\"T1003\"]", AgentToolErrors.Invalid }
    };

    [Theory]
    [MemberData(nameof(TechniqueRefusals))]
    public async Task TestATechniqueToolRefusesWithoutADialogAndWritesNothing(string tool, string ids, string status)
    {
        var (rig, f, prompter) = Approved();
        var arguments = Techniques(f, tool);
        arguments["technique_ids"] = JsonNode.Parse(ids);

        var answer = await rig.CallAsync(tool, arguments);

        Assert.True(answer.IsError, answer.Body);
        Assert.Equal(status, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        if (status == AgentToolErrors.RevokedTechnique) Assert.Contains("T1059.001", (string?)answer.Structured["message"]);
        Assert.DoesNotContain("OR 1=1", answer.Body); // the agent's own text is never echoed back
    }

    [Theory]
    [InlineData("add_risk_techniques")]
    [InlineData("unlink_risk_techniques")]
    public async Task TestATechniqueToolRefusesAMissingRiskAndTheRisksOwnVersion(string tool)
    {
        var (rig, f, prompter) = Approved();

        var missing = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), "risk_id", 99));
        // The risk's 'version' is not an argument of these tools (it does not cover techniques, D3): sending it is refused.
        var withRiskVersion = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), "version", f.RiskVersion(f.Risk)));
        var noTechniquesVersion = f.ArgumentsFor(tool);
        noTechniquesVersion.Remove("techniques_version");
        var unversioned = await rig.CallAsync(tool, noTechniquesVersion);
        var name = await rig.CallAsync(tool, With(f.ArgumentsFor(tool), "technique_name", "Anything the agent likes"));

        Assert.Equal(AgentToolErrors.NotFound, missing.Status);
        Assert.All(new[] { withRiskVersion, unversioned, name }, a => Assert.Equal(AgentToolErrors.Invalid, a.Status));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAddTechniquesRefusesPastTheAgentsCapOfThirtyPerRisk()
    {
        var (rig, f, prompter) = Approved();
        f.RiskTechniques[1].AddRange(Enumerable.Range(0, 27)
            .Select(i => new AttackTechniqueDto { Id = 100 + i, TechniqueId = "T" + (2000 + i), TechniqueName = "Held" }));

        var over = await rig.CallAsync("add_risk_techniques", Techniques(f, "add", "T1059", "T1110")); // 29 + 2 = 31
        Assert.Equal(AgentToolErrors.TooManyTechniques, over.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        var exactly = await rig.CallAsync("add_risk_techniques", Techniques(f, "add", "T1059")); // 29 + 1 = 30
        Assert.False(exactly.IsError, exactly.Body);
        Assert.Equal(30, f.RiskTechniques[1].Count);
    }

    public static TheoryData<string> TechniqueTools() => new() { "add_risk_techniques", "unlink_risk_techniques" };

    [Theory]
    [MemberData(nameof(TechniqueTools))]
    public async Task TestEachTechniqueToolRefusesAStaleTechniquesVersionAtPrepareAndAtWrite(string tool)
    {
        // At prepare: someone linked a technique after the agent read the list. No dialog, nothing written.
        var (rig, f, prompter) = Approved();
        var arguments = f.ArgumentsFor(tool);
        f.RiskTechniques[1].Add(new AttackTechniqueDto { Id = 50, TechniqueId = "T1190", TechniqueName = "Exploit" });

        var atPrepare = await rig.CallAsync(tool, arguments);

        Assert.Equal(AgentToolErrors.Stale, atPrepare.Status);
        Assert.Contains("get_risk_techniques", (string?)atPrepare.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);

        // At the write: someone unlinked one while the dialog was open. The dialog was shown; the list is read again first.
        var g = new AgentEditFixtures();
        var waiting = new ScriptedPrompter
        {
            OnWrite = (_, _) =>
            {
                g.RiskTechniques[1].RemoveAll(l => l.Id == 2);
                return Task.FromResult(true);
            }
        };
        var atWrite = await AgentReadRig.OverAllFixtures(edits: g, prompter: waiting).CallAsync(tool, g.ArgumentsFor(tool));

        Assert.Single(waiting.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, atWrite.Status);
        Assert.Contains("changed after your change was prepared", (string?)atWrite.Structured["message"]);
        AssertNothingWritten(g);
    }

    [Theory]
    [MemberData(nameof(TechniqueTools))]
    public async Task TestATechniqueToolIgnoresAnEditOfTheRisksOwnFields(string tool)
    {
        // D3: the risk's version does not cover techniques, so a concurrent edit of the risk's text stales no link.
        var (rig, f, _) = Approved();
        var arguments = f.ArgumentsFor(tool);
        f.Risk.Notes = "Changed by someone else";

        var answer = await rig.CallAsync(tool, arguments);

        Assert.False(answer.IsError, answer.Body);
        Assert.Single(f.TechniqueWrites);
    }

    [Theory]
    [MemberData(nameof(TechniqueTools))]
    public async Task TestEachTechniqueToolAlwaysAsksAndADenialWritesNothing(string tool)
    {
        var f = new AgentEditFixtures();
        var prompter = new ScriptedPrompter(); // denies
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var answer = await rig.CallAsync(tool);

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Equal(tool, Assert.Single(prompter.WritePrompts).ToolName);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnAddThatFailsMidwayIsWrittenPartiallyAndNamesWhatDidNotLand()
    {
        // One POST per technique and no transaction across them: the second fails after the first landed.
        var (rig, f, _) = Approved();
        f.FailingAdds.Add("T1110");

        var answer = await rig.CallAsync("add_risk_techniques", Techniques(f, "add", "T1059.001", "T1110", "T1190"));

        Assert.False(answer.IsError, answer.Body); // never "nothing was written"
        Assert.Equal(McpDispatcher.WrittenPartially, answer.Status);
        Assert.Equal(new[] { "added T1059.001" }, Strings(answer.Structured["changed_fields"]));
        Assert.Equal(new[] { "added T1110", "added T1190" }, Strings(answer.Structured["not_written"]));
        Assert.Equal(new[] { "POST T1059.001", "POST T1110" }, f.TechniqueWrites); // it stops at the failure
        Assert.Equal(f.TechniquesVersion(), (string?)answer.Structured["version"]);
    }

    [Fact]
    public async Task TestAnUnlinkThatFailsMidwayIsWrittenPartiallyAndOneThatFailsFirstWritesNothing()
    {
        var (rig, f, _) = Approved();
        f.FailingDeletes.Add(2);

        var partial = await rig.CallAsync("unlink_risk_techniques", Techniques(f, "unlink", "T1566", "T1078"));

        Assert.Equal(McpDispatcher.WrittenPartially, partial.Status);
        Assert.Equal(new[] { "removed T1566" }, Strings(partial.Structured["changed_fields"]));
        Assert.Equal(new[] { "removed T1078" }, Strings(partial.Structured["not_written"]));

        // The first call failing: nothing landed, so a clean error and nothing reported as written.
        var (again, g, _) = Approved();
        g.FailingDeletes.Add(1);
        var first = await again.CallAsync("unlink_risk_techniques", Techniques(g, "unlink", "T1566", "T1078"));

        Assert.True(first.IsError, first.Body);
        Assert.Equal(AgentToolErrors.ServerError, first.Status);
        Assert.Equal(new[] { "DELETE 1" }, g.TechniqueWrites);
        Assert.Equal(2, g.RiskTechniques[1].Count);
    }

    [Fact]
    public async Task TestACatalogueRefusalAtTheWriteIsAFixedRefusalNamingOnlyValidatedIds()
    {
        // The catalogue changed between the prepare and the POST: the server's typed refusal, never its own sentence.
        var (rig, f, _) = Approved();
        f.Signals.Configure().AddRiskTechniqueAsync(Arg.Any<int>(), Arg.Any<AttackTechniqueRequest>()).Returns<Task<AttackTechniqueDto>>(_ =>
            throw new AttackTechniqueRejectedException(AttackTechniqueRejectedException.RevokedTechnique, "T1059.001",
                "server text vault:v1:9:c2VjcmV0", "<script>"));

        var answer = await rig.CallAsync("add_risk_techniques", f.ArgumentsFor("add_risk_techniques"));

        Assert.Equal(AgentToolErrors.RevokedTechnique, answer.Status);
        Assert.Equal(2, answer.Structured.Count);
        Assert.DoesNotContain("server text", answer.Body);
        Assert.DoesNotContain("script", answer.Body); // a replacement that is not a technique id is not named
    }

    [Fact]
    public async Task TestATechniqueLinkIsShownButNeverMakesAnOpenFormsCopyOfTheRiskStale()
    {
        // A link is not the risk's record (MovesVersion false): the risk form's save still goes through, the change is named.
        var (rig, _, _) = Approved();
        var item = new AgentItemRef(AgentItemKinds.Risk, 1);
        var guard = new AgentSaveGuard(rig.Rig.Presence, item, rig.Rig.Time.GetUtcNow().AddSeconds(-1));

        var answer = await rig.CallAsync("add_risk_techniques");

        Assert.False(answer.IsError, answer.Body);
        Assert.Null(guard.Conflict());
        Assert.Equal(new[] { "added T1059.001" }, rig.Rig.Presence.Unacknowledged(item)!.Fields);
    }
}
