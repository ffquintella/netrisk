using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T521, the owner's decision of 2026-12-14: an agent may name any absolute local path. Each path rule refuses on its own
/// (<see cref="AgentLocalPath.Problem"/> names it); every refusal reaches the agent as the one cannot_attach answer.
/// </summary>
public partial class AgentLocalPathTest
{
    [Theory]
    [InlineData("relative/x.pdf", false, "not_absolute")]
    [InlineData(@"C:docs\x.pdf", true, "not_absolute")]
    [InlineData("/a/../b.pdf", false, "dot_segment")]
    [InlineData("/a/./b.pdf", false, "dot_segment")]
    [InlineData("/tmp//x.pdf", false, "empty_segment")]
    [InlineData("//host/share/x.pdf", false, "unc_or_device_prefix")]
    [InlineData(@"\\host\share\x.pdf", true, "unc_or_device_prefix")]
    [InlineData(@"\\?\C:\x.pdf", true, "unc_or_device_prefix")]
    [InlineData(@"\\.\C:\x.pdf", true, "unc_or_device_prefix")]
    [InlineData("file:///tmp/x.pdf", false, "url_scheme")]
    [InlineData("https://host/x.pdf", false, "url_scheme")]
    [InlineData("smb://host/share/x.pdf", false, "url_scheme")]
    [InlineData("~/Documents/x.pdf", false, "unexpanded_home")]
    [InlineData(@"C:\docs\x.pdf:hidden", true, "alternate_stream_or_colon")]
    [InlineData("/tmp/x.pdf:hidden", false, "alternate_stream_or_colon")]
    [InlineData("/tmp/x*.pdf", false, "wildcard_or_reserved_character")]
    [InlineData("/tmp/CON.pdf", false, "device_name")]
    [InlineData(@"C:\docs\NUL.pdf", true, "device_name")]
    [InlineData("/dev/fd/3.pdf", false, "device_tree")]
    [InlineData("/proc/self/x.pdf", false, "device_tree")]
    [InlineData("/tmp/x.txt", false, "not_pdf")]
    [InlineData("/tmp/.pdf", false, "not_pdf")]
    [InlineData("/tmp/report.pdf.exe", false, "not_pdf")]
    [InlineData("/tmp/a\u202Eb.pdf", false, "control_or_format_character")]
    [InlineData("/tmp/a\nparent: forged.pdf", false, "control_or_format_character")]
    [InlineData("/tmp/a\u2028b.pdf", false, "control_or_format_character")]
    [InlineData("/tmp/a\0b.pdf", false, "control_or_format_character")]
    [InlineData("/tmp/COM\u00b9.pdf", false, "device_name")]
    [InlineData("/tmp/CONIN$.pdf", false, "device_name")]
    [InlineData(@"C:\docs\CONOUT$.pdf", true, "device_name")]
    [InlineData("/DEV/fd/3.pdf", false, "device_tree")]
    [InlineData("/Proc/self/x.pdf", false, "device_tree")]
    public void TestEachPathRuleRefusesOnItsOwn(string path, bool windows, string rule)
    {
        Assert.Equal(rule, AgentLocalPath.Problem(path, windows));
    }

    [Theory]
    [InlineData("/Users/ana/Documents/Relatório de processos 2026.pdf", false)]
    [InlineData("/tmp/x.PDF", false)]
    [InlineData(@"C:\Users\Ana\Documents\Relatório.pdf", true)]
    [InlineData("C:/Users/Ana/Documents/report.pdf", true)]
    public void TestAPlainAbsoluteLocalPdfPathPasses(string path, bool windows)
    {
        Assert.Null(AgentLocalPath.Problem(path, windows));
    }

