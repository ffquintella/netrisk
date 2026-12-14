using System.Runtime.InteropServices;
using DAL;
using DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Model.DTO;
using Model.Exceptions;
using Model.File;
using Serilog;
using ServerServices.Interfaces;
using ServerServices.Security;
using Tools;
using Tools.Helpers;
using Tools.Security;


namespace ServerServices.Services;

public class FilesService: ServiceBase, IFilesService
{

    private string _baseUploadPath = "";

    /// <summary>
    /// Upper bound on chunk numbers. At the client's chunk size this is far more than any real
    /// upload needs; its job is to stop a caller from asking the server to create a million files.
    /// </summary>
    private const int MaxChunksPerUpload = 100_000;
    
    public FilesService(ILogger logger, IDalService dalService
    ): base(logger, dalService)
    {
        
        
        if(RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            _baseUploadPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "/netrisk-api";
        // Track 7 finding NR-2026-020: staging uploads under /tmp put attacker-readable scan
        // reports in a directory every local account can write to, which invites both disclosure and
        // a symlink swap between the chunk write and the reassembly. /var/netrisk mirrors where
        // EnvironmentService already keeps the installation's key material.
        if(RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            _baseUploadPath = Path.Combine("/var/netrisk", "netrisk-api", "uploads");
        if(RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            _baseUploadPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "netrisk-api", "uploads");

        try
        {
            EnsureUploadRoot();
        }
        catch (Exception ex)
        {
            // A packaged install may not own /var/netrisk yet. Falling back keeps uploads working,
            // but the operator has to know the staging area is now world-writable.
            var fallback = Path.Combine(Path.GetTempPath(), "netrisk-api");
            Logger.Warning(ex,
                "Could not use {Preferred} as the upload staging directory; falling back to {Fallback}, "
                + "which is world-writable. Create {Preferred} owned by the API user",
                _baseUploadPath, fallback, _baseUploadPath);
            _baseUploadPath = fallback;
            EnsureUploadRoot();
        }
    }

    /// <summary>
    /// Creates the staging directory and, on Unix, restricts it to the owning account.
    /// </summary>
    private void EnsureUploadRoot()
    {
        if (!Directory.Exists(_baseUploadPath))
            Directory.CreateDirectory(_baseUploadPath);

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            File.SetUnixFileMode(_baseUploadPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>
    /// Resolves the staging directory for one upload.
    ///
    /// Track 7 finding NR-2026-006: the file id arrives in the request body and used to be passed
    /// straight to <c>Path.Combine</c>, so <c>"../../.."</c> let any authenticated user create
    /// directories and write chunk files anywhere the API process could reach — and then have them
    /// reassembled into a <c>.dat</c> file of their choosing. The id is a GUID by construction, so
    /// requiring one path segment of GUID-shaped characters costs nothing.
    /// </summary>
    private string UploadPathFor(string? fileId)
    {
        if (!SafePathTool.IsSafeSegment(fileId))
            throw new InvalidParameterException(nameof(fileId),
                "The file id must be a single path segment of letters, digits, dashes or underscores.");

        return SafePathTool.CombineWithin(_baseUploadPath, fileId!);
    }

    /// <summary>The reassembled-file path for one upload, kept beside its chunk directory.</summary>
    private string CombinedPathFor(string? fileId) => UploadPathFor(fileId) + ".dat";

    public string GetUploadDirectory()
    {
        return _baseUploadPath;
    }
    
    public void SaveChunk(FileChunk chunk)
    {
        try
        {
            var uploadPath = UploadPathFor(chunk.FileId);

            var chunkNumber = chunk.ChunkNumber;

            // A negative or absurd chunk number would still be a safe segment as a string, but it
            // could never be reassembled, so it is rejected here rather than leaving a stray file.
            if (chunkNumber < 1 || chunkNumber > MaxChunksPerUpload)
                throw new InvalidParameterException(nameof(chunk.ChunkNumber),
                    $"The chunk number must be between 1 and {MaxChunksPerUpload}.");

            var chunkFilePath = SafePathTool.CombineWithin(uploadPath, $"{chunkNumber}.part");
            
            // Ensure the upload directory exists
            if (!Directory.Exists(uploadPath))
            {
                Directory.CreateDirectory(uploadPath);
            }
            
            // Write the chunk to the file system
            System.IO.File.WriteAllBytes(chunkFilePath, Convert.FromBase64String(chunk.ChunkData));
            
        }
        catch (InvalidParameterException)
        {
            // A rejected file id or chunk number is the caller's mistake, not an internal failure,
            // so it must not be flattened into a generic 500.
            throw;
        }
        catch (Exception ex)
        {
            throw new Exception("Error saving chunk", ex);
        }
    }

    public void CombineChunks(string fileId, int totalChunks)
    {
        var uploadPath = UploadPathFor(fileId);
        var finalFilePath = CombinedPathFor(fileId);
        using (var finalStream = File.Create(finalFilePath))
        {
            for (int i = 1; i <= totalChunks; i++)
            {
                var chunkFilePath = SafePathTool.CombineWithin(uploadPath, $"{i}.part");
                using (var chunkStream = File.OpenRead(chunkFilePath))
                {
                    chunkStream.CopyTo(finalStream);
                }
            }
        }
    }

    public string? CombineStagedUpload(string fileId)
    {
        var uploadPath = UploadPathFor(fileId);
        var finalFilePath = CombinedPathFor(fileId);

        if (System.IO.File.Exists(finalFilePath)) return finalFilePath;
        if (!Directory.Exists(uploadPath)) return null;

        // Chunks are numbered 1..n without gaps; a gap means the upload is incomplete, not combinable.
        var total = Directory.GetFiles(uploadPath, "*.part").Length;
        if (total == 0) return null;
        for (var i = 1; i <= total; i++)
            if (!System.IO.File.Exists(SafePathTool.CombineWithin(uploadPath, $"{i}.part"))) return null;

        CombineChunks(fileId, total);
        return finalFilePath;
    }

    public void DeleteChunks(string fileId, int totalChunks)
    {
        var uploadPath = UploadPathFor(fileId);
        for (int i = 1; i <= totalChunks; i++)
        {
            var chunkFilePath = SafePathTool.CombineWithin(uploadPath, $"{i}.part");
            File.Delete(chunkFilePath);
        }
    }

    public int CountChunks(string fileId)
    {
        var uploadPath = UploadPathFor(fileId);
        // Get all files in the directory
        var files = System.IO.Directory.GetFiles(uploadPath);

        // Return the number of files
        return files.Length;
    }

    public FileListing CompleteChunkedUpload(NrFile file, string fileId, int totalChunks, User creatingUser)
        => CompleteChunkedUploadCore(file, fileId, totalChunks, creatingUser, maxBytes: null);

    public FileListing CompleteChunkedUpload(NrFile file, string fileId, int totalChunks, User creatingUser,
        long maxBytes)
        => CompleteChunkedUploadCore(file, fileId, totalChunks, creatingUser, maxBytes);

    private FileListing CompleteChunkedUploadCore(NrFile file, string fileId, int totalChunks, User creatingUser,
        long? maxBytes)
    {
        var uploadPath = UploadPathFor(fileId);
        var finalFilePath = CombinedPathFor(fileId);

        try
        {
            if (!Directory.Exists(uploadPath))
                throw new DataNotFoundException("file-chunks", fileId,
                    new Exception($"No chunks found for file {fileId}"));

            var stagedChunks = Directory.GetFiles(uploadPath, "*.part");
            var receivedChunks = stagedChunks.Length;
            if (receivedChunks != totalChunks)
                throw new DataNotFoundException("file-chunks", fileId,
                    new Exception($"Expected {totalChunks} chunks but found {receivedChunks} for file {fileId}"));

            // GitHub #80 (S44 D5): a bounded upload is measured on disk, before anything is
            // reassembled or read into memory, so an oversized one costs the server a directory listing
            // rather than a buffer of its size. The finally below still removes the staged chunks.
            if (maxBytes is not null)
            {
                var stagedBytes = stagedChunks.Sum(path => new FileInfo(path).Length);
                if (stagedBytes == 0)
                    throw new InvalidParameterException("file", "The upload is empty.");
                if (stagedBytes > maxBytes.Value)
                    throw new InvalidParameterException("file",
                        $"The file is {stagedBytes} bytes; the limit is {maxBytes.Value} bytes.");
            }

            // Reassemble the chunks (1-based, in order) into the final file and load its content.
            CombineChunks(fileId, totalChunks);
            file.Content = System.IO.File.ReadAllBytes(finalFilePath);
            file.Size = file.Content.Length;

            // Persist the DB record and entity association the same way a single-shot upload would.
            return Create(file, creatingUser);
        }
        finally
        {
            // Best-effort cleanup of the temporary chunk directory and combined file.
            try { if (Directory.Exists(uploadPath)) Directory.Delete(uploadPath, true); } catch { /* ignore */ }
            try { if (System.IO.File.Exists(finalFilePath)) System.IO.File.Delete(finalFilePath); } catch { /* ignore */ }
        }
    }

    public List<FileListing> GetAll()
    {
        using var dbContext = DalService.GetContext();
        var files = dbContext.NrFiles.Join(dbContext.FileTypes, file => file.Type,
            fileType => fileType.Value.ToString(),
            (file, fileType) => new FileListing()
            {
                Name = file.Name,
                UniqueName = file.UniqueName,
                Type = fileType.Name,
                Timestamp = file.Timestamp,
                OwnerId = file.User
            }).ToList();
        
        
        return files;
    }

    public NrFile GetByUniqueName(string name)
    {
        using var dbContext = DalService.GetContext();

        var file = dbContext.NrFiles.FirstOrDefault(f => f.UniqueName == name);
        
        if(file == null) throw new DataNotFoundException("files",name, new Exception("File not found"));

        return file;
    }

    /// <summary>
    /// The longest name the <c>nr_files.name</c> column takes; a longer one is cut rather than refused,
    /// as it always has been on create.
    /// </summary>
    private const int MaxNameLength = 99;

    private static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidParameterException("name", "A file needs a name.");

        return name.Length > MaxNameLength ? name.Substring(0, MaxNameLength) : name;
    }

    public FileListing Create(NrFile file, User creatingUser)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(creatingUser);

        // Finding NR-2026-035: the parent the caller was authorized against is the only parent the file
        // may carry. A second FK would attach it to a record nobody checked.
        if (FileParents.Declared(file).Count > 1)
            throw new InvalidParameterException("file", "An attachment belongs to exactly one parent record.");

        var name = NormalizeName(file.Name);
        var content = file.Content ?? [];

        // Track 7 finding NR-2026-017: the unique name is the only thing standing between a user and
        // somebody else's attachment, because Files/{name} has no per-file ownership check. It used
        // to be SHA-1 of the (known) file name plus 15 characters from a predictable generator. A
        // 256-bit CSPRNG token makes the capability itself unguessable, which is what that download
        // route actually relies on until a per-file ACL exists.
        var hash = HashTool.CreateSha256(RandomGenerator.RandomToken(32));

        using var context = DalService.GetContext();

        // The type is resolved and checked before anything is persisted: it used to be looked up only
        // after SaveChanges, so an unknown type stored the file and then failed with a 500.
        var fileTypeName = context.FileTypes.AsEnumerable()
            .FirstOrDefault(ft => ft.Value.ToString() == file.Type)?.Name;
        if (fileTypeName is null)
            throw new InvalidParameterException("type", "The file type is not recognised.");

        // Finding NR-2026-035: the row is built from the fields a caller may choose — a name, a type, a
        // view and one parent — instead of adding the request body. The body is a whole NrFile, so it
        // also carries the id, the owner, the entity and, through the navigation properties, entire
        // Incident, Entity or Report graphs that EF would insert along with it (and a navigation to a
        // new Entity would overrule any EntityId set below). Size is measured, not declared.
        var row = new NrFile
        {
            Name = name,
            Type = file.Type,
            ViewType = file.ViewType,
            Content = content,
            Size = content.Length,
            Timestamp = DateTime.Now,
            User = creatingUser.Value,
            UniqueName = hash,
            RiskId = file.RiskId,
            MitigationId = file.MitigationId,
            RiskAcceptanceId = file.RiskAcceptanceId,
            IncidentId = file.IncidentId,
            IncidentResponsePlanId = file.IncidentResponsePlanId,
            IncidentResponsePlanExecutionId = file.IncidentResponsePlanExecutionId,
            IncidentResponsePlanTaskId = file.IncidentResponsePlanTaskId,
            IncidentResponsePlanTaskExecutionId = file.IncidentResponsePlanTaskExecutionId,
            AssessmentRunAnswerId = file.AssessmentRunAnswerId,
            // T504: set only by EntityDocumentsService — the generic routes refuse a body naming it before this runs.
            DocumentedEntityId = file.DocumentedEntityId
        };

        // Track 8 / finding NR-2026-017: stamp the attachment with the business entity of whatever
        // it hangs off, so the Track 2.3 query filter can do its job. A file whose parent carries no
        // entity keeps a null, which the filter treats as visible — the honest outcome, since the
        // parent itself is not scoped either. Always derived (NR-2026-035): it used to be
        // `??=`, so an entity_id in the request body won and filed the attachment under any entity
        // the caller named.
        row.EntityId = ResolveEntityId(context, row);

        try
        {
            var newFile = context.NrFiles.Add(row);
            context.SaveChanges();

            //_mapper.Map<File,FileListing>(newFile.Entity);

            var newFileObj = newFile.Entity;

            var fileListing = new FileListing()
            {
                Id = newFileObj.Id,
                Name = newFileObj.Name,
                UniqueName = newFileObj.UniqueName,
                OwnerId = newFileObj.User,
                Timestamp = newFileObj.Timestamp,
                Type = fileTypeName
            };


            return fileListing;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error creating file");
            throw new Exception("Error creating file");
        }
    }

    /// <summary>
    /// Renames a file — the one change an update may make (security finding NR-2026-034).
    ///
    /// Before this, the controller authorized the call against <c>file.User</c> <em>from the request
    /// body</em> and this method then <c>Adapt</c>-ed the whole body onto the stored row, so anybody who
    /// knew a file's id and unique name could claim to own it and, in the same request, replace its
    /// content, take its ownership, move it to another parent and re-stamp its entity. Now the authority
    /// is the stored row's owner, checked here so no caller can skip it, and the only field copied is the
    /// name: content is written by an upload, the owner and timestamp by the server, and the parent and
    /// entity by <see cref="Create"/> — none of them is something a rename should be able to reach.
    /// </summary>
    public void Save(NrFile file, User user)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(user);

        using var dbContext = DalService.GetContext();

        // Located by id *and* unique name: the unique name is the capability, and a mismatch is the same
        // "not found" as a missing id, so the route does not confirm which ids exist.
        var dbFile = dbContext.NrFiles.FirstOrDefault(f => f.Id == file.Id && f.UniqueName == file.UniqueName);

        if (dbFile == null) throw new DataNotFoundException("file", file.Id.ToString());

        if (!user.Admin && dbFile.User != user.Value)
        {
            Logger.Warning("Refused updating file {FileId} for user {User}: only its owner or an administrator may",
                dbFile.Id, user.Value);
            throw new UserNotAuthorizedException(user.Name, user.Value, "files");
        }

        // GitHub #80 (S44 D4): assessment evidence is managed only by the assessment evidence service,
        // which knows whether the run is still open. A generic save would rewrite its content or move it.
        if (dbFile.AssessmentRunAnswerId is not null || file.AssessmentRunAnswerId is not null)
            throw new InvalidOperationException("Assessment evidence cannot be changed through the files service");

        // T504: a business process's documents follow the process's write rule (entities_manage and its scope), which
        // the owner-or-administrator rule above is not.
        if (dbFile.DocumentedEntityId is not null || file.DocumentedEntityId is not null)
            throw new InvalidOperationException("A business process's documents cannot be changed through the files service");

        dbFile.Name = NormalizeName(file.Name);
        dbContext.SaveChanges();
    }

    /// <summary>
    /// The business entity an attachment belongs to, derived from its parent (finding NR-2026-017).
    ///
    /// Only the parents that carry an <c>entity_id</c> of their own can contribute one. An IRP or an
    /// IRP task does not, so a file attached to one stays unscoped rather than being filed under a
    /// guess — a wrong entity would hide the attachment from the people who need it, which is worse
    /// than leaving it visible to the ones who could already reach its parent.
    /// </summary>
    private static int? ResolveEntityId(DAL.Context.AuditableContext context, NrFile file)
    {
        if (file.RiskId is not null)
            return context.Risks.Where(r => r.Id == file.RiskId.Value).Select(r => r.EntityId)
                .FirstOrDefault();

        if (file.MitigationId is not null)
            return context.Mitigations.Where(m => m.Id == file.MitigationId.Value)
                .Join(context.Risks, m => m.RiskId, r => r.Id, (m, r) => r.EntityId)
                .FirstOrDefault();

        if (file.IncidentId is not null)
            return context.Incidents.Where(i => i.Id == file.IncidentId.Value).Select(i => i.EntityId)
                .FirstOrDefault();

        if (file.RiskAcceptanceId is not null)
            return context.RiskAcceptances.Where(a => a.Id == file.RiskAcceptanceId.Value)
                .Select(a => a.EntityId).FirstOrDefault();

        // T504: a document belongs to the entity it documents, so the nr_files filter scopes it like the entity's own
        // records. The entity map has no scope filter, so the id is taken as given; the caller checked it.
        if (file.DocumentedEntityId is not null)
            return file.DocumentedEntityId;

        // GitHub #80 (S44 D7): evidence on an assessment answer belongs to the assessment's entity — the
        // scope the run and answer filters already follow — not to the entity the run assessed.
        if (file.AssessmentRunAnswerId is not null)
            return context.AssessmentRunAnswers.Where(a => a.Id == file.AssessmentRunAnswerId.Value)
                .Join(context.AssessmentRuns, a => a.AssessmentRunId, r => r.Id, (a, r) => r.AssessmentId)
                .Join(context.Assessments, assessmentId => assessmentId, s => s.Id, (_, s) => s.EntityId)
                .FirstOrDefault();

        return null;
    }

    public List<FileType> GetFileTypes()
    {
        using var dbContext = DalService.GetContext();
        
        var filestypes = dbContext.FileTypes.ToList();

        return filestypes;

    }
    
    public void DeleteByUniqueName(string name)
    {
        using var dbContext = DalService.GetContext();
        
        var file = dbContext.NrFiles.FirstOrDefault(f => f.UniqueName == name);
        if(file == null) throw new DataNotFoundException("file", name, new Exception("File not found"));
        dbContext.NrFiles.Remove(file);
        dbContext.SaveChanges();
    }

    public NrFile GetById(int id)
    {
        using var dbContext = DalService.GetContext();
        
        var file = dbContext.NrFiles.FirstOrDefault(f => f.Id ==id);
        if(file == null) throw new DataNotFoundException("file", id.ToString(), new Exception("File not found"));
        return file;
    }
    
    public List<FileListing> GetRiskFiles(int riskId)
    {
        return AsyncHelper.RunSync(async () =>
            await GetObjectFileListingsAsync(riskId, FileCollectionType.RiskFile));
        
        
        /*using var dbContext = DalService.GetContext();
        
        var files = dbContext.NrFiles.Where(f => f.RiskId == riskId).Join(dbContext.FileTypes, file => file.Type,
            fileType => fileType.Value.ToString(),
            (file, fileType) => new FileListing()
            {
                Name = file.Name,
                UniqueName = file.UniqueName,
                Type = fileType.Name,
                Timestamp = file.Timestamp,
                OwnerId = file.User
            }).ToList();

        return files;*/
    }

    public List<FileListing> GetMitigationFiles(int mittigationId)
    {

        return AsyncHelper.RunSync(async () =>
            await GetObjectFileListingsAsync(mittigationId, FileCollectionType.MitigationFile));

        /*using var dbContext = DalService.GetContext();

        var files = dbContext.NrFiles.Where(f => f.MitigationId == mittigationId).Join(dbContext.FileTypes, file => file.Type,
            fileType => fileType.Value.ToString(),
            (file, fileType) => new FileListing()
            {
                Name = file.Name,
                UniqueName = file.UniqueName,
                Type = fileType.Name,
                Timestamp = file.Timestamp,
                OwnerId = file.User
            }).ToList();

        return files;*/
    }

    public async Task<List<FileListing>> GetObjectFileListingsAsync(int baseId, FileCollectionType collectionType)
    {
        await using var dbContext = DalService.GetContext();

        List<FileListing> result;
        
        switch (collectionType)
        {
            case FileCollectionType.MitigationFile:
                result = await dbContext.NrFiles.Where(f => f.MitigationId == baseId).Join(dbContext.FileTypes, file => file.Type,
                    fileType => fileType.Value.ToString(),
                    (file, fileType) => new FileListing()
                    {
                        Name = file.Name,
                        UniqueName = file.UniqueName,
                        Type = fileType.Name,
                        Timestamp = file.Timestamp,
                        OwnerId = file.User
                    }).ToListAsync();
                break;
            
            case FileCollectionType.RiskFile:
                result = await dbContext.NrFiles.Where(f => f.RiskId == baseId).Join(dbContext.FileTypes, file => file.Type,
                    fileType => fileType.Value.ToString(),
                    (file, fileType) => new FileListing()
                    {
                        Name = file.Name,
                        UniqueName = file.UniqueName,
                        Type = fileType.Name,
                        Timestamp = file.Timestamp,
                        OwnerId = file.User
                    }).ToListAsync();
                break;
            
            case FileCollectionType.IncidentResponsePlanFile:
                result = await dbContext.NrFiles.Where(f => f.IncidentResponsePlanId == baseId).Join(dbContext.FileTypes, file => file.Type,
                    fileType => fileType.Value.ToString(),
                    (file, fileType) => new FileListing()
                    {
                        Name = file.Name,
                        UniqueName = file.UniqueName,
                        Type = fileType.Name,
                        Timestamp = file.Timestamp,
                        OwnerId = file.User
                    }).ToListAsync();
                break;
            
            case FileCollectionType.IncidentResponsePlanTaskFile:
                result = await dbContext.NrFiles.Where(f => f.IncidentResponsePlanTaskId == baseId).Join(dbContext.FileTypes, file => file.Type,
                    fileType => fileType.Value.ToString(),
                    (file, fileType) => new FileListing()
                    {
                        Name = file.Name,
                        UniqueName = file.UniqueName,
                        Type = fileType.Name,
                        Timestamp = file.Timestamp,
                        OwnerId = file.User
                    }).ToListAsync();
                break;
            
            case FileCollectionType.AssessmentRunAnswerFile:
                result = await dbContext.NrFiles.Where(f => f.AssessmentRunAnswerId == baseId).Join(dbContext.FileTypes, file => file.Type,
                    fileType => fileType.Value.ToString(),
                    (file, fileType) => new FileListing()
                    {
                        Name = file.Name,
                        UniqueName = file.UniqueName,
                        Type = fileType.Name,
                        Timestamp = file.Timestamp,
                        OwnerId = file.User
                    }).ToListAsync();
                break;

            case FileCollectionType.IncidentFile:
                result = await dbContext.NrFiles.Where(f => f.IncidentId == baseId).Join(dbContext.FileTypes, file => file.Type,
                    fileType => fileType.Value.ToString(),
                    (file, fileType) => new FileListing()
                    {
                        Name = file.Name,
                        UniqueName = file.UniqueName,
                        Type = fileType.Name,
                        Timestamp = file.Timestamp,
                        OwnerId = file.User
                    }).ToListAsync();
                break;
            
            default:
                throw new ArgumentOutOfRangeException(nameof(collectionType), collectionType, null);
        }

        return result;
    }
}