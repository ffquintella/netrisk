using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using GUIClient.Agents.ReadTools;
using Model.Entities;
using Model.Exceptions;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// The answer of <c>attach_entity_document</c> (T521): the process's id, the document's server name, the agent's own file
/// name, the size and the SHA-256 of what was sent. Never the content, never a path.
/// </summary>
/// <param name="Outcome">created or already_exists.</param>
public sealed record AgentEntityDocumentResult(string Outcome, string ItemType, int ItemId, string UniqueName, string FileName,
    long Size, string Sha256);

/// <summary>
/// M79 (T521): <c>attach_entity_document</c> — one PDF of the user's intake folder (<see cref="AgentIntakeFolder"/>)
/// attached to a business process through the Entities screen's own calls (chunk staging, then
/// <c>POST /Entities/{id}/Documents</c>). The bytes read once are the bytes hashed, shown and sent; every attachment is
/// confirmed on screen; nothing is overwritten or deleted. The server decides entities_manage, the scope and the type.
/// M108 (T660) adds the list and the delete beside it (<c>AgentEntityDocumentTools.Deletion.cs</c>).
/// </summary>
public static partial class AgentEntityDocumentTools
{
    public const string FileArgument = "file";
    public const int MaxFileArgumentLength = 4096;

    /// <summary>The answer once the lease's write budget is used up (each attempt that reaches a file spends one).</summary>
    public const string BudgetSpent = "budget_spent";

    public const string FileField = "file";
    public const string PathField = "path";
    public const string AskedPathField = "path_as_asked";
    public const string AlreadyAttachedField = "already_attached";

    /// <summary>Dialog line (three <c>Localization*.resx</c>) when the same file is already attached: approving sends nothing.</summary>
    public const string AlreadyAttachedSideEffectsKey = "AgentAttachDocumentAlreadyAttachedMSG";
    public const string SizeField = "size";
    public const string HashField = "sha256";
    public const string PagesField = "pages_estimated";
    public const string EntityField = "entity";
    public const string EntityParentField = "entity_parent";

    /// <summary>Every field the dialog names, in order (the documents panel lights none of them).</summary>
    public static readonly IReadOnlyList<string> Fields =
        new[] { FileField, PathField, AskedPathField, AlreadyAttachedField, SizeField, HashField, PagesField, EntityField, EntityParentField };

    /// <summary>Dialog line (three <c>Localization*.resx</c>): what NetRisk does with the file once attached.</summary>
    public const string SideEffectsKey = "AgentAttachDocumentSideEffectsMSG";

    /// <summary>The upload's last step did not answer and the document is not listed: it may still land.</summary>
    public const string WriteUnconfirmed = "write_unconfirmed";

