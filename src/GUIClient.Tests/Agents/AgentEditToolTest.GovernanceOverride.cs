using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUIClient.Agents;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T496 (S66): the AI agent can never ask for the governance override. close_risk never sets the opt-in, whatever the
/// agent sends; no tool schema the MCP server lists offers it; and no agent source references it. The server's own refusal
/// of an override arriving with the agent-context header is <c>API.Tests/APITests/RisksControllerGovernanceOverrideTest</c>.
/// </summary>
public partial class AgentEditToolTest
{
    private static readonly string[] OverrideArguments =
        ["bypass_governance", "bypassGovernance", "BypassGovernance", "bypass_justification", "bypassJustification",
         "BypassJustification", "governance_override", "justification"];

    /// <summary>
    /// An agent that sends any spelling of the opt-in is refused before the user is asked and nothing is written (the
    /// dispatcher refuses an argument the tool does not declare); the close it may make carries no opt-in.
    /// </summary>
    [Fact]
    public async Task TestCloseRiskNeverSendsTheGovernanceOverrideWhateverTheAgentAsks()
    {
        foreach (var name in OverrideArguments)
        {
            var (rig, f, prompter) = Approved();
            var value = name.Contains("ustification") ? (JsonNode)"The board decided to close it anyway." : (JsonNode)true;

            var refused = await rig.CallAsync("close_risk", With(f.ArgumentsFor("close_risk"), name, value));

            Assert.True(refused.IsError, name);
            Assert.Equal(AgentToolErrors.Invalid, refused.Status);
            Assert.Empty(prompter.WritePrompts);
            AssertNothingWritten(f);
        }

        var (plainRig, plain, _) = Approved();
        var answer = await plainRig.CallAsync("close_risk", plain.ArgumentsFor("close_risk"));

        Assert.False(answer.IsError, answer.Body);
        var closure = Assert.Single(plain.Closures);
        Assert.False(closure.BypassGovernance);
        Assert.Null(closure.BypassJustification);
    }

    /// <summary>
    /// The schemas tools/list publishes: no property, at any depth, names a bypass, an override or governance. (A finding
    /// tool's own <c>justification</c> is its lifecycle note, so that word alone is not the test.)
    /// </summary>
    [Fact]
    public void TestNoToolSchemaOffersAGovernanceOverride()
    {
        var offending = new List<string>();
        foreach (var tool in AgentAllTools.Catalog())
            foreach (var name in PropertyNames(tool.InputSchema()))
                if (name.Contains("bypass", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("override", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("governance", StringComparison.OrdinalIgnoreCase))
                    offending.Add($"{tool.Name}.{name}");

        Assert.Empty(offending);
        Assert.Contains(AgentAllTools.Catalog(), t => t.Name == "close_risk"); // not vacuous
    }

    /// <summary>No agent or MCP bridge source names the opt-in, so no future tool can set it without failing here.</summary>
    [Fact]
    public void TestNoAgentSourceReferencesTheGovernanceOverride()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var sources = new[] { Path.Combine(root, "GUIClient", "Agents"), Path.Combine(root, "McpBridge") }
            .Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) &&
                        !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .ToList();

        var readers = sources.Where(f =>
        {
            var text = File.ReadAllText(f);
            return text.Contains("BypassGovernance", StringComparison.Ordinal) ||
                   text.Contains("BypassJustification", StringComparison.Ordinal) ||
                   text.Contains("GovernanceOverride", StringComparison.Ordinal) ||
                   text.Contains("risk_administrator", StringComparison.Ordinal);
        }).Select(Path.GetFileName).ToList();

        Assert.NotEmpty(sources);
        Assert.Empty(readers);
    }

    private static IEnumerable<string> PropertyNames(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["properties"] is JsonObject properties)
                    foreach (var (name, _) in properties)
                        yield return name;
                foreach (var (_, child) in obj)
                    foreach (var name in PropertyNames(child))
                        yield return name;
                break;
            case JsonArray array:
                foreach (var child in array)
                    foreach (var name in PropertyNames(child))
                        yield return name;
                break;
        }
    }
}
