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
/// </summary>
public static class AgentEntityDocumentTools
{
    public const string FileField = "file";
    public const string SizeField = "size";
    public const string HashField = "sha256";
    public const string PagesField = "pages_estimated";
    public const string EntityField = "entity";
    public const string EntityParentField = "entity_parent";

    /// <summary>Every field the dialog names, in order (the documents panel lights none of them).</summary>
    public static readonly IReadOnlyList<string> Fields = new[] { FileField, SizeField, HashField, PagesField, EntityField, EntityParentField };

    /// <summary>Dialog line (three <c>Localization*.resx</c>): what NetRisk does with the file once attached.</summary>
    public const string SideEffectsKey = "AgentAttachDocumentSideEffectsMSG";

    /// <summary>The upload's last step did not answer and the document is not listed: it may still land.</summary>
    public const string WriteUnconfirmed = "write_unconfirmed";

    /// <summary>How many hex digits of the SHA-256 the dialog shows.</summary>
    public const int ShownHashLength = 16;

    public static IEnumerable<IAgentTool> Edits(AgentEditServices s)
    {
        yield return new AgentEditTool("attach_entity_document",
            "Attach one PDF from the user's document intake folder to a business process as documentation, as the " +
            "Entities screen's documents panel does. Name the file only (file_name), never a path: NetRisk reads it from " +
            $"the folder the user set ({AgentIntakeFolder.EnvironmentVariable}), checks it is a PDF of at most " +
            $"{AgentIntakeFolder.MaxFileBytes / (1024 * 1024)} MiB that its structural check accepts (it refuses files " +
            "naming scripts, actions or embedded files where it can read them, and any it cannot read), and shows " +
            "the user its name, size, SHA-256 and the process before anything is sent. The same file already attached is " +
            "reported as already_exists; a different file under an attached name is refused. Nothing is overwritten or deleted.",
            AgentWritePermissions.AttachEntityDocument,
            AgentSchema.Object(AgentSchema.Id("entity_id", "The business process."),
                (AgentEditArgs.VersionArgument, new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = AgentEditLimits.VersionLength,
                    ["description"] = "The process's 'version' from get_entity. A stale version is refused: read again."
                }, true),
                ("file_name", new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "string", ["maxLength"] = 128, ["pattern"] = "^[A-Za-z0-9_-][A-Za-z0-9_.-]*\\.[Pp][Dd][Ff]$",
                    ["description"] = "The name of one PDF file directly in the intake folder. " + AgentEditToolCatalog.StoredAsUserText
                }, true)),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var version = args.Version();
                var fileName = args.Identifier("file_name", 128)
                               ?? throw new AgentToolException(AgentToolErrors.Invalid, "Argument 'file_name' is required. Nothing was written.");
                var documents = s.Documents ?? throw new AgentToolException("unavailable",
                    "This NetRisk client cannot attach documents. Nothing was written.");
                if (!s.Intake.IsConfigured) throw AgentIntakeFolder.NotConfiguredError(s.Intake);

                // The file first, all of it local: read once; these bytes are what is inspected, hashed, shown and sent.
                // Off the UI thread whatever called it (the MCP server already serves on the thread pool), within the
                // inspector's own time budget.
                var (file, pdf) = await Task.Run(() =>
                {
                    var read = s.Intake.Read(fileName);
                    return (read, AgentPdfInspector.Inspect(read.Content, ct));
                }, ct);

