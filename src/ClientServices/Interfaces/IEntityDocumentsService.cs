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

    /// <summary>
    /// T521: uploads exactly <paramref name="content"/> as a document named <paramref name="fileName"/> — the bytes the
    /// caller already holds (and, for an agent, hashed and showed the user), never read again from disk. The same size
    /// check, staging and completing request as the file overload, which reads its file and calls this one.
    /// </summary>
    Task<EntityDocument> UploadDocumentAsync(int entityId, string fileName, byte[] content);

    /// <summary>
    /// T521: the content of one document of the entity, in memory (<c>GET /Files/{uniqueName}</c>), for comparing it with
    /// a file about to be attached. Never written to disk; refused as not found when the file is not this entity's document.
    /// </summary>
    Task<byte[]> GetDocumentContentAsync(int entityId, string uniqueName);

    /// <summary>Deletes one document of the entity.</summary>
    Task DeleteDocumentAsync(int entityId, string uniqueName);
}
