using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DAL.Entities;
using GUIClient.Agents.ReadTools;
using GUIClient.Models;
using Model.Entities;

namespace GUIClient.Agents.EditTools;

/// <summary>
/// M108 (T660, S80): <c>list_entity_documents</c> — a business process's documents by id and file name, never their content —
/// and <c>delete_entity_document</c>, on the deletion contract, over the documents panel's delete. Nothing hangs off a
/// document, so what the agent counts is the process's documents (<see cref="AgentSiblings"/>).
/// </summary>
public static partial class AgentEntityDocumentTools
{
    public const string ListToolName = "list_entity_documents";
    public const string DeleteToolName = "delete_entity_document";

    public const string AttachedAtField = "attached_at";
    public const string DocumentsField = "documents";

    /// <summary>Every field the deletion's dialog names (<c>AgentHighlightScreens</c> names each in the process's notice).</summary>
    public static readonly IReadOnlyList<string> DeletionFields =
        new[] { FileField, SizeField, AttachedAtField, EntityField, DocumentsField };

    /// <summary>Dialog line and box (three <c>Localization*.resx</c>).</summary>
    public const string DeleteSideEffectsKey = "AgentDeleteDocumentSideEffectsMSG";
    public const string AckDeletePermanentKey = "AgentAckDeleteDocumentPermanentMSG";

    public static IReadOnlyList<string> DeletionDialogKeys { get; } = new[] { DeleteSideEffectsKey, AckDeletePermanentKey };

    public static IEnumerable<IAgentTool> Reads(AgentReadServices s)
    {
        // GET /Entities/{id}/Documents needs only a valid user; the tool keeps the Entities screen's module rule, as get_entity.
        yield return new AgentReadTool<AgentEntityDocuments>(ListToolName,
            "The documents attached to one business process: each one's id and file name, and the version that " +
            "delete_entity_document takes. total_documents is its expected_document_count. A document's content is never returned.",
            AgentToolPermission.Module(AvaliableViews.Entities),
            AgentSchema.Object(AgentSchema.Id("entity_id", "The business process.")),
            async (call, args, ct) =>
            {
                var id = args.Id("entity_id");
                var documents = s.Documents ?? throw new AgentToolException("unavailable",
                    "This NetRisk client cannot list documents.");
                await call.Classification.EnsureVisibleAsync(AgentItemLinks.ForEntity(id), cancellationToken: ct);
                // The server says whether it exists for this user (404) and is a process at all (400).
                var listed = await documents.ListAsync(id) ?? throw AgentToolErrors.NoAnswerError();
                return new AgentEntityDocuments(id, listed.Count,
                    AgentCappedList<AgentEntityDocument>.Of(listed.OrderBy(d => d.Id), AgentReadMap.Document));
            });
    }

    /// <summary>One document of a process, with the process as the dialog names it and the process's documents.</summary>
    private sealed record DocumentItem(EntityDocument Document, string Process, AgentSiblings Documents);

    private static IAgentTool Delete(AgentEditServices s) =>
        AgentDeletionContract.Tool(new AgentDeletionKind<DocumentItem, AgentSiblings>
        {
            ToolName = DeleteToolName,
            Description =
                "Delete one document of a business process. NetRisk deletes the file physically — it cannot be restored — as the " +
                "Entities screen's documents panel does; the process and its other documents stay. Takes the document's id and " +
                "'version' and the process's total_documents (expected_document_count) from list_entity_documents: any other " +
                "count is stale. The user sees the file's name, size and process, approves every deletion on screen, every time, " +
                "and ticks that it is permanent.",
            Permission = AgentWritePermissions.DeleteEntityDocument,
            ItemKind = AgentItemKinds.Entity, Noun = "document", IdArgument = "document_id",
            ParentIdArgument = "entity_id", ParentNoun = "business process", ChildKind = AgentItemKinds.EntityDocument,
            ReadTool = ListToolName,
            // A withheld process never tells which documents it holds.
            ReadParentLinksAsync = (path, _) => Task.FromResult(AgentItemLinks.ForEntity(path.Parent)),
            ReadInParentAsync = async (entityId, documentId, _) =>
            {
                var store = s.Documents ?? throw new AgentToolException("unavailable",
                    "This NetRisk client cannot delete documents. Nothing was written.");
                var all = await s.Entities.GetAllAsync() ?? throw AgentToolErrors.NoAnswerError();
                var process = all.FirstOrDefault(e => e.Id == entityId) ?? throw AgentToolErrors.NotFoundError("entity");
                if (!EntityDocumentPolicy.IsDocumentable(process.DefinitionName))
                    throw new AgentToolException(AgentToolErrors.Invalid,
                        "Only a business process carries documents. Nothing was written.");
                var listed = await store.ListAsync(entityId) ?? throw AgentToolErrors.NoAnswerError();
                var document = listed.FirstOrDefault(d => d.Id == documentId)
                               ?? throw AgentToolErrors.NotFoundError("document on this process");
                return new DocumentItem(document, AgentEntityTools.Describe(all, entityId),
                    AgentSiblings.Of(listed.Select(d => d.Id)));
            },
            Links = item => AgentItemLinks.ForEntity(item.Document.EntityId),
            Version = item => AgentVersions.EntityDocument(item.Document),
            Label = item => AgentRiskReviewTools.Label(item.Document.Name),
            ExpectedCountArgument = "expected_document_count", CountedNoun = "document", CountField = "total_documents",
            ExpectedCountDescription =
                "Required: the process's total_documents from list_entity_documents, this one included. Nothing hangs off a " +
                "document, so only the one named is deleted; the count shows the list was read.",
            ReadDependantsAsync = (_, item, _) => Task.FromResult(item.Documents),
            Count = d => d.Total,
            ItemRows = item =>
            [
                AgentDeletionContract.Going(FileField, item.Document.Name),
                AgentDeletionContract.Going(SizeField, item.Document.Size.ToString("N0", CultureInfo.InvariantCulture) + " bytes"),
                AgentDeletionContract.Going(AttachedAtField, AgentWorkspaceWrites.Moment(item.Document.Timestamp)),
                AgentDeletionContract.Going(EntityField, item.Process)
            ],
            DependantRows = d => [AgentDeletionContract.OneFewer(DocumentsField, d.Total)],
            PermanentAcknowledgementKey = AckDeletePermanentKey, SideEffectsKey = DeleteSideEffectsKey,
            // The process's own record does not change.
            MovesVersion = false,
            DeleteInParentAsync = (entityId, documentId, _) => s.Documents!.DeleteAsync(entityId, documentId)
        });
}