                var all = await s.Entities.GetAllFromServerAsync() ?? throw AgentToolErrors.NoAnswerError();
                var entity = all.FirstOrDefault(e => e.Id == id) ?? throw AgentToolErrors.NotFoundError("entity");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, ct);
                if (AgentVersions.Entity(entity) != version) throw AgentEditArgs.Stale("get_entity");
                if (!EntityDocumentPolicy.IsDocumentable(entity.DefinitionName))
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        "Only a business process carries documents. Nothing was written.");
                var parentVersion = entity.Parent is { } pid && all.FirstOrDefault(e => e.Id == pid) is { } parent
                    ? AgentVersions.Entity(parent) : null;

                // Idempotence: the same name with the same bytes is already there; the same name with other bytes is refused.
                var listed = await documents.ListAsync(id);
                foreach (var same in listed.Where(d => d.Name == fileName && d.Size == file.Content.LongLength))
                    if (Sha256(await documents.ContentAsync(id, same.UniqueName)) == file.Sha256)
                    {
                        var existing = AgentEditPlan.NewItems(AgentItemKinds.EntityDocument, fileName, Array.Empty<AgentFieldChange>(),
                            (_, _) => throw new InvalidOperationException("Nothing to attach."), itemId: id);
                        existing.ReportResult(new AgentEntityDocumentResult("already_exists", AgentItemKinds.EntityDocument, id,
                            same.UniqueName, fileName, file.Content.LongLength, file.Sha256));
                        return existing;
                    }
                if (listed.Any(d => d.Name == fileName))
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        "This process already has a document with that name and other content. Nothing was written; NetRisk " +
                        "never replaces a document — give the new file another name, or ask the user.");
                if (listed.Count >= EntityDocumentPolicy.MaxDocumentsPerEntity)
                    throw new AgentToolException(AgentToolErrors.RefusedByRule,
                        $"This process already carries {EntityDocumentPolicy.MaxDocumentsPerEntity} documents, the most it may. Nothing was written.");

                var changes = new List<AgentFieldChange>
                {
                    new(FileField, null, AgentWriteDisplay.Line(fileName)),
                    new(SizeField, null, file.Content.LongLength.ToString("N0", CultureInfo.InvariantCulture) + " bytes"),
                    new(HashField, null, file.Sha256[..ShownHashLength] + "…"),
                    new(PagesField, null, pdf.Pages.ToString(CultureInfo.InvariantCulture) + " (estimated)"),
                    new(EntityField, null, AgentEntityTools.Describe(all, id)),
                    new(EntityParentField, null, entity.Parent is { } p ? AgentEntityTools.Describe(all, p) : "no parent (root)")
                };

                return AgentEditPlan.NewItems(AgentItemKinds.EntityDocument, fileName, changes, async (plan, cancellation) =>
                {
                    // The file on disk must still be the one the user approved; what is sent is the bytes read before asking.
                    AgentIntakeFile again;
                    try
                    {
                        again = await Task.Run(() => s.Intake.Read(fileName), cancellation);
                    }
                    catch (AgentToolException)
                    {
                        throw FileChanged();
                    }
                    if (again.Sha256 != file.Sha256) throw FileChanged();

                    // The process as the user saw it (name, parent), still visible and still without that document name.
                    var now = await s.Entities.GetAllFromServerAsync() ?? throw AgentToolErrors.NoAnswerError();
                    var fresh = now.FirstOrDefault(e => e.Id == id);
                    var freshParent = fresh?.Parent is { } fp ? now.FirstOrDefault(e => e.Id == fp) : null;
                    if (fresh is null || AgentVersions.Entity(fresh) != version
                        || (freshParent is null ? null : AgentVersions.Entity(freshParent)) != parentVersion)
                        throw AgentEditArgs.ChangedSincePrepared("get_entity");
                    var classification = new AgentClassificationScope(call.ClassificationOptions, call.Withheld);
                    await classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), edit: true, cancellation);
                    if ((await documents.ListAsync(id)).Any(d => d.Name == fileName))
                        throw new AgentToolException(AgentToolErrors.Stale,
                            "A document with that name was attached after your change was prepared. Nothing was written; call " +
                            "again to have it compared.");

                    EntityDocument created;
                    try
                    {
                        created = await documents.UploadAsync(id, fileName, file.Content);
                    }
                    catch (Exception ex) when (IsUnconfirmed(ex))
                    {
                        // No answer is not "nothing happened": the completing request may have landed. Look before answering.
                        created = await LandedAsync(documents, id, fileName, file.Content.LongLength)
                                  ?? throw new AgentToolException(WriteUnconfirmed,
                                      "The upload did not answer and the document is not listed now, so NetRisk cannot tell " +
                                      "whether it was attached. Do not assume nothing changed: call again — if it landed, it " +
                                      "is reported as already_exists.");
                    }

                    plan.ReportResult(new AgentEntityDocumentResult("created", AgentItemKinds.EntityDocument, id,
                            created.UniqueName, fileName, file.Content.LongLength, file.Sha256), new[] { plan.Item },
                        $"entity {id} document {created.UniqueName}: {file.Content.LongLength} bytes, sha256 {file.Sha256[..ShownHashLength]}",
                        changes.Select(c => c.Field).ToList());
                }, SideEffectsKey, itemId: id);
            }, createsItems: true, resultType: typeof(AgentEntityDocumentResult));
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
