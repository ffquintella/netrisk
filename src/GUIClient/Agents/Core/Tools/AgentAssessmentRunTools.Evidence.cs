using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using Model.Assessments;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// The answer of <c>attach_assessment_evidence</c> (M88, T565, S74): what happened, the run and question, the file's server
/// name, the agent's own file name (its last segment), the size and the SHA-256 of what was sent, and the run's new answers
/// version. Never the content, never a path.
/// </summary>
/// <param name="Outcome">created or already_exists.</param>
public sealed record AgentAssessmentEvidenceResult(string Outcome, string ItemType, int ItemId, int QuestionId, string UniqueName,
    string FileName, long Size, string Sha256, string? AnswersVersion);

/// <summary>
/// M88 (T565, S74 D9): <c>attach_assessment_evidence</c> — one local PDF of up to 20 MiB attached as the evidence of one
/// answer, through the T522 reader and PDF check unchanged and the run viewer's own upload (chunk staging, then
/// <c>POST runs/{runId}/questions/{qid}/evidence</c>). Everything about the run is checked before the disk is touched; each
/// attempt that reaches the file spends one write; the bytes read once are hashed, shown and sent, and read and hashed again
/// at the write. Nothing is overwritten or deleted.
/// </summary>
public static partial class AgentAssessmentRunTools
{
    public const string EvidenceFileField = EvidenceFieldPrefix + "file";
    public const string EvidencePathField = EvidenceFieldPrefix + "path";
    public const string EvidenceAskedPathField = EvidenceFieldPrefix + "path_as_asked";
    public const string EvidenceAlreadyAttachedField = EvidenceFieldPrefix + "already_attached";
    public const string EvidenceSizeField = EvidenceFieldPrefix + "size";
    public const string EvidenceHashField = EvidenceFieldPrefix + "sha256";
    public const string EvidencePagesField = EvidenceFieldPrefix + "pages_estimated";
    public const string EvidenceRunField = EvidenceFieldPrefix + "run";
    public const string EvidenceQuestionField = EvidenceFieldPrefix + "question";
    public const string EvidenceCountField = EvidenceFieldPrefix + "count";
    public const string DownloadImpactField = ImpactPrefix + "download";
    public const string AfterSubmitImpactField = ImpactPrefix + "after_submit";

    /// <summary>Dialog line (three <c>Localization*.resx</c>): what NetRisk does with the file once attached.</summary>
    public const string EvidenceSideEffectsKey = "AgentAttachEvidenceSideEffectsMSG";

    /// <summary>Dialog line (three <c>Localization*.resx</c>) when the same file is already attached: approving sends nothing.</summary>
    public const string EvidenceAlreadyAttachedKey = "AgentAttachEvidenceAlreadyAttachedMSG";

    /// <summary>Every dialog key the run tools use (T566: each resolves in the three cultures).</summary>
    public static IReadOnlyList<string> DialogKeys { get; } = new[]
    {
        AnswersSideEffectsKey, EvidenceSideEffectsKey, EvidenceAlreadyAttachedKey, SubmitSideEffectsKey, AckSubmitReadOnlyKey,
        AckSubmitFindingsKey, DeleteEvidenceSideEffectsKey, AckDeleteEvidencePermanentKey, AckDeleteLastEvidenceKey
    };

