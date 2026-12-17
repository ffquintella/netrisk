using System;
using System.IO;
using GUIClient.Agents;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// M88 (T561, S74 D9): the intake reader's size limit is the caller's — 10 MiB for a process document, up to 20 MiB for
/// assessment evidence — and no caller can ask it for more than 20 MiB. Before T561 the limit was fixed at 10 MiB.
/// </summary>
public partial class AgentLocalPathTest
{
    [Fact]
    public void TestTheReadLimitIsTheCallersAndNeverAboveTwentyMiB()
    {
        using var intake = AgentTestIntake.Fresh();
        // Sparse where the file system allows it: the reader reads every byte, the disk need not hold them.
        WriteSized(Path.Combine(intake.Path, "report.pdf"), AgentIntakeFolder.MaxFileBytes + 1);
        WriteSized(Path.Combine(intake.Path, "huge.pdf"), AgentIntakeFolder.MaxReadBytes + 1);

        // The default stays the process documents' 10 MiB; the evidence caller may ask for 20 MiB, and gets the bytes.
        var refused = Assert.Throws<AgentToolException>(() => intake.Folder.Read("report.pdf"));
        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, refused.Status);
        var read = intake.Folder.Read("report.pdf", AgentIntakeFolder.MaxReadBytes);
        Assert.Equal(AgentIntakeFolder.MaxFileBytes + 1, read.Content.LongLength);

        // Over 20 MiB is the same uniform refusal, whatever the caller asked for.
        var huge = Assert.Throws<AgentToolException>(() => intake.Folder.Read("huge.pdf", AgentIntakeFolder.MaxReadBytes));
        Assert.Equal(AgentIntakeFolder.CannotAttachMessage, huge.Message);

        // No caller may raise the ceiling, or ask for nothing: a programming error, never an answer to the agent.
        Assert.Equal(20L * 1024 * 1024, AgentIntakeFolder.MaxReadBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => intake.Folder.Read("report.pdf", AgentIntakeFolder.MaxReadBytes + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => intake.Folder.Read("report.pdf", 0));
    }

    private static void WriteSized(string path, long length)
    {
        using var stream = File.Create(path);
        stream.SetLength(length);
    }
}
