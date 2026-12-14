using DAL.Entities;
using Model.Entities;

namespace ServerServices.Interfaces;

/// <summary>
/// Documentation files of a business process (T504). Every method finds the entity through the caller's scope (one
/// outside it is <see cref="Model.Exceptions.DataNotFoundException"/>, like a missing one) and refuses an entity that
/// carries no documents (<see cref="EntityDocumentPolicy.IsDocumentable"/>) with an invalid <c>entityId</c>.
/// Writes need <c>entities_manage</c> (the API's attribute); content is read through <c>GET /Files/{uniqueName}</c>.
/// </summary>
public interface IEntityDocumentsService
{
    /// <summary>Every document of the entity, oldest first. Never the content.</summary>
    Task<List<EntityDocument>> GetDocumentsAsync(int entityId);

    /// <summary>
    /// Completes an upload staged through <c>POST /Files/local/chunk</c> as a document of the entity: fields first,
    /// then the entity, the per-entity limit (<c>document_limit_reached</c>) and the size cap on the staged chunks.
    /// </summary>
    Task<EntityDocument> AttachDocumentAsync(int entityId, EntityDocumentUploadRequest request, User user);

    /// <summary>
    /// Deletes one document of the entity. Anybody who may write to the entity may, not only the uploader: the
    /// documentation belongs to the process, not to whoever filed it.
    /// </summary>
    Task DeleteDocumentAsync(int entityId, string uniqueName, User user);
}