    [Fact]
    public void TestAPathLongerThanThePlatformOpensIsRefused()
    {
        Assert.Equal("too_long", AgentLocalPath.Problem("/" + new string('a', AgentLocalPath.MaxLength(false)) + ".pdf", false));
        Assert.Equal("too_long", AgentLocalPath.Problem(@"C:\" + new string('a', 260) + ".pdf", true));
    }

    [Fact]
    public void TestTheShownPathIsOneLineAndKeepsTheFileName()
    {
        // T522 review: shown whole up to 1000 characters, an invisible character named rather than dropped.
        var shown = AgentLocalPath.Shown("/tmp/" + new string('d', 400) + "/minutes\u202E.pdf");

        Assert.DoesNotContain('\n', shown);
        Assert.DoesNotContain('\u202E', shown);
        Assert.Contains(new string('d', 400), shown);
        Assert.EndsWith("/minutes[U+202E].pdf", shown);
    }

    [Fact]
    public void TestTwoDifferentPathsNeverLookAlikeInTheDialog()
    {
        Assert.NotEqual(AgentLocalPath.Shown("/tmp/a b.pdf"), AgentLocalPath.Shown("/tmp/a  b.pdf"));
        Assert.NotEqual(AgentLocalPath.Shown("/tmp/a b.pdf"), AgentLocalPath.Shown("/tmp/a\u00a0b.pdf"));
        Assert.Equal("/tmp/a␣␣b.pdf", AgentLocalPath.Shown("/tmp/a  b.pdf"));
        Assert.Equal("/tmp/a[U+00A0]b.pdf", AgentLocalPath.Shown("/tmp/a\u00a0b.pdf"));
    }

    [Theory]
    [InlineData("/tmp/a\u00a0b.pdf", "/tmp/a[U+00A0]b.pdf")]   // an NBSP against its own notation written out
    [InlineData("/tmp/a  b.pdf", "/tmp/a\u2423\u2423b.pdf")]  // two spaces against two literal ␣
    [InlineData("/tmp/x.pdf", "/tmp/x\u2026.pdf")]
    public void TestThePathNotationCannotBeImitatedByAPathThatSpellsItOut(string path, string imitation)
    {
        // Second review: '[', '␣' and '…' are the notation's own characters, so a path writing them is escaped too.
        Assert.NotEqual(AgentLocalPath.Shown(path), AgentLocalPath.Shown(imitation));
    }

    [Fact]
    public void TestAPathCannotSpellOutTheMarkOfALongPathCut()
    {
        var forged = "/tmp/a \u2026 [5 characters hidden, 0 folder separators among them] \u2026 b.pdf";

        var shown = AgentLocalPath.Shown(forged);

        Assert.DoesNotContain("\u2026 [", shown);
        Assert.Contains("[U+2026] [U+005B]5 characters hidden", shown);
    }

    [Fact]
    public void TestALongPathSaysHowMuchOfItIsNotShown()
    {
        var path = "/tmp/" + string.Concat(Enumerable.Repeat("folder/", 200)) + "minutes.pdf";

        var shown = AgentLocalPath.Shown(path);

        Assert.Matches(@"\[\d+ characters hidden, \d+ folder separators among them\]", shown);
        Assert.EndsWith("/minutes.pdf", shown);
    }

    [Theory]
    [InlineData("1", null, false)]
    [InlineData("true", "/tmp", false)]
    [InlineData("y", null, false)]           // T522 review: anything but an explicit "on" value switches it off
    [InlineData("disabled", null, false)]
    [InlineData("2", null, false)]
    [InlineData("sim", null, false)]
    [InlineData(null, null, true)]
    [InlineData("", null, true)]
    [InlineData("0", null, true)]
    [InlineData(" OFF ", null, true)]
    [InlineData("false", null, true)]
    [InlineData("no", null, true)]
    [InlineData(null, "relative/folder", false)] // a folder set wrongly switches the tool off, never ignored
    public void TestTheSwitchAndTheFolderAreReadAsTheUserSetThem(string? disabled, string? folder, bool on)
    {
        Assert.Equal(on, AgentIntakeFolder.FromValues(disabled, folder).IsConfigured);
    }

    [Fact]
    public void TestAFolderLinkOnTheWayIsFollowedAndTheFileLinkIsRefused()
    {
        using var real = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var links = AgentTestIntake.Fresh();
        var folderLink = Path.Combine(links.Path, "shortcut-folder");
        Directory.CreateSymbolicLink(folderLink, real.Path);
        var fileLink = Path.Combine(links.Path, "shortcut.pdf");
        File.CreateSymbolicLink(fileLink, Path.Combine(real.Path, "minutes.pdf"));
        var reasons = new List<string>();
        var source = AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add);

        var read = source.Read(Path.Combine(folderLink, "minutes.pdf"));

        Assert.DoesNotContain("shortcut-folder", read.RealPath);
        Assert.Equal(AgentLocalPath.RealPath(Path.Combine(real.Path, "minutes.pdf")), read.RealPath);
        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, Assert.Throws<AgentToolException>(() => source.Read(fileLink)).Status);
        Assert.Contains(reasons, r => r.Contains("link", StringComparison.Ordinal));
    }

