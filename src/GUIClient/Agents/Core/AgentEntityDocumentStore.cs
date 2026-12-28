using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using Model.Exceptions;

namespace GUIClient.Agents;

/// <summary>
/// T660: a process's documents, listed — all a read tool gets of them, so <c>list_entity_documents</c> has no way to a
/// document's content.
/// </summary>
public interface IAgentEntityDocumentList
{
    Task<List<EntityDocument>> ListAsync(int entityId);
}

/// <summary>
/// T521: what an agent tool may do with a process's documents — list them, read one's content in memory, upload bytes it
/// already holds and, since M108 (T660), delete one the process lists. Narrower than <see cref="IEntityDocumentsService"/> on
/// purpose: its file-path upload reads the disk and is reachable from no tool, and its delete takes a server file name, where
/// a tool names a document by its id.
/// </summary>
public interface IAgentEntityDocumentStore : IAgentEntityDocumentList
{
    Task<byte[]> ContentAsync(int entityId, string uniqueName);

    Task<EntityDocument> UploadAsync(int entityId, string fileName, byte[] content);

    /// <summary>
    /// T660: deletes the document <paramref name="documentId"/> of this process, once; one the process does not list is a
    /// <see cref="DataNotFoundException"/> and nothing is sent.
    /// </summary>
    Task DeleteAsync(int entityId, int documentId);
}

/// <summary>T521: <see cref="IAgentEntityDocumentStore"/> over the documents client the Entities screen uses.</summary>
public sealed class AgentEntityDocumentStore(IEntityDocumentsService documents) : IAgentEntityDocumentStore
{
    public static IAgentEntityDocumentStore From(IServiceProvider services) =>
        new AgentEntityDocumentStore(services.GetRequiredService<IEntityDocumentsService>());

    public Task<List<EntityDocument>> ListAsync(int entityId) => documents.GetDocumentsAsync(entityId);

    public Task<byte[]> ContentAsync(int entityId, string uniqueName) => documents.GetDocumentContentAsync(entityId, uniqueName);

    public Task<EntityDocument> UploadAsync(int entityId, string fileName, byte[] content) =>
        documents.UploadDocumentAsync(entityId, fileName, content);

    public async Task DeleteAsync(int entityId, int documentId)
    {
        var document = (await documents.GetDocumentsAsync(entityId))?.FirstOrDefault(d => d.Id == documentId && documentId > 0)
                       ?? throw new DataNotFoundException("entity_documents", $"{entityId}/{documentId}");
        await documents.DeleteDocumentAsync(entityId, document.UniqueName);
    }
}