    /// <summary>How many hex digits of the SHA-256 the dialog shows.</summary>
    public const int ShownHashLength = 16;

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return new AgentEditTool("attach_entity_document",
            "Attach one PDF of this computer's local disk to a business process as documentation, as the Entities screen's " +
            "documents panel does. Give its absolute local path in 'file' (no network share, URL or device), or only a file " +
            $"name when the user set an intake folder ({AgentIntakeFolder.EnvironmentVariable}). NetRisk reads it once, " +
            $"accepts a PDF of at most {AgentIntakeFolder.MaxFileBytes / (1024 * 1024)} MiB that its structural check " +
            "accepts, and shows the user its real path, size, SHA-256 and the process before anything is sent; the user " +
            "approves every file. Any file NetRisk cannot attach is answered cannot_attach, with no reason; every attempt " +
            "that reaches the file spends one write of your access. The same file already attached is reported as " +
            "already_exists. Nothing is overwritten or deleted.",
            AgentWritePermissions.AttachEntityDocument,
            AgentSchema.Object(AgentSchema.Id("entity_id", "The business process."),
                (AgentEditArgs.VersionArgument, new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                    ["description"] = "The process's 'version' from get_entity. A stale version is refused: read again."
                }, true),
                (FileArgument, new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = MaxFileArgumentLength,
                    ["description"] = "The PDF's absolute local path, or its name in the intake folder. Its file name is " +
                                      "stored as the document's name. " + AgentEditToolCatalog.StoredAsUserText
                }, true)),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var version = args.Version();
                var argument = args.Raw(FileArgument, MaxFileArgumentLength)
                               ?? throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'file' is required. Nothing was written.");
                var documents = s.Documents ?? throw new AgentToolException("unavailable",
                    "This NetRisk client cannot attach documents. Nothing was written.");
                if (!s.Intake.IsConfigured) throw AgentIntakeFolder.NotConfiguredError(s.Intake);

                // The process first, before the disk is touched: an answer about the process never depends on the file.
                var all = await call.Classification.ReadEntitiesAsync(s.Entities, ct);
                var entity = all.FirstOrDefault(e => e.Id == id) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
                if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
                if (!EntityDocumentPolicy.IsDocumentable(entity.DefinitionName))
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        "Only a business process carries documents. Nothing was written.");
                var parentVersion = entity.Parent is { } pid && all.FirstOrDefault(e => e.Id == pid) is { } parent
                    ? AgentVersions.Entity(parent) : null;
                var listed = await documents.ListAsync(id);
                if (listed.Count >= EntityDocumentPolicy.MaxDocumentsPerEntity)
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        $"This process already carries {EntityDocumentPolicy.MaxDocumentsPerEntity} documents, the most it may. Nothing was written.");

                // Every attempt that reaches the file spends a write of the lease, so the disk cannot be probed freely.
                if (call.TrySpendWrite?.Invoke() != true)
                    throw new AgentToolException(BudgetSpent,
                        "This access has used its write budget. Nothing was written; ask the user for access again.");

                // Read once, off the UI thread, within the inspector's time budget; every refusal is the same answer.
                var (file, pdf) = await Task.Run(() =>
                {
                    var read = s.Intake.Read(argument);
                    try
                    {
                        return (read, s.InspectPdf(read.Content, ct));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Any failure of the check, foreseen or not, is the same answer: its kind would describe the file.
                        throw s.Intake.Refuse("PDF check: " + (ex is AgentToolException ? ex.Message : "unexpected " + ex.GetType().Name));
                    }
                }, ct);

                // Idempotence: the same name with the same bytes is already there; the same name with other bytes is refused.
                // An identical file still goes before the user: nothing about it reaches the agent without the dialog.
                string? alreadyAttached = null;
                foreach (var same in listed.Where(d => d.Name == file.Name && d.Size == file.Content.LongLength))
                    if (Sha256(await documents.ContentAsync(id, same.UniqueName)) == file.Sha256)
                        alreadyAttached = same.UniqueName;
                if (alreadyAttached is null && listed.Any(d => d.Name == file.Name))
                    throw s.Intake.Refuse("a document with that name and other content is attached (never replaced)");

                var changes = new List<AgentFieldChange>
                {
                    new(FileField, null, AgentLocalPath.Shown(file.Name)),
                    new(PathField, null, AgentLocalPath.Shown(file.RealPath))
                };
                if (file.AskedPath is { } asked) changes.Add(new AgentFieldChange(AskedPathField, null, AgentLocalPath.Shown(asked)));
                if (alreadyAttached is { } attachedAs)
                    changes.Add(new AgentFieldChange(AlreadyAttachedField, null,
                        "yes, as document " + AgentWriteDisplay.Line(attachedAs) + ": approving sends nothing"));
                changes.AddRange(new List<AgentFieldChange>
                {
                    new(SizeField, null, file.Content.LongLength.ToString("N0", CultureInfo.InvariantCulture) + " bytes"),
                    new(HashField, null, file.Sha256[..ShownHashLength] + "…"),
                    new(PagesField, null, pdf.Pages.ToString(CultureInfo.InvariantCulture) + " (estimated)"),
                    new(EntityField, null, AgentEntityTools.Describe(all, id)),
                    new(EntityParentField, null, entity.Parent is { } p ? AgentEntityTools.Describe(all, p) : "no parent (root)")
                });

                return AgentEditPlan.NewItems(AgentItemKinds.EntityDocument, file.Name, changes, async (plan, cancellation) =>
                {
                    // The file on disk must still be the one the user approved, at the same real path; what is sent is the
                    // bytes read before asking.
                    AgentIntakeFile again;
                    try
                    {
                        again = await Task.Run(() => s.Intake.Read(argument), cancellation);
                    }
                    catch (AgentToolException)
                    {
                        throw FileChanged();
                    }
                    if (again.Sha256 != file.Sha256 || again.RealPath != file.RealPath) throw FileChanged();

                    // Already attached: the user saw it, approving sends nothing; only now is the agent told.
                    if (alreadyAttached is { } existing)
                    {
                        plan.ReportResult(new AgentEntityDocumentResult("already_exists", AgentItemKinds.EntityDocument, id,
                            existing, file.Name, file.Content.LongLength, file.Sha256), Array.Empty<AgentItemRef>(),
                            $"entity {id} document {existing}: already attached, nothing sent");
                        return;
                    }

                    // The process as the user saw it (name, parent), still visible and still without that document name.
                    // A classification view of its own, not the call's: it takes this post-approval read.
                    var classification = call.ClassificationAfterApproval();
                    var now = await classification.ReadEntitiesAsync(s.Entities, cancellation);
                    var fresh = now.FirstOrDefault(e => e.Id == id);
                    var freshParent = fresh?.Parent is { } fp ? now.FirstOrDefault(e => e.Id == fp) : null;
                    if (fresh is null || AgentVersions.Entity(fresh) != version
                        || (freshParent is null ? null : AgentVersions.Entity(freshParent)) != parentVersion)
                        throw AgentEditArgs.ChangedSincePrepared("get_entity");
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, cancellation);
                    if ((await documents.ListAsync(id)).Any(d => d.Name == file.Name))
                        throw new AgentToolException(AgentToolErrors.Stale,
                            "A document with that name was attached after your change was prepared. Nothing was written; call " +
                            "again to have it compared.");

                    EntityDocument created;
                    try
                    {
                        created = await documents.UploadAsync(id, file.Name, file.Content);
                    }
                    catch (Exception ex) when (IsUnconfirmed(ex))
                    {
                        // No answer is not "nothing happened": the completing request may have landed. Look before answering.
                        created = await LandedAsync(documents, id, file.Name, file.Content.LongLength)
                                  ?? throw new AgentToolException(WriteUnconfirmed,
                                      "The upload did not answer and the document is not listed now, so NetRisk cannot tell " +
                                      "whether it was attached. Do not assume nothing changed: call again — if it landed, it " +
                                      "is reported as already_exists.");
                    }

                    plan.ReportResult(new AgentEntityDocumentResult("created", AgentItemKinds.EntityDocument, id,
                            created.UniqueName, file.Name, file.Content.LongLength, file.Sha256), new[] { plan.Item },
                        $"entity {id} document {created.UniqueName}: {file.Content.LongLength} bytes, sha256 {file.Sha256[..ShownHashLength]}",
                        changes.Select(c => c.Field).ToList());
                }, alreadyAttached is null ? SideEffectsKey : AlreadyAttachedSideEffectsKey, itemId: id, writeBudgetSpent: true);
            }, createsItems: true, resultType: typeof(AgentEntityDocumentResult));
        yield return Delete(s);
    }

    /// <summary>A failure that is not the server's answer: no status, a dropped connection, a time-out.</summary>
    private static bool IsUnconfirmed(Exception ex) =>
        ex is RestComunicationException or TaskCanceledException or TimeoutException or OperationCanceledException
            || ex is HttpRequestException { StatusCode: null };

    private static async Task<EntityDocument?> LandedAsync(IAgentEntityDocumentStore documents, int id, string name, long size)
    {
        try
        {
            return (await documents.ListAsync(id)).LastOrDefault(d => d.Name == name && d.Size == size);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Sha256(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static AgentToolException FileChanged() => new(AgentToolErrors.Stale,
        "The file in the intake folder changed, or was removed, after the user was shown it. Nothing was sent; call again " +
        "to have the current file shown.");
}