    public static IAgentTool AttachEvidence(AgentEditServices s) => new AgentEditTool("attach_assessment_evidence",
        "Attach one PDF of this computer's local disk as evidence of one answer of an open assessment run, as the run " +
        "viewer's Attach button does. Give its absolute local path in 'file' (no network share, URL or device), or only a " +
        $"file name when the user set an intake folder ({AgentIntakeFolder.EnvironmentVariable}; with " +
        $"{AgentIntakeFolder.FolderOnlyVariable} set, only such a name). The question must be shown by its rule and hold " +
        $"fewer than {AssessmentEvidencePolicy.MaxEvidencePerAnswer} files. NetRisk reads the file once, accepts a PDF of at " +
        $"most {AssessmentEvidencePolicy.MaxEvidenceBytes / (1024 * 1024)} MiB that its structural check accepts, and shows " +
        "the user its real path, size, SHA-256, the run and the question before anything is sent; the user approves every " +
        "file. Any file NetRisk cannot attach is answered cannot_attach, with no reason; every attempt that reaches the file " +
        "spends one write of your access. The same file already attached is reported as already_exists. Nothing is " +
        "overwritten or deleted, and the run stays open.",
        AgentWritePermissions.Assessment,
        AgentSchema.Object(AgentSchema.Id("assessment_id", "The assessment id."), AgentSchema.Id("run_id", "The run id."),
            AgentSchema.Id("question_id", "The question whose answer the file is evidence of."),
            (AgentEntityDocumentTools.FileArgument, new JsonObject
            {
                ["type"] = "string", ["maxLength"] = AgentEntityDocumentTools.MaxFileArgumentLength,
                ["description"] = "The PDF's absolute local path, or its name in the intake folder. Its file name is stored " +
                                  "as the evidence's name. " + AgentEditToolCatalog.StoredAsUserText
            }, true)),
        async (call, args, ct) =>
        {
            var assessmentId = args.Id("assessment_id");
            var runId = args.Id("run_id");
            var questionId = args.Id("question_id");
            var argument = args.Raw(AgentEntityDocumentTools.FileArgument, AgentEntityDocumentTools.MaxFileArgumentLength)
                           ?? throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'file' is required. Nothing was written.");
            var store = s.AssessmentEvidence ?? throw new AgentToolException("unavailable",
                "This NetRisk client cannot attach evidence. Nothing was written.");
            if (!s.Intake.IsConfigured) throw AgentIntakeFolder.NotConfiguredError(s.Intake);

            // The run, the question, its rule, its file count and the PDF type first: before the disk is touched, an answer
            // about the run never depends on the file.
            var run = FreshRun(s, assessmentId, runId);
            await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForRun(run), edit: true, ct);
            EnsureOpen(run);
            var question = (s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                           .FirstOrDefault(q => q.Id == questionId) ?? throw AgentToolErrors.NotFoundError("question in this assessment");
            var answers = await ReadAnswersAsync(s, run);
            if (!IsVisible(question, answers.Current))
                throw RefusedByRule($"Question #{Count(questionId)} is hidden by its show/hide rule in this run, so it takes no evidence.");
            var listed = (await store.ListAsync(runId) ?? throw AgentToolErrors.NoAnswerError())
                .Where(e => e.QuestionId == questionId).ToList();
            if (listed.Count >= AssessmentEvidencePolicy.MaxEvidencePerAnswer)
                throw RefusedByRule($"This answer already holds {AssessmentEvidencePolicy.MaxEvidencePerAnswer} files, the most it may.");
            if (!await store.AcceptsPdfAsync())
                throw RefusedByRule("NetRisk's server lists no PDF file type, so it takes no PDF evidence.");

            // Every attempt that reaches the file spends a write of the lease, so the disk cannot be probed freely.
            if (call.TrySpendWrite?.Invoke() != true)
                throw new AgentToolException(AgentEntityDocumentTools.BudgetSpent,
                    "This access has used its write budget. Nothing was written; ask the user for access again.");

            // Read once, off the UI thread, at evidence's 20 MiB limit; every refusal is the same answer.
            var (read, pdf) = await Task.Run(() =>
            {
                var intake = s.Intake.Read(argument, AssessmentEvidencePolicy.MaxEvidenceBytes);
                // PDF only: the type the server files it under comes from the name.
                if (!intake.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) throw s.Intake.Refuse("not named .pdf");
                try
                {
                    return (intake, s.InspectPdf(intake.Content, ct));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw s.Intake.Refuse("PDF check: " + (ex is AgentToolException ? ex.Message : "unexpected " + ex.GetType().Name));
                }
            }, ct);
            var storedName = AssessmentEvidencePolicy.NormalizeFileName(read.Name) ?? throw s.Intake.Refuse("no usable name");

            // Idempotence: the same name with the same bytes is already there; the same name with other bytes is refused.
            // An identical file still goes before the user: nothing about it reaches the agent without the dialog.
            string? alreadyAttached = null;
            foreach (var same in listed.Where(e => e.Name == storedName && e.Size == read.Content.LongLength))
                if (Sha256(await store.ContentAsync(runId, same.UniqueName)) == read.Sha256)
                    alreadyAttached = same.UniqueName;
            if (alreadyAttached is null && listed.Any(e => e.Name == storedName))
                throw s.Intake.Refuse("evidence with that name and other content is attached (never replaced)");

            var changes = new List<AgentFieldChange>
            {
                new(EvidenceFileField, null, AgentLocalPath.Shown(read.Name)),
                new(EvidencePathField, null, AgentLocalPath.Shown(read.RealPath))
            };
            if (read.AskedPath is { } asked) changes.Add(new AgentFieldChange(EvidenceAskedPathField, null, AgentLocalPath.Shown(asked)));
            if (alreadyAttached is { } attachedAs)
                changes.Add(new AgentFieldChange(EvidenceAlreadyAttachedField, null,
                    "yes, as " + AgentWriteDisplay.Line(attachedAs) + ": approving sends nothing"));
            changes.AddRange(new List<AgentFieldChange>
            {
                new(EvidenceSizeField, null, read.Content.LongLength.ToString("N0", CultureInfo.InvariantCulture) + " bytes"),
                new(EvidenceHashField, null, read.Sha256[..AgentEntityDocumentTools.ShownHashLength] + "…"),
                new(EvidencePagesField, null, pdf.Pages.ToString(CultureInfo.InvariantCulture) + " (estimated)"),
                new(EvidenceRunField, null, await RunTargetAsync(s, call, run, ct)),
                new(EvidenceQuestionField, null, "p" + Count(question.PageNumber) + " · " + Count(question.Order) + " — " +
                                                 AgentStructureText.Line(question.Question) + " (#" + Count(questionId) + ")"),
                new(EvidenceCountField, null, Count(listed.Count + (alreadyAttached is null ? 1 : 0)) + " of " +
                                              Count(AssessmentEvidencePolicy.MaxEvidencePerAnswer) + " files on this answer"),
                new(DownloadImpactField, null,
                    "whoever holds the assessments permission and may see this run can download the file"),
                new(AfterSubmitImpactField, null, "once the run is submitted the file can no longer be removed")
            });

            var fileName = read.Name;
            var size = read.Content.LongLength;
            var hash = read.Sha256;
            return AgentEditPlan.NewItems(AgentItemKinds.AssessmentRun, storedName, changes, async (plan, cancellation) =>
            {
                // The file on disk must still be the one the user approved, at the same real path; what is sent is the bytes
                // read before asking.
                AgentIntakeFile again;
                try
                {
                    again = await Task.Run(() => s.Intake.Read(argument, AssessmentEvidencePolicy.MaxEvidenceBytes), cancellation);
                }
                catch (AgentToolException)
                {
                    throw EvidenceChanged();
                }
                if (again.Sha256 != hash || again.RealPath != read.RealPath || Sha256(read.Content) != hash) throw EvidenceChanged();

                // Already attached: the user saw it, approving sends nothing; only now is the agent told.
                if (alreadyAttached is { } existing)
                {
                    plan.ReportResult(new AgentAssessmentEvidenceResult(AlreadyExists, AgentItemKinds.AssessmentRun, runId,
                            questionId, existing, fileName, size, hash, answers.Version), Array.Empty<AgentItemRef>(),
                        $"assessment {assessmentId} run {runId} question {questionId} evidence {existing}: already attached, nothing sent");
                    return;
                }

                // The run as the user saw it: still visible, open, the question still shown, still room and no file of that
                // name. A classification view of its own, not the call's.
                var classification = call.ClassificationAfterApproval();
                var fresh = FreshRun(s, assessmentId, runId);
                await classification.EnsureVisibleAsync(AgentItemLinks.ForRun(fresh), edit: true, cancellation);
                EnsureOpen(fresh);
                var stillQuestion = (s.Assessments.GetAssessmentQuestions(assessmentId) ?? throw AgentToolErrors.NoAnswerError())
                    .FirstOrDefault(q => q.Id == questionId);
                if (stillQuestion is null || !IsVisible(stillQuestion, (await ReadAnswersAsync(s, fresh)).Current))
                    throw AgentEditArgs.ChangedSincePrepared("get_assessment_structure");
                var now = (await store.ListAsync(runId) ?? throw AgentToolErrors.NoAnswerError()).Where(e => e.QuestionId == questionId).ToList();
                if (now.Count >= AssessmentEvidencePolicy.MaxEvidencePerAnswer || now.Any(e => e.Name == storedName))
                    throw new AgentToolException(AgentToolErrors.Stale,
                        "Evidence was attached to this answer after your change was prepared. Nothing was written; call again to " +
                        "have it compared.");

                AssessmentAnswerEvidence created;
                try
                {
                    created = await store.UploadAsync(runId, questionId, fileName, read.Content);
                }
                catch (Exception ex) when (IsEvidenceUnconfirmed(ex))
                {
                    // No answer is not "nothing happened": the completing request may have landed. Look before answering.
                    created = await EvidenceLandedAsync(store, runId, questionId, storedName, size)
                              ?? throw new AgentToolException(WriteUnconfirmed,
                                  "The upload did not answer and the file is not listed now, so NetRisk cannot tell whether it " +
                                  "was attached. Do not assume nothing changed: call again — if it landed, it is reported as " +
                                  "already_exists.") { MayHaveLanded = true };
                }
                catch (InvalidParameterException)
                {
                    throw s.Intake.Refuse("the evidence client refused the size");
                }
                catch (InvalidHttpRequestException)
                {
                    throw new AgentToolException(AgentToolErrors.Refused,
                        "NetRisk's server refused this evidence. Nothing was written.");
                }
                catch (DataNotFoundException)
                {
                    throw AgentToolErrors.NotFoundError("run of this assessment");
                }

                plan.ReportResult(new AgentAssessmentEvidenceResult(Created, AgentItemKinds.AssessmentRun, runId, questionId,
                        created.UniqueName, fileName, size, hash, (await TryReadAnswersAsync(s, fresh))?.Version),
                    new[] { plan.Item },
                    $"assessment {assessmentId} run {runId} question {questionId} evidence {created.UniqueName}: {size} bytes, " +
                    $"sha256 {hash[..AgentEntityDocumentTools.ShownHashLength]}",
                    changes.Select(c => c.Field).ToList());
            }, alreadyAttached is null ? EvidenceSideEffectsKey : EvidenceAlreadyAttachedKey, itemId: runId,
                writeBudgetSpent: true, movesVersion: false, guardsInFlight: true);
        }, createsItems: true, resultType: typeof(AgentAssessmentEvidenceResult));

    /// <summary>A failure that is not the server's answer: no status, a dropped connection, a time-out.</summary>
    private static bool IsEvidenceUnconfirmed(Exception ex) =>
        ex is RestComunicationException or TaskCanceledException or TimeoutException or OperationCanceledException
            || ex is HttpRequestException { StatusCode: null };

    private static async Task<AssessmentAnswerEvidence?> EvidenceLandedAsync(IAgentAssessmentEvidenceStore store, int runId,
        int questionId, string name, long size)
    {
        try
        {
            return (await store.ListAsync(runId)).LastOrDefault(e => e.QuestionId == questionId && e.Name == name && e.Size == size);
        }
        catch (Exception ex)
        {
            Skipped("the evidence read back", ex);
            return null;
        }
    }

    private static string Sha256(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static AgentToolException EvidenceChanged() => new(AgentToolErrors.Stale,
        "The file changed, or was removed, after the user was shown it. Nothing was sent; call again to have the current " +
        "file shown.");
}
