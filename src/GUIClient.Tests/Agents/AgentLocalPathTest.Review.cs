using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using Model.Entities;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>T522 review: the mount table, unforeseen failures, hung volumes, the handle and the real path.</summary>
public partial class AgentLocalPathTest
{
    private static AgentMount Local(string mountPoint) => new(mountPoint, "apfs", true);

    // The mount table and the walk itself: AgentVolumeRulesTest.

    // ---- T522 review: anything unforeseen is the same answer; a hung volume does not hold the slot ------------------------

    [Fact]
    public void TestALinkLoopIsTheSameRefusal()
    {
        using var temp = AgentTestIntake.Fresh();
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "a"), Path.Combine(temp.Path, "b"));
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "b"), Path.Combine(temp.Path, "a"));

        var refusal = Assert.Throws<AgentToolException>(() => AgentIntakeFolder.NoFolder.Read(Path.Combine(temp.Path, "a", "x.pdf")));

        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, refusal.Status);
        Assert.Equal(AgentIntakeFolder.CannotAttachMessage, refusal.Message);
    }

    [Fact]
    public void TestAFolderLinkIntoTheDeviceTreeIsRefusedBeforeTheTreeIsListed()
    {
        // Second review: the walk meets the device file system's mount on the way and stops there, before /dev is read.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the device tree is POSIX");
        using var temp = AgentTestIntake.Fresh();
        Directory.CreateSymbolicLink(Path.Combine(temp.Path, "devices"), "/dev");
        var (reasons, looked) = (new List<string>(), new List<string>());

        Assert.Throws<AgentToolException>(() => AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add, duringLook: looked.Add)
            .Read(Path.Combine(temp.Path, "devices", "null.pdf")));

        Assert.Contains(reasons, r => r.StartsWith("walk: on the way", StringComparison.Ordinal));
        Assert.DoesNotContain(looked, p => p == "/dev" || p.StartsWith("/dev/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestAnOpenedFileThatIsNotSeekableIsRefused()
    {
        // A FIFO swapped in with a writer waiting, so the open succeeds: only the handle shows it is not a regular file.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "FIFOs are a POSIX file type.");
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var file = Path.Combine(temp.Path, "minutes.pdf");
        var reasons = new List<string>();
        Task? writer = null;
        var folder = AgentIntakeFolder.NoFolder.WithHooks(_ =>
        {
            File.Delete(file);
            using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", file)) mkfifo.WaitForExit();
            writer = Task.Run(() =>
            {
                using var w = new FileStream(file, FileMode.Open, FileAccess.Write);
            });
        }, refusalLog: reasons.Add);

        Assert.Throws<AgentToolException>(() => folder.Read(file));
        Assert.Contains(reasons, r => r.Contains("opened file is not a regular file", StringComparison.Ordinal));
        if (writer is not null) await Task.WhenAny(writer, Task.Delay(2000));
    }
}

/// <summary>T522: a mount table and handle file systems as a test says they are.</summary>
internal sealed class FakeVolumes(IReadOnlyList<AgentMount>? mounts, Func<Microsoft.Win32.SafeHandles.SafeFileHandle, AgentMount?>? ofHandle = null)
    : IAgentVolumes
{
    public IReadOnlyList<AgentMount>? Mounts() => mounts;

    public AgentMount? OfHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle) =>
        ofHandle is null ? new AgentMount("/", "apfs", true) : ofHandle(handle);
}

