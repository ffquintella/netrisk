using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Model.Entities;

namespace ClientServices.Interfaces;

/// <summary>
/// Documentation files of a business process (T504). Every method throws rather than returning null:
/// <see cref="Model.Exceptions.DataNotFoundException"/> for a 404, <see cref="Model.Exceptions.InvalidHttpRequestException"/>
/// carrying the server's reason for a 400/403/409, <see cref="Model.Exceptions.RestComunicationException"/> when the
/// server was not reached. Documents are downloaded with <see cref="IFilesService.DownloadFileAsync"/>.
/// </summary>
public interface IEntityDocumentsService
{
    /// <summary>Every document of the entity, oldest first.</summary>
    Task<List<EntityDocument>> GetDocumentsAsync(int entityId);

    /// <summary>
    /// Uploads a local file as a document of the entity. The size is checked here first, against the same
    /// <see cref="EntityDocumentPolicy"/> the server enforces, so an oversized file is refused before a byte is sent.
    /// </summary>
    Task<EntityDocument> UploadDocumentAsync(int entityId, Uri filePath);

    /// <summary>Deletes one document of the entity.</summary>
    Task DeleteDocumentAsync(int entityId, string uniqueName);
}
