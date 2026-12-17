using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Agents;
using GUIClient.Agents.EditTools;
using GUIClient.Agents.ReadTools;
using Model.Entities;
using NSubstitute;
using Xunit;

namespace GUIClient.Tests.Agents;

/// <summary>
/// T521: attach_entity_document. The agent names one file of the user's intake folder; NetRisk reads it once, checks
/// it is a PDF it can inspect, shows the user its name, size, hash and the process, and sends exactly those bytes.
/// </summary>
public partial class AgentEditToolTest
{
    private static (AgentReadRig Rig, AgentEditFixtures Fixtures, ScriptedPrompter Prompter) DocumentRig(
        Func<WritePrompt, bool>? answer = null, AgentIntakeFolder? intake = null)
    {
        var f = new AgentEditFixtures();
        if (intake is not null) f.Intake = intake;
        var prompter = new ScriptedPrompter { OnWrite = (p, _) => Task.FromResult(answer?.Invoke(p) ?? true) };
        return (AgentReadRig.OverAllFixtures(edits: f, prompter: prompter), f, prompter);
    }

    private static JsonObject Attach(AgentEditFixtures f, string file, int entityId = 5) => new()
    {
        ["entity_id"] = entityId, ["version"] = AgentVersions.Entity(f.EntityOf(entityId)), ["file"] = file
    };

    private const string CannotAttach = AgentIntakeFolder.CannotAttachStatus;

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    [Fact]
    public async Task TestAttachEntityDocumentSendsExactlyTheBytesTheUserWasShown()
    {
        var (rig, f, prompter) = DocumentRig();
        var pdf = AgentTestPdf.Simple();

        var answer = await rig.CallAsync("attach_entity_document");

        Assert.False(answer.IsError, answer.Body);
        var upload = Assert.Single(f.Uploads);
        Assert.Equal((5, AgentTestIntake.FileName), (upload.Entity, upload.Name));
        Assert.Equal(pdf, upload.Content);
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.True(prompt.NewItem);
        Assert.Equal(AgentEntityDocumentTools.SideEffectsKey, prompt.SideEffectsKey);
        Assert.Equal(new[] { "file", "path", "size", "sha256", "pages_estimated", "entity", "entity_parent" },
            prompt.Changes.Select(c => c.Field));
        Assert.All(prompt.Changes, c => Assert.Contains(c.Field, AgentEntityDocumentTools.Fields));
        // The real path, as one line, with the file name at its end (the shared folder's own path may run through a link).
        var shown = prompt.Changes.Single(c => c.Field == "path").After!;
        Assert.EndsWith(Path.DirectorySeparatorChar + AgentTestIntake.FileName, shown);
        Assert.DoesNotContain('\n', shown);
        Assert.Equal(Hash(pdf)[..16] + "…", prompt.Changes.Single(c => c.Field == "sha256").After);
        Assert.Equal("businessProcess “Month-end close” (#5)", prompt.Changes.Single(c => c.Field == "entity").After);
        Assert.Equal("organizationUnit “Finance” (#4)", prompt.Changes.Single(c => c.Field == "entity_parent").After);
        Assert.Equal("1 (estimated)", prompt.Changes.Single(c => c.Field == "pages_estimated").After);
        Assert.Equal(("created", "doc-1", pdf.Length, Hash(pdf)), ((string?)answer.Data!["outcome"], (string?)answer.Data["unique_name"],
            (int)answer.Data["size"]!, (string?)answer.Data["sha256"]));
        // Never the content, never a path: only the file's name.
        Assert.DoesNotContain(f.Intake.FolderPath!, answer.Body);
        Assert.DoesNotContain(shown, answer.Body);
        Assert.Equal(AgentTestIntake.FileName, (string?)answer.Data["file_name"]);
        Assert.DoesNotContain("%PDF", answer.Body);
        Assert.Contains(rig.Rig.Audit.Events, e => e.Kind == AgentAuditKind.ToolEdited && e.Detail.Contains("document doc-1"));
        Assert.Equal(new[] { (nameof(IAgentEntityDocumentStore.UploadAsync), (string?)rig.Agent.Id) }, f.WriteScopes);
    }