/// <summary>T522 review: the agent-facing side of the same fixes.</summary>
public partial class AgentEditToolTest
{
    [Fact]
    public async Task TestAHungVolumeIsRefusedInTimeAndTheNextCallIsNotBlocked()
    {
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var hung = new ManualResetEventSlim();
        var reasons = new List<string>();
        var (rig, f, prompter) = DocumentRig(intake: AgentIntakeFolder.NoFolder.WithHooks(
            duringStat: _ => hung.Wait(TimeSpan.FromSeconds(30)), openTimeout: TimeSpan.FromMilliseconds(300), refusalLog: reasons.Add));
        try
        {
            var first = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "minutes.pdf")))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(AgentIntakeFolder.CannotAttachStatus, first.Status);
            Assert.Contains(reasons, r => r.Contains("no answer in time", StringComparison.Ordinal));

            // The approval slot was let go: the next call is not refused as busy.
            hung.Set();
            var second = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "minutes.pdf")));
            Assert.NotEqual("busy", second.Status);
        }
        finally
        {
            hung.Set();
        }
    }

    [Fact]
    public async Task TestAHungReadIsRefusedInTimeAndTheNextCallIsNotBlocked()
    {
        // Second review: a file kept in the cloud is fetched only when it is read; the read is bounded like every look.
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var hung = new ManualResetEventSlim();
        var reasons = new List<string>();
        var (rig, f, _) = DocumentRig(intake: AgentIntakeFolder.NoFolder.WithHooks(
            duringRead: _ => hung.Wait(TimeSpan.FromSeconds(30)), openTimeout: TimeSpan.FromMilliseconds(300), refusalLog: reasons.Add));
        try
        {
            var first = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "minutes.pdf")))
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(AgentIntakeFolder.CannotAttachStatus, first.Status);
            Assert.Contains(reasons, r => r.StartsWith("reading the file: no answer in time", StringComparison.Ordinal));

            hung.Set();
            var second = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "minutes.pdf")));
            Assert.NotEqual("busy", second.Status);
        }
        finally
        {
            hung.Set();
        }
    }

    [Fact]
    public async Task TestAnUnforeseenFailureOfThePdfCheckIsTheSameAnswerAsAMissingFile()
    {
        // Second review: only the inspector's own refusals were mapped; any other exception named its type to the agent.
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var (rig, f, prompter) = DocumentRig(intake: AgentIntakeFolder.NoFolder);
        f.InspectPdf = (_, _) => throw new IndexOutOfRangeException("a bug in the check");
        rig = AgentReadRig.OverAllFixtures(edits: f, prompter: prompter);

        var failed = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "minutes.pdf")));
        var missing = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "absent.pdf")));

        Assert.Equal(missing.Structured.ToJsonString(), failed.Structured.ToJsonString());
        Assert.DoesNotContain("IndexOutOfRange", failed.Body);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAFileWhoseRealPathMovedWhileTheDialogWasOpenIsNeverSent()
    {
        // The folder link is re-pointed at an identical file elsewhere while the user looks: same bytes, other place.
        using var first = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var second = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var links = AgentTestIntake.Fresh();
        var link = Path.Combine(links.Path, "current");
        Directory.CreateSymbolicLink(link, first.Path);
        var (rig, f, _) = DocumentRig(_ =>
        {
            Directory.Delete(link);
            Directory.CreateSymbolicLink(link, second.Path);
            return true;
        }, AgentIntakeFolder.NoFolder);

        var answer = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(link, "minutes.pdf")));

        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAToolCallWithNoWayToSpendTheBudgetIsRefused()
    {
        var f = new AgentEditFixtures();
        var tool = (IAgentEditTool)f.Catalog().Single(t => t.Name == "attach_entity_document");
        var call = new AgentToolCall(null!, null!, AgentReadRig.Everything()) { ClassificationOptions = AgentClassificationOptions.Off };

        var refusal = await Assert.ThrowsAsync<AgentToolException>(() =>
            tool.PrepareAsync(call, System.Text.Json.Nodes.JsonNode.Parse(f.ArgumentsFor("attach_entity_document").ToJsonString())!
                .AsObject(), default)); // as the dispatcher hands them over: parsed from the request's JSON

        Assert.Equal(AgentEntityDocumentTools.BudgetSpent, refusal.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAnIdenticalFileDeclinedTellsTheAgentNothing()
    {
        var (rig, f, prompter) = DocumentRig(_ => false);
        var pdf = AgentTestPdf.Simple();
        f.AttachedDocuments.Add(new EntityDocument { Name = AgentTestIntake.FileName, UniqueName = "doc-9", Size = pdf.Length, EntityId = 5 });
        f.DocumentContents["doc-9"] = pdf;

        var answer = await rig.CallAsync("attach_entity_document");

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.DoesNotContain("doc-9", answer.Body);
        Assert.DoesNotContain("already", answer.Body);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }
}
