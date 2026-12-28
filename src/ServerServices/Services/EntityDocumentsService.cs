using DAL.Context;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.Entities;
using Model.Exceptions;
using Model.File;
using ServerServices.Interfaces;
using Tools.Security;
using ILogger = Serilog.ILogger;

namespace ServerServices.Services;

/// <summary>
/// Documentation files of a business process (T504). The content goes through <see cref="IFilesService"/> — the same
/// chunk staging, unguessable unique name and entity stamping every attachment gets — and this service adds what the
/// generic files routes cannot know: the entity's type, the caller's scope over it, the per-entity limit and the cap.
/// Logs carry ids only: a file name can carry personal data.
/// </summary>
public class EntityDocumentsService(ILogger logger, IDalService dalService, IFilesService filesService)
    : ServiceBase(logger, dalService), IEntityDocumentsService
{
    /// <summary>The rule a document past <see cref="EntityDocumentPolicy.MaxDocumentsPerEntity"/> breaks; 409.</summary>
    public const string DocumentLimitRule = "document_limit_reached";

    public async Task<List<EntityDocument>> GetDocumentsAsync(int entityId)
    {
        await using var db = DalService.GetContext();

        await EnsureDocumentableAsync(db, entityId);

        var typeNames = await FileTypeNamesAsync(db);

        // Projected, so the content column never leaves the database for a listing.
        var rows = await db.NrFiles.AsNoTracking()
            .Where(f => f.DocumentedEntityId == entityId)
            .OrderBy(f => f.Timestamp).ThenBy(f => f.Id)
            .Select(f => new { f.Id, f.Name, f.UniqueName, f.Type, f.Timestamp, f.User, f.Size })
            .ToListAsync();

        return rows.Select(r => new EntityDocument
        {
            Id = r.Id,
            Name = r.Name,
            UniqueName = r.UniqueName,
            Type = r.Type is not null && typeNames.TryGetValue(r.Type, out var typeName) ? typeName : r.Type,
            Timestamp = r.Timestamp,
            OwnerId = r.User,
            Size = r.Size,
            EntityId = entityId
        }).ToList();
    }

    public async Task<EntityDocument> AttachDocumentAsync(int entityId, EntityDocumentUploadRequest request, User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (request is null) throw new InvalidParameterException("request", "The upload description is missing.");

        // Everything that can be judged without the database first, so a malformed request costs nothing.
        var name = EntityDocumentPolicy.NormalizeFileName(request.Name)
                   ?? throw new InvalidParameterException("name", "The file name is empty.");

        if (!SafePathTool.IsSafeSegment(request.FileId))
            throw new InvalidParameterException("fileId",
                "The upload id must be a single path segment of letters, digits, dashes or underscores.");

        if (request.TotalChunks < 1)
            throw new InvalidParameterException("totalChunks", "At least one chunk must have been staged.");

        var allowedTypes = filesService.GetFileTypes();
        if (string.IsNullOrWhiteSpace(request.Type) ||
            !allowedTypes.Any(t => string.Equals(t.Value.ToString(), request.Type, StringComparison.Ordinal)))
            throw new InvalidParameterException("type", "The file type is not one the server accepts.");

        await using (var db = DalService.GetContext())
        {
            await EnsureDocumentableAsync(db, entityId);

            var attached = await db.NrFiles.CountAsync(f => f.DocumentedEntityId == entityId);
            if (attached >= EntityDocumentPolicy.MaxDocumentsPerEntity)
                throw new RuleBrokenException(
                    $"A business process may carry at most {EntityDocumentPolicy.MaxDocumentsPerEntity} documents.",
                    DocumentLimitRule);
        }

        // Metadata only: the content is the staged chunks, and the size, unique name, uploader, timestamp and scope
        // stamp are all set by the files service, never taken from the client.
        var file = new NrFile
        {
            Name = name,
            Type = request.Type,
            ViewType = (int)FileCollectionType.EntityDocumentFile,
            DocumentedEntityId = entityId,
            UniqueName = string.Empty,
            Content = [],
            Size = 0
        };

        var listing = filesService.CompleteChunkedUpload(file, request.FileId, request.TotalChunks, user,
            EntityDocumentPolicy.MaxDocumentBytes);

        Logger.Information("User {User} attached a document ({Size} bytes) to entity {Entity}",
            user.Value, file.Size, entityId);

        return new EntityDocument
        {
            Id = file.Id,
            Name = listing.Name,
            UniqueName = listing.UniqueName,
            Type = listing.Type,
            Timestamp = listing.Timestamp,
            OwnerId = listing.OwnerId,
            Size = file.Size,
            EntityId = entityId
        };
    }

    public async Task DeleteDocumentAsync(int entityId, string uniqueName, User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(uniqueName))
            throw new InvalidParameterException("uniqueName", "The document is not named.");

        await using var db = DalService.GetContext();

        await EnsureDocumentableAsync(db, entityId);

        // Matched on the entity too, so this route cannot reach any other attachment.
        var target = await db.NrFiles
                         .Where(f => f.UniqueName == uniqueName && f.DocumentedEntityId == entityId)
                         .Select(f => new { f.Id, f.Type, f.Size, f.Timestamp, f.User, f.ViewType, f.EntityId })
                         .FirstOrDefaultAsync()
                     ?? throw new DataNotFoundException("entity_documents", $"{entityId}/{uniqueName}");

        // Removed by key, so the blob is not read only to be deleted; with the columns the durable delete row names (T660:
        // GovernanceAuditInterceptor.DeletionAuditedTypes), which are neither the content nor the file's name.
        db.NrFiles.Remove(new NrFile
        {
            Id = target.Id, Name = string.Empty, UniqueName = string.Empty, Content = [], DocumentedEntityId = entityId,
            Type = target.Type, Size = target.Size, Timestamp = target.Timestamp, User = target.User,
            ViewType = target.ViewType, EntityId = target.EntityId
        });
        await db.SaveChangesAsync();

        Logger.Information("User {User} deleted document {File} of entity {Entity}", user.Value, target.Id, entityId);
    }

    /// <summary>
    /// The entity exists, the caller's scope holds it (the write guard's own rule, T292) and its definition carries
    /// documents. Missing and out of scope are the same not-found, so the route is not an existence oracle.
    /// </summary>
    private async Task EnsureDocumentableAsync(AuditableContext db, int entityId)
    {
        var definition = DalService.GetCurrentEntityScope().Allows(entityId)
            ? await db.Entities.AsNoTracking().Where(e => e.Id == entityId)
                .Select(e => (string?)e.DefinitionName).FirstOrDefaultAsync()
            : null;

        if (definition is null) throw new DataNotFoundException("entities", entityId.ToString());

        if (!EntityDocumentPolicy.IsDocumentable(definition))
            throw new InvalidParameterException("entityId", "Only a business process carries documents.");
    }

    private static async Task<Dictionary<string, string>> FileTypeNamesAsync(AuditableContext db)
    {
        var types = await db.FileTypes.AsNoTracking().ToListAsync();
        return types.GroupBy(t => t.Value.ToString()).ToDictionary(g => g.Key, g => g.First().Name);
    }
}