    [Fact]
    public void TestAFileOnANetworkVolumeIsRefusedBeforeItIsLookedAt()
    {
        // The mount table says the file's folder is an SMB share: refused before any stat or open touches it.
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var reasons = new List<string>();
        var looked = new List<string>();
        var remote = AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add, duringStat: looked.Add,
            volumes: new FakeVolumes(new[] { Local("/"), new AgentMount(temp.Path, "smbfs", false) }));
        var path = Path.Combine(temp.Path, "minutes.pdf");

        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, Assert.Throws<AgentToolException>(() => remote.Read(path)).Status);
        Assert.Contains(reasons, r => r.StartsWith("mount rule", StringComparison.Ordinal));
        Assert.Empty(looked);
    }

    [Fact]
    public void TestTheFileSystemOfTheOpenedHandleDecides()
    {
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var path = Path.Combine(temp.Path, "minutes.pdf");
        var reasons = new List<string>();
        AgentIntakeFolder With(AgentMount? ofHandle) => AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add,
            volumes: new FakeVolumes(new[] { Local("/") }, _ => ofHandle));

        Assert.Throws<AgentToolException>(() => With(new AgentMount("/", "smbfs", false)).Read(path));
        Assert.Throws<AgentToolException>(() => With(null).Read(path));
        Assert.Contains(reasons, r => r.Contains("opened file is on smbfs", StringComparison.Ordinal));
        Assert.Contains(reasons, r => r.Contains("cannot be told", StringComparison.Ordinal));
        Assert.Equal("minutes.pdf", With(Local("/")).Read(path).Name);
    }

    [Fact]
    public void TestAFifoIsRefusedBeforeItIsOpened()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "FIFOs are a POSIX file type.");
        using var temp = AgentTestIntake.Fresh();
        var fifo = Path.Combine(temp.Path, "pipe.pdf");
        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", fifo)) mkfifo.WaitForExit();
        var reasons = new List<string>();

        var refusal = Assert.Throws<AgentToolException>(() =>
            AgentIntakeFolder.NoFolder.WithHooks(refusalLog: reasons.Add, openTimeout: TimeSpan.FromSeconds(1)).Read(fifo));

        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, refusal.Status);
        Assert.Contains(reasons, r => r.Contains("not a regular file", StringComparison.Ordinal));
    }
}

/// <summary>T521: what the agent learns when the file is refused — nothing — and what each attempt costs.</summary>
public partial class AgentEditToolTest
{
    [Fact]
    public async Task TestEveryRefusalBeforeTheDialogIsTheSameAnswerWhateverTheFile()
    {
        using var temp = AgentTestIntake.Fresh(("notes.pdf", "PK\u0003\u0004 not a pdf"u8.ToArray()),
            ("scripted.pdf", AgentTestPdf.Simple("/OpenAction << /S /JavaScript /JS (x) >>")));
        var (rig, f, prompter) = DocumentRig(intake: AgentIntakeFolder.NoFolder);

        var missing = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "absent.pdf")));
        var notPdf = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "notes.pdf")));
        var scripted = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "scripted.pdf")));
        var badPath = await rig.CallAsync("attach_entity_document", Attach(f, "relative/notes.pdf"));

        var expected = missing.Structured.ToJsonString();
        Assert.Equal(AgentIntakeFolder.CannotAttachStatus, missing.Status);
        Assert.All(new[] { notPdf, scripted, badPath }, a => Assert.Equal(expected, a.Structured.ToJsonString()));
        Assert.All(new[] { missing, notPdf, scripted, badPath }, a => Assert.DoesNotContain(temp.Path, a.Body));
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestEachAttemptThatReachesTheFileSpendsOneWriteOfTheLease()
    {
        using var temp = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        var (rig, f, _) = DocumentRig(intake: AgentIntakeFolder.NoFolder);
        var absent = Attach(f, Path.Combine(temp.Path, "absent.pdf"));

        // One attachment spends one (its read), not two: nineteen probes more fit in the budget of twenty.
        Assert.False((await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "minutes.pdf")))).IsError);
        for (var i = 0; i < AgentWriteBudget.WritesWithoutConfirmation - 1; i++)
            Assert.Equal(AgentIntakeFolder.CannotAttachStatus, (await rig.CallAsync("attach_entity_document", absent)).Status);
        var spent = await rig.CallAsync("attach_entity_document", absent);

        Assert.Equal(AgentEntityDocumentTools.BudgetSpent, spent.Status);
    }

    [Fact]
    public async Task TestAFolderLinkOnTheWayIsShownToTheUserAsTheRealPath()
    {
        using var real = AgentTestIntake.Fresh(("minutes.pdf", AgentTestPdf.Simple()));
        using var links = AgentTestIntake.Fresh();
        var folderLink = Path.Combine(links.Path, "shortcut-folder");
        Directory.CreateSymbolicLink(folderLink, real.Path);
        var (rig, f, prompter) = DocumentRig(intake: AgentIntakeFolder.NoFolder);

        var answer = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(folderLink, "minutes.pdf")));

        Assert.False(answer.IsError, answer.Body);
        var shown = Assert.Single(prompter.WritePrompts).Changes.Single(c => c.Field == "path").After!;
        Assert.DoesNotContain("shortcut-folder", shown);
        Assert.Equal(AgentLocalPath.RealPath(Path.Combine(real.Path, "minutes.pdf")), shown);
    }
}
