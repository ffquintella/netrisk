using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.ReadTools;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T565, S74 O4): the opt-in <c>NETRISK_AGENT_INTAKE_FOLDER_ONLY</c> narrows both file tools to bare names inside the
/// intake folder (<c>SafePathTool.FileWithin</c>); set without a folder, both are off. Before T565 there was no such switch.
/// </summary>
public partial class AgentLocalPathTest
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData(" off ", false)]
    [InlineData("no", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("sim", true)] // anything but an explicit "off" value sets it: a typo never leaves paths open
    public void TestTheFolderOnlySwitchIsReadAsTheUserSetIt(string? folderOnly, bool on)
    {
        using var intake = AgentTestIntake.Fresh();

        var folder = AgentIntakeFolder.FromValues(null, intake.Path, folderOnly);

        Assert.True(folder.IsConfigured);
        Assert.Equal(on, folder.FolderOnly);
        // Set without a folder, the tools are off and say why; the off switch still wins over everything.
        var noFolder = AgentIntakeFolder.FromValues(null, null, folderOnly);
        Assert.Equal(!on, noFolder.IsConfigured);
        if (on) Assert.Contains(AgentIntakeFolder.FolderOnlyVariable, noFolder.Problem);
        Assert.False(AgentIntakeFolder.FromValues("1", intake.Path, folderOnly).IsConfigured);
    }

    [Fact]
    public async Task TestTheFolderOnlySwitchRestrictsBothFileToolsToBareNamesInTheIntakeFolder()
    {
        using var intake = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var elsewhere = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var folderOnly = AgentIntakeFolder.FromValues(null, intake.Path, "1");
        var f = new AgentEditFixtures { Intake = folderOnly };
        var prompter = new ScriptedPrompter { OnWrite = (_, _) => Task.FromResult(true) };
        var rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);
        JsonObject Document(string file) => new()
        {
            ["entity_id"] = 5, ["version"] = AgentVersions.Entity(f.EntityOf(5)), ["file"] = file
        };
        JsonObject Evidence(string file) => new() { ["assessment_id"] = 1, ["run_id"] = 1, ["question_id"] = 1, ["file"] = file };

        // A path — inside the intake folder or anywhere else — is the uniform refusal for both tools.
        foreach (var path in new[] { Path.Combine(intake.Path, "minutes.pdf"), Path.Combine(elsewhere.Path, "minutes.pdf") })
        {
            Assert.Equal(AgentIntakeFolder.CannotAttachStatus, (await rig.CallAsync("attach_entity_document", Document(path))).Status);
            Assert.Equal(AgentIntakeFolder.CannotAttachStatus, (await rig.CallAsync("attach_assessment_evidence", Evidence(path))).Status);
        }
        Assert.Empty(prompter.WritePrompts);

        // A bare name in the folder is read by both.
        Assert.False((await rig.CallAsync("attach_entity_document", Document("minutes.pdf"))).IsError);
        Assert.False((await rig.CallAsync("attach_assessment_evidence", Evidence("minutes.pdf"))).IsError);
        Assert.Equal(2, prompter.WritePrompts.Count);
        Assert.Equal(new[] { "attach_entity_document", "attach_assessment_evidence" }, prompter.WritePrompts.Select(p => p.ToolName));

        // Folder-only with no folder: both tools answer not_configured, naming the switch.
        var off = new AgentEditFixtures { Intake = AgentIntakeFolder.FromValues(null, null, "1") };
        var offRig = AgentReadRig.OverAllFixtures(edits: off, prompter: prompter);
        var document = await offRig.CallAsync("attach_entity_document");
        var evidence = await offRig.CallAsync("attach_assessment_evidence");
        Assert.Equal(AgentIntakeFolder.NotConfiguredStatus, document.Status);
        Assert.Equal(AgentIntakeFolder.NotConfiguredStatus, evidence.Status);
        Assert.Contains(AgentIntakeFolder.FolderOnlyVariable, (string?)evidence.Structured["message"]);
    }
}