    [Fact]
    public async Task TestAttachEntityDocumentSwitchedOffIsRefusedBeforeAnything()
    {
        // NETRISK_AGENT_INTAKE_DISABLED: off whatever the path, before the process or the disk is read.
        var (rig, f, prompter) = DocumentRig(intake: AgentIntakeFolder.Disabled);

        var answer = await rig.CallAsync("attach_entity_document");

        Assert.Equal(AgentIntakeFolder.NotConfiguredStatus, answer.Status);
        Assert.Contains(AgentIntakeFolder.DisabledVariable, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        await f.Entities.DidNotReceive().GetAllFromServerAsync(Arg.Any<bool>());
        await f.Entities.DidNotReceive().GetByIdFromServerAsync(Arg.Any<int>());
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestWithoutAnIntakeFolderAnAbsolutePathIsAttachedAndABareNameIsNot()
    {
        using var temp = AgentTestIntake.Fresh(("Relatório de processos.pdf", AgentTestPdf.Simple()));
        var (rig, f, prompter) = DocumentRig(intake: AgentIntakeFolder.NoFolder);

        var bare = await rig.CallAsync("attach_entity_document", Attach(f, "Relatório de processos.pdf"));
        var absolute = await rig.CallAsync("attach_entity_document", Attach(f, Path.Combine(temp.Path, "Relatório de processos.pdf")));

        Assert.Equal(CannotAttach, bare.Status);
        Assert.False(absolute.IsError, absolute.Body);
        Assert.Equal(("created", "Relatório de processos.pdf"), ((string?)absolute.Data!["outcome"], (string?)absolute.Data["file_name"]));
        Assert.Single(prompter.WritePrompts);
        Assert.Equal("Relatório de processos.pdf", Assert.Single(f.Uploads).Name);
    }

    [Theory]
    [InlineData("../process-manual.pdf")]
    [InlineData("..")]
    [InlineData("/etc/hosts.pdf")]
    [InlineData("sub/process-manual.pdf")]
    [InlineData("sub\\process-manual.pdf")]
    [InlineData(".hidden.pdf")]
    [InlineData("process-manual.txt")]
    [InlineData("CON.pdf")]
    [InlineData("C:process-manual.pdf")]
    public async Task TestAttachEntityDocumentRefusesEveryBadNameOrPathWithTheSameAnswer(string file)
    {
        // Was "a file name, never a path": paths are now allowed, so each of these is refused by a path or name rule —
        // with the one answer that says nothing about the disk.
        var (rig, f, prompter) = DocumentRig();

        var answer = await rig.CallAsync("attach_entity_document", Attach(f, file));

        Assert.Equal(CannotAttach, answer.Status);
        Assert.Equal(AgentIntakeFolder.CannotAttachMessage, (string?)answer.Structured["message"]);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAttachEntityDocumentRefusesALinkAndAFileOutsideTheFolder()
    {
        // A PDF beside the intake folder, a link to it inside, and a name that exists only outside.
        using var outsideFolder = AgentTestIntake.Fresh(("secret.pdf", AgentTestPdf.Simple()));
        using var intakeFolder = AgentTestIntake.Fresh();
        var (outside, outsidePath, intake, intakePath) = (outsideFolder.Folder, outsideFolder.Path, intakeFolder.Folder, intakeFolder.Path);
        File.CreateSymbolicLink(Path.Combine(intakePath, "linked.pdf"), Path.Combine(outsidePath, "secret.pdf"));
        var (rig, f, prompter) = DocumentRig(intake: intake);

        var link = await rig.CallAsync("attach_entity_document", Attach(f, "linked.pdf"));
        var elsewhere = await rig.CallAsync("attach_entity_document", Attach(f, "secret.pdf"));

        Assert.Equal(CannotAttach, link.Status);
        Assert.Equal(CannotAttach, elsewhere.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
        Assert.True(outside.IsConfigured);
    }

    [Theory]
    [InlineData("not-a-pdf")]
    [InlineData("too-large")]
    [InlineData("empty")]
    [InlineData("javascript")]
    public async Task TestAttachEntityDocumentRefusesAFileThatIsNotAnAcceptablePdf(string kind)
    {
        var content = kind switch
        {
            "not-a-pdf" => "PK\u0003\u0004 a zip with a .pdf name"u8.ToArray(),
            // A well-formed PDF one byte past the limit once padded: only the size refuses it.
            "too-large" => AgentTestPdf.Simple("/Padding (" + new string('x', (int)AgentIntakeFolder.MaxFileBytes) + ")"),
            "empty" => Array.Empty<byte>(),
            _ => AgentTestPdf.Simple("/OpenAction << /S /JavaScript /JS (app.alert(1)) >>")
        };
        using var temp = AgentTestIntake.Fresh(("file.pdf", content));
        var intake = temp.Folder;
        var (rig, f, prompter) = DocumentRig(intake: intake);

        var answer = await rig.CallAsync("attach_entity_document", Attach(f, "file.pdf"));

        Assert.Equal(CannotAttach, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAttachEntityDocumentNeverSendsAFileChangedAfterTheUserApprovedIt()
    {
        using var temp = AgentTestIntake.Fresh(("manual.pdf", AgentTestPdf.Simple()));
        var (intake, path) = (temp.Folder, temp.Path);
        var (rig, f, prompter) = DocumentRig(_ =>
        {
            File.WriteAllBytes(Path.Combine(path, "manual.pdf"), AgentTestPdf.Simple("/Lang (pt-BR)")); // swapped meanwhile
            return true;
        }, intake);

        var answer = await rig.CallAsync("attach_entity_document", Attach(f, "manual.pdf"));

        Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentToolErrors.Stale, answer.Status);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAttachEntityDocumentRefusesAnEntityThatIsNotABusinessProcess()
    {
        var (rig, f, prompter) = DocumentRig();

        var answer = await rig.CallAsync("attach_entity_document", Attach(f, AgentTestIntake.FileName, entityId: 1));

        Assert.Equal(AgentToolErrors.RefusedByRule, answer.Status);
        Assert.Empty(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAttachEntityDocumentDeclinedSendsNothing()
    {
        var (rig, f, prompter) = DocumentRig(_ => false);

        var answer = await rig.CallAsync("attach_entity_document");

        Assert.Equal(AgentToolErrors.WriteDenied, answer.Status);
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAttachEntityDocumentReportsTheSameFileAsAlreadyAttachedAndRefusesAnotherUnderItsName()
    {
        var reasons = new List<string>();
        var (rig, f, prompter) = DocumentRig(intake: AgentTestIntake.Shared.WithHooks(refusalLog: reasons.Add));
        var pdf = AgentTestPdf.Simple();
        f.AttachedDocuments.Add(new EntityDocument { Name = AgentTestIntake.FileName, UniqueName = "doc-9", Size = pdf.Length, EntityId = 5 });
        f.DocumentContents["doc-9"] = pdf;

        var same = await rig.CallAsync("attach_entity_document");
        f.DocumentContents["doc-9"] = AgentTestPdf.Simple("/Lang (en)").Take(pdf.Length).ToArray(); // same size, other bytes
        var other = await rig.CallAsync("attach_entity_document");

        // T522 review: an identical file is no longer confirmed without the dialog — the user sees it ("approving sends
        // nothing") and only an approval tells the agent it is already there. Nothing is sent either way.
        Assert.False(same.IsError, same.Body);
        Assert.Equal(("already_exists", "doc-9"), ((string?)same.Data!["outcome"], (string?)same.Data["unique_name"]));
        var prompt = Assert.Single(prompter.WritePrompts);
        Assert.Equal(AgentEntityDocumentTools.AlreadyAttachedSideEffectsKey, prompt.SideEffectsKey);
        Assert.Contains(prompt.Changes, c => c.Field == "already_attached" && c.After!.Contains("approving sends nothing"));
        // A different file under an attached name: refused with the one answer; the reason stays in the local log.
        Assert.Equal(CannotAttach, other.Status);
        Assert.Contains(reasons, r => r.Contains("other content", StringComparison.Ordinal));
        Assert.Single(prompter.WritePrompts);
        AssertNothingWritten(f);
    }

    [Fact]
    public async Task TestAttachEntityDocumentATimeOutAfterTheDocumentLandedIsReportedCreated()
    {
        var (rig, f, _) = DocumentRig();
        f.UploadTimesOutAfterLanding = true;

        var answer = await rig.CallAsync("attach_entity_document");

        Assert.False(answer.IsError, answer.Body);
        Assert.Equal(("created", "doc-1"), ((string?)answer.Data!["outcome"], (string?)answer.Data["unique_name"]));
    }

    [Fact]
    public async Task TestAttachEntityDocumentATimeOutWithNothingListedIsUnconfirmedNeverNothingChanged()
    {
        var (rig, f, _) = DocumentRig();
        f.UploadTimesOutAfterLanding = false;

        var answer = await rig.CallAsync("attach_entity_document");

        Assert.True(answer.IsError);
        Assert.Equal(AgentEntityDocumentTools.WriteUnconfirmed, answer.Status);
        Assert.DoesNotContain("Nothing was written", (string?)answer.Structured["message"]);
        Assert.Contains("already_exists", (string?)answer.Structured["message"]);
    }

    /// <summary>T521: what in a tool's source could reach the disk, or the documents client's path upload or delete.</summary>
    private static readonly string[] DiskTokens =
    {
        "File.", "FileStream", "FileInfo", "Directory.", "DirectoryInfo", "StreamReader", "Path.Combine", "new Uri(",
        "System.IO", "RandomAccess", "IEntityDocumentsService"
    };

    private static List<string> DiskTokensIn(string source) =>
        DiskTokens.Where(token => source.Contains(token, StringComparison.Ordinal)).ToList();

    [Fact]
    public void TestNoAgentToolReadsTheDiskExceptThroughTheIntakeFolder()
    {
        // T521: the tools read no file and hold only the narrow document store; the one reader is AgentIntakeFolder,
        // which takes a name, never a path.
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var tools = Directory.GetFiles(Path.Combine(root, "GUIClient", "Agents", "Core", "Tools"), "*.cs");
        var touching = tools.Where(f => DiskTokensIn(File.ReadAllText(f)).Count > 0).Select(Path.GetFileName).ToList();

        Assert.NotEmpty(tools);
        Assert.Empty(touching);
        Assert.Contains("SafePathTool.FileWithin", File.ReadAllText(Path.Combine(root, "GUIClient", "Agents", "Core", "AgentIntake.cs")));
        Assert.DoesNotContain(typeof(IAgentEntityDocumentStore).GetMethods(), m => m.GetParameters().Any(p => p.ParameterType == typeof(Uri)));
        // M88 (T565, S74 D9): the intake reader is reached by exactly two tools — attach_entity_document and
        // attach_assessment_evidence — each in a file that defines that one tool; no other tool file reads through it.
        var readers = tools.Where(f => File.ReadAllText(f).Contains("Intake.Read(", StringComparison.Ordinal))
            .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "AgentAssessmentRunTools.Evidence.cs", "AgentEntityDocumentTools.cs" }, readers);
        Assert.All(readers, n => Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(
            File.ReadAllText(Path.Combine(root, "GUIClient", "Agents", "Core", "Tools", n!)), "new AgentEditTool\\(").Count));
        Assert.Contains("\"attach_assessment_evidence\"", File.ReadAllText(Path.Combine(root, "GUIClient", "Agents", "Core", "Tools",
            "AgentAssessmentRunTools.Evidence.cs")));
        Assert.DoesNotContain(typeof(IAgentAssessmentEvidenceStore).GetMethods(), m => m.GetParameters().Any(p => p.ParameterType == typeof(Uri)));
        // The evidence client (whose upload reads a path and whose delete removes evidence) is named only by the read tools'
        // services, which list evidence; every edit tool holds the narrow store.
        Assert.Equal(new[] { "AgentReadToolCatalog.cs" }, tools.Where(f => File.ReadAllText(f).Contains("IAssessmentEvidenceService",
            StringComparison.Ordinal)).Select(Path.GetFileName));
    }

    [Fact]
    public async Task TestTheToolsDocumentStoreUploadsBytesAndNeverAPath()
    {
        var documents = Substitute.For<IEntityDocumentsService>();
        var content = AgentTestPdf.Simple();

        await new AgentEntityDocumentStore(documents).UploadAsync(5, "manual.pdf", content);

        await documents.Received(1).UploadDocumentAsync(5, "manual.pdf", content);
        await documents.DidNotReceive().UploadDocumentAsync(Arg.Any<int>(), Arg.Any<Uri>());
        await documents.DidNotReceive().DeleteDocumentAsync(Arg.Any<int>(), Arg.Any<string>());
    }

    [Theory]
    [InlineData("var bytes = File.ReadAllBytes(name);")]
    [InlineData("using static System.IO.File; var b = ReadAllBytes(x);")]
    [InlineData("await documents.UploadDocumentAsync(id, new Uri(path));")]
    [InlineData("RandomAccess.Read(handle, buffer, 0);")]
    [InlineData("IEntityDocumentsService documents")]
    [InlineData("new FileInfo(x).Length")]
    public void TestTheDiskRuleCatchesEachWayIntoTheDisk(string source)
    {
        Assert.NotEmpty(DiskTokensIn(source));
    }

    // ---- T521 review: each layer of the name check on its own ---------------------------------------------------------

    [Theory]
    [InlineData("a/b.pdf")]
    [InlineData("a\\b.pdf")]
    [InlineData("C:x.pdf")]
    [InlineData("..pdf")]
    [InlineData("../x.pdf")]
    [InlineData(".hidden.pdf")]
    [InlineData("CON.pdf")]
    [InlineData("x.txt")]
    [InlineData(".pdf")]
    public void TestTheIntakeAcceptsOnlyAPlainPdfName(string fileName)
    {
        // The bare-name rule on its own; and the folder's answer to each is the one uniform refusal.
        Assert.False(AgentIntakeFolder.IsAcceptedName(fileName));
        Assert.Equal(CannotAttach, Assert.Throws<AgentToolException>(() => AgentTestIntake.Shared.Read(fileName)).Status);
        Assert.True(AgentIntakeFolder.IsAcceptedName("process-manual.pdf"));
    }

    // ---- T521 review: the opened file is the file checked ------------------------------------------------------------

    [Fact]
    public void TestAFileSwappedForALinkBetweenTheCheckAndTheOpenIsRefused()
    {
        // Regular when checked, a link to a file outside while opened, regular again right after. The outside file has the
        // same size, so only the open handle's modification time gives it away.
        using var outside = AgentTestIntake.Fresh(("secret.pdf", AgentTestPdf.Simple("/Lang (pt)")));
        using var temp = AgentTestIntake.Fresh(("manual.pdf", AgentTestPdf.Simple("/Lang (en)")));
        File.SetLastWriteTimeUtc(Path.Combine(outside.Path, "secret.pdf"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var file = Path.Combine(temp.Path, "manual.pdf");
        var original = File.ReadAllBytes(file);
        var reasons = new List<string>();
        var folder = temp.Folder.WithHooks(
            _ => { File.Delete(file); File.CreateSymbolicLink(file, Path.Combine(outside.Path, "secret.pdf")); },
            _ => { File.Delete(file); File.WriteAllBytes(file, original); }, refusalLog: reasons.Add);

        Assert.Equal(CannotAttach, Assert.Throws<AgentToolException>(() => folder.Read("manual.pdf")).Status);
        Assert.Contains(reasons, r => r.Contains("changed while it was being opened", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TestAFifoSwappedInIsRefusedInTimeInsteadOfBlocking()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "FIFOs are a POSIX file type.");
        using var temp = AgentTestIntake.Fresh(("manual.pdf", AgentTestPdf.Simple()));
        var file = Path.Combine(temp.Path, "manual.pdf");
        var reasons = new List<string>();
        var folder = temp.Folder.WithHooks(_ =>
        {
            File.Delete(file);
            using var mkfifo = System.Diagnostics.Process.Start("mkfifo", file);
            mkfifo.WaitForExit();
        }, null, TimeSpan.FromMilliseconds(500), refusalLog: reasons.Add);
        try
        {
            var read = Task.Run(() => folder.Read("manual.pdf"));
            var refusal = await Assert.ThrowsAsync<AgentToolException>(() => read.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(CannotAttach, refusal.Status);
            Assert.Contains(reasons, r => r.Contains("in time", StringComparison.Ordinal));
        }
        finally
        {
            // Release the open still waiting for a writer, so no thread stays blocked after the test.
            var release = Task.Run(() =>
            {
                using var writer = new FileStream(file, FileMode.Open, FileAccess.Write);
            });
            await Task.WhenAny(release, Task.Delay(TimeSpan.FromSeconds(2)));
        }
    }
}

/// <summary>T521: the PDF inspector, on its own.</summary>
public class AgentPdfInspectorTest
{
    [Theory]
    [InlineData("/OpenAction << /S /JavaScript /JS (app.alert(1)) >>")]
    [InlineData("/OpenAction 5 0 R")]
    [InlineData("/Names << /EmbeddedFiles 9 0 R >>")]
    [InlineData("/Names << /J#61vaScript 9 0 R >>")]
    [InlineData("/AA << /O 7 0 R >>")]
    [InlineData("/AcroForm << /XFA 8 0 R >>")]
    public void TestAScriptAnActionOrAnEmbeddedFileIsRefused(string catalogExtra)
    {
        var refusal = Assert.Throws<AgentToolException>(() => AgentPdfInspector.Inspect(AgentTestPdf.Simple(catalogExtra)));
        Assert.Equal(AgentToolErrors.Refused, refusal.Status);
    }

    [Fact]
    public void TestWhatHidesInACompressedObjectStreamIsSeenAndItsPagesCounted()
    {
        Assert.Equal(1, AgentPdfInspector.Inspect(AgentTestPdf.Compressed()).Pages);
        Assert.Throws<AgentToolException>(() => AgentPdfInspector.Inspect(AgentTestPdf.Compressed("/AA << /O 7 0 R >>")));
    }

    [Theory]
    [InlineData("no-page")]
    [InlineData("encrypted")]
    [InlineData("no-end")]
    [InlineData("no-header")]
    public void TestAFileThatIsNotACompleteInspectablePdfIsInvalid(string kind)
    {
        var content = kind switch
        {
            "no-page" => AgentTestPdf.Simple(withPage: false),
            "encrypted" => AgentTestPdf.Simple(trailerExtra: "/Encrypt 6 0 R"),
            "no-end" => AgentTestPdf.Simple()[..^7],
            _ => AgentTestPdf.Simple()[1..]
        };

        Assert.Equal(AgentToolErrors.Invalid, Assert.Throws<AgentToolException>(() => AgentPdfInspector.Inspect(content)).Status);
    }

    [Fact]
    public void TestAPlainPdfWithADestinationAsItsOpeningViewIsAccepted()
    {
        Assert.Equal(1, AgentPdfInspector.Inspect(AgentTestPdf.Simple("/OpenAction [3 0 R /Fit]")).Pages);
        Assert.Equal(1, AgentPdfInspector.Inspect(AgentTestPdf.Simple()).Pages);
    }

    // ---- T521 review: streams, read the way a reader reads them --------------------------------------------------------

    private const string ObjectStream = "/Type /ObjStm /N 1 /First 5 /Filter /FlateDecode";

    private static AgentToolException Refusal(byte[] pdf) => Assert.Throws<AgentToolException>(() => AgentPdfInspector.Inspect(pdf));

    [Fact]
    public void TestAScriptInAnObjectStreamIsFoundWhateverItsZlibWindow()
    {
        Assert.Equal(AgentToolErrors.Refused, Refusal(AgentTestPdfStreams.WithStream(ObjectStream,
            AgentTestPdfStreams.Zlib(AgentTestPdfStreams.HiddenScript))).Status);                    // the control
        Assert.Equal(AgentToolErrors.Refused, Refusal(AgentTestPdfStreams.WithStream(ObjectStream,
            AgentTestPdfStreams.Zlib(AgentTestPdfStreams.HiddenScript, cmf: 0x58))).Status);         // an 8K window
    }

    [Theory]
    [InlineData(" \r\n")]
    [InlineData("\t\n")]
    [InlineData("\r")]
    public void TestAScriptInAnObjectStreamIsFoundWhateverFollowsTheStreamKeyword(string afterKeyword)
    {
        var pdf = AgentTestPdfStreams.WithStream(ObjectStream, AgentTestPdfStreams.Zlib(AgentTestPdfStreams.HiddenScript), afterKeyword);

        Assert.Equal(AgentToolErrors.Refused, Refusal(pdf).Status);
    }

    [Fact]
    public void TestAStreamKeywordNotFollowedByAnEndOfLineIsRefused()
    {
        var pdf = AgentTestPdfStreams.WithStream(ObjectStream, AgentTestPdfStreams.Zlib(AgentTestPdfStreams.HiddenScript), "x\n");

        Assert.Equal(AgentToolErrors.Invalid, Refusal(pdf).Status);
    }

    [Fact]
    public void TestAnEndstreamInsideTheDataDoesNotHideWhatFollowsIt()
    {
        // A stored block whose bytes say "endstream" before the script: the declared length is read, not the first match.
        var stored = AgentTestPdfStreams.Stored(System.Text.Encoding.Latin1.GetBytes("endstream padding ")
            .Concat(AgentTestPdfStreams.HiddenScript).ToArray());
        Assert.Equal(AgentToolErrors.Refused, Refusal(AgentTestPdfStreams.WithStream(ObjectStream, stored)).Status);
        // With no length to read, the cut at the first "endstream" no longer inflates completely: refused, never skipped.
        Assert.Equal(AgentToolErrors.Invalid, Refusal(AgentTestPdfStreams.WithStream(ObjectStream, stored, length: "99 0 R")).Status);
    }

    [Theory]
    [InlineData("ASCIIHexDecode")]
    [InlineData("AHx")]
    [InlineData("ASCII85Decode")]
    [InlineData("A85")]
    [InlineData("LZWDecode")]
    [InlineData("LZW")]
    [InlineData("RunLengthDecode")]
    [InlineData("RL")]
    [InlineData("Crypt")]
    [InlineData("NoSuchFilter")]
    public void TestAFilterOtherThanFlateOrAnImageCodecIsRefusedByDesign(string filter)
    {
        var pdf = AgentTestPdfStreams.WithStream("/Filter /" + filter, "414243>"u8.ToArray());

        Assert.Equal(AgentToolErrors.Invalid, Refusal(pdf).Status);
    }

    [Theory]
    [InlineData("/Filter [/FlateDecode /ASCIIHexDecode]")]
    [InlineData("/Filter [/FlateDecode /FlateDecode]")]
    [InlineData("/F#69lter /AHx")]
    public void TestChainedOrDisguisedFiltersAreRefused(string dictionary)
    {
        var pdf = AgentTestPdfStreams.WithStream(dictionary, AgentTestPdfStreams.Zlib("abc"u8.ToArray()));

        Assert.Equal(AgentToolErrors.Invalid, Refusal(pdf).Status);
    }

    [Fact]
    public void TestATruncatedOrMismeasuredStreamIsRefused()
    {
        var data = AgentTestPdfStreams.Zlib(AgentTestPdfStreams.HiddenScript.Concat(new byte[4000]).ToArray());

        Assert.Equal(AgentToolErrors.Invalid, Refusal(AgentTestPdfStreams.WithStream("/Filter /FlateDecode", data[..^9])).Status);
        Assert.Equal(AgentToolErrors.Invalid, Refusal(AgentTestPdfStreams.WithStream("/Filter /FlateDecode", data,
            length: (data.Length - 3).ToString())).Status);
    }

    [Fact]
    public void TestAnUnfilteredStreamWhoseLengthMissesEndstreamIsRefused()
    {
        var pdf = AgentTestPdfStreams.WithStream("/Type /Metadata /Subtype /XML", "abcdef"u8.ToArray(), length: "3");

        Assert.Equal(AgentToolErrors.Invalid, Refusal(pdf).Status);
    }

    [Fact]
    public void TestAWordShapedPdfIsAcceptedAndItsBinaryDataIsNotReadForNames()
    {
        Assert.Equal(1, AgentPdfInspector.Inspect(AgentTestPdfStreams.WordLike()).Pages);
    }

    [Fact]
    public void TestTheRepositorysOwnPdfIsAccepted()
    {
        // A real file (pdf-lib, with object streams and a cross-reference stream) kept in the repository's docs.
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var pdf = File.ReadAllBytes(Path.Combine(root, "docs", "methodology", "migr-ti-ia-guide.pdf"));

        Assert.True(AgentPdfInspector.Inspect(pdf).Pages > 0);
    }

    [Fact]
    public void TestEveryPdfOfAManualSampleFolderIsAccepted()
    {
        // Manual check over real documents that stay out of the repository: NETRISK_PDF_SAMPLES_DIR names a folder.
        var folder = Environment.GetEnvironmentVariable("NETRISK_PDF_SAMPLES_DIR");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "NETRISK_PDF_SAMPLES_DIR is not set.");
        var refused = new List<string>();
        var slowest = TimeSpan.Zero;
        var total = System.Diagnostics.Stopwatch.StartNew();
        var files = Directory.GetFiles(folder!, "*.pdf");
        foreach (var file in files)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                AgentPdfInspector.Inspect(bytes);
                if (clock.Elapsed > slowest) slowest = clock.Elapsed;
            }
            catch (AgentToolException ex)
            {
                refused.Add(Path.GetFileName(file) + ": " + ex.Message);
            }
        }
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{files.Length} files, {total.Elapsed.TotalMilliseconds:0} ms in all, slowest inspection {slowest.TotalMilliseconds:0} ms");
        Assert.True(refused.Count == 0, string.Join(Environment.NewLine, refused));
    }

    // ---- T521 review: budgets, each refusing the file when exceeded ------------------------------------------------------

    [Fact]
    public void TestManySmallStreamsWithIndirectLengthsAreInspectedQuickly()
    {
        // Each indirect /Length is found in an index built once, not by a search of the whole file per stream.
        var pdf = AgentTestPdfStreams.ManyStreams(AgentPdfInspector.MaxStreams, indirect: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Equal(1, AgentPdfInspector.Inspect(pdf).Pages);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
    }

    [Fact]
    public void TestMoreStreamsOrObjectsThanTheBudgetAreRefused()
    {
        Assert.Contains("streams", Refusal(AgentTestPdfStreams.ManyStreams(AgentPdfInspector.MaxStreams + 1, indirect: false)).Message);
        Assert.Contains("objects", Refusal(AgentTestPdfStreams.ManyObjects(AgentPdfInspector.MaxObjects + 1)).Message);
    }

    [Fact]
    public void TestAnInspectionPastItsTimeBudgetIsRefused()
    {
        var refusal = Assert.Throws<AgentToolException>(() =>
            AgentPdfInspector.Inspect(AgentTestPdfStreams.WordLike(), TimeSpan.Zero, default));

        Assert.Equal(AgentToolErrors.Invalid, refusal.Status);
        Assert.Contains("longer than", refusal.Message);
    }

    [Fact]
    public void TestALengthReferenceCycleOrChainIsRefused()
    {
        var data = "abc"u8.ToArray();
        var cycle = AgentTestPdfStreams.WithStream("/Type /Metadata", data, length: "7 0 R",
            extraObjects: "7 0 obj 8 0 R endobj\n8 0 obj 7 0 R endobj\n");
        var chain = AgentTestPdfStreams.WithStream("/Type /Metadata", data, length: "7 0 R", extraObjects:
            string.Concat(Enumerable.Range(7, 6).Select(i => $"{i} 0 obj {i + 1} 0 R endobj\n")) + "13 0 obj 3 endobj\n");
        var direct = AgentTestPdfStreams.WithStream("/Type /Metadata", data, length: "7 0 R", extraObjects: "7 0 obj 3 endobj\n");

        Assert.Contains("refers back", Refusal(cycle).Message);
        Assert.Contains("references", Refusal(chain).Message);
        Assert.Equal(1, AgentPdfInspector.Inspect(direct).Pages);
    }

    [Theory]
    [InlineData("/Names << /Dests << >> >> /URI (https://host/AA/x)")]
    [InlineData("/Info << /Title (see /JS/ notes) >>")]
    public void TestANameInsideAStringIsStillReadSoSomeBenignFilesAreRefused(string catalogExtra)
    {
        // By design (S55, T521 residuals): string contents are not skipped, so a reader and the inspector never disagree
        // about where a string ends; the price is refusing these benign files.
        Assert.Equal(AgentToolErrors.Refused, Refusal(AgentTestPdf.Simple(catalogExtra)).Status);
    }
}
