using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;

namespace GUIClient.Agents;

/// <summary>
/// T521: what an agent tool may do with a process's documents — list them, read one's content in memory, upload bytes it
/// already holds. Narrower than <see cref="IEntityDocumentsService"/> on purpose: its file-path upload reads the disk, and
/// its delete removes a document; neither is reachable from a tool.
/// </summary>
public interface IAgentEntityDocumentStore
{
    Task<List<EntityDocument>> ListAsync(int entityId);

    Task<byte[]> ContentAsync(int entityId, string uniqueName);

    Task<EntityDocument> UploadAsync(int entityId, string fileName, byte[] content);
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
}
