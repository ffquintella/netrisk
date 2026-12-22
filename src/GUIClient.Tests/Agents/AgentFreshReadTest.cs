using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using DAL.Entities;
using GUIClient.Agents;
using JetBrains.Annotations;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// S55 as amended on 2026-12-22: an agent's entity reads use the client cache unless a place is marked fresh. The marks are
/// a closed list with a reason each, and where they are used is pinned here, so a new fresh read is a decision someone
/// makes in this file, never a precaution added in passing.
/// </summary>
[TestSubject(typeof(AgentFreshRead))]
public class AgentFreshReadTest
{
    [Fact]
    public void TestTheMarksAreEditAndAfterApprovalEachWithAReason()
    {
        Assert.Equal(new[] { "Edit", "AfterApproval" }, AgentFreshRead.All.Select(m => m.Name));
        Assert.Same(AgentFreshRead.Edit, AgentFreshRead.All[0]);
        Assert.Same(AgentFreshRead.AfterApproval, AgentFreshRead.All[1]);
        Assert.All(AgentFreshRead.All, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(m.Reason));
            Assert.Equal(m.Name, m.ToString());
        });
    }

    [Fact]
    public async Task TestAnUnmarkedReadAsksTheCacheOnly()
    {
        var entities = Substitute.For<IEntitiesService>();
        var cached = new List<Entity> { new() { Id = 1 } };
        entities.GetAllAsync(Arg.Any<string?>(), Arg.Any<bool>()).Returns(cached);

        Assert.Same(cached, await AgentFreshRead.EntityMapAsync(entities, null));

        await entities.Received(1).GetAllAsync(null, true);
        await entities.DidNotReceive().GetAllFromServerAsync(Arg.Any<bool>());
    }

    public static TheoryData<string> Marks() => new() { "Edit", "AfterApproval" };

    [Theory]
    [MemberData(nameof(Marks))]
    public async Task TestAMarkedReadAsksTheServerOnly(string mark)
    {
        var entities = Substitute.For<IEntitiesService>();
        var served = new List<Entity> { new() { Id = 1 } };
        entities.GetAllFromServerAsync(Arg.Any<bool>()).Returns(served);

        Assert.Same(served, await AgentFreshRead.EntityMapAsync(entities, AgentFreshRead.All.Single(m => m.Name == mark)));

        await entities.Received(1).GetAllFromServerAsync(true);
        await entities.DidNotReceive().GetAllAsync(Arg.Any<string?>(), Arg.Any<bool>());
    }

    /// <summary>Where each mark is set, by file under src/GUIClient/Agents (doc comments excluded). Edit with care.</summary>
    private static readonly string[] MarkedPlaces =
    {
        "Core/AgentTools.cs: AfterApproval",          // AgentToolCall.ClassificationAfterApproval: every post-approval scope
        "Core/McpDispatcher.cs: Edit",                // every edit tool's call: the prepare that shows the exact diff
        "Core/Tools/AgentEntityTools.cs: AfterApproval", // World.ReadAsync without a scope: still absent, the read-back
        "Core/Tools/AgentPersonTools.cs: Edit"        // delete_person's record, before the dialog and after the approval
    };

    [Fact]
    public void TestTheMarksAreSetOnlyWhereThisTestSays()
    {
        var root = Path.Combine(RepoRoot(), "src", "GUIClient", "Agents");
        var found = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => File.ReadLines(file)
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .SelectMany(line => Regex.Matches(line, @"AgentFreshRead\.(Edit|AfterApproval)\b").Select(m => m.Groups[1].Value))
                .Select(mark => Path.GetRelativePath(root, file).Replace('\\', '/') + ": " + mark))
            .Distinct().OrderBy(p => p, StringComparer.Ordinal);

        Assert.Equal(MarkedPlaces.OrderBy(p => p, StringComparer.Ordinal), found);
    }

    [Fact]
    public void TestOnlyTheMarkReadsTheWholeEntityMapFromTheServer()
    {
        // Every other entity-map read in the desktop client is the cache's; a fresh one goes through a mark.
        var root = Path.Combine(RepoRoot(), "src", "GUIClient");
        var callers = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadLines(f).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)
                                                  && l.Contains("GetAllFromServerAsync(", StringComparison.Ordinal)))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'));

        Assert.Equal(new[] { "Agents/Core/AgentFreshRead.cs" }, callers);
    }

    private static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", ".."));
}
