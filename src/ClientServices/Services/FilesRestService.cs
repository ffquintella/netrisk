using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using ClientServices.Exceptions;
using ClientServices.Interfaces;
using DAL.Entities;
using Model.DTO;
using Model.Exceptions;
using Model.File;
using RestSharp;
using Tools.String;
using File = System.IO.File;

namespace ClientServices.Services;

public class FilesRestService: RestServiceBase, IFilesService
{
    //private Task<List<FileType>> _getAllowedTypesAsync ;
    //private List<FileType> _allowedTypes = new List<FileType>();

    //public List<FileType> AllowedTypes => _allowedTypes;
    
    // Raw bytes per chunk for chunked uploads. Each chunk is base64-encoded inside a JSON body
    // (~1.37x on the wire), so 5 MB stays comfortably under Kestrel's request-body limit even on
    // servers using the framework default of 30 MB.
    private const int UploadChunkSize = 5 * 1024 * 1024;

    public FilesRestService(IRestService restService, IAuthenticationService authenticationService) : base(restService)
    {
    }

    public string ConvertExtensionToType(string extension)
    {
        switch (extension)
        {
            case ".csv":
                return "application/csv";
            case ".docx":
                return "application/msword";
            case ".doc":
                return "application/msword";
            case ".bin":
                return "application/octet-stream";
            case ".pdf":
                return "application/pdf";
            case ".odt":
                return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            case ".ods":
                return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            case ".gz":
                return "application/x-gzip";
            case ".gzip":
                return "application/x-gzip";
            case ".pdfx":
                return "application/x-pdf";
            case ".zip":
                return "application/zip";
            case ".gif":
                return "image/gif";
            case ".jpeg":
                return "image/jpeg";
            case ".jpg":
                return "image/jpg";
            case ".png":
                return "image/png";
            case ".pngx":
                return "image/x-png";
            case ".csvs":
                return "text/comma-separated-values";
            case ".txt":
                return "text/plain";
            case ".rtf":
                return "text/rtf";
            case ".xml":
                return "text/xml";
            default:
                return "application/force-download";
                
        }
    }
    

    public string ConvertTypeToExtension(string type)
    {
        switch (type)
        {
            case "application/csv":
                return ".cvs";
            case "application/msword":
                return ".docx" ;
            case "application/octet-stream":
                return ".bin";
            case "application/pdf":
                return ".pdf";
            case "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet":
                return ".odt" ;
            case "application/vnd.openxmlformats-officedocument.wordprocessingml.document":
                return ".ods";
            case "application/x-gzip":
                return ".gz";
            case "application/x-pdf":
                return ".gzip";
            case "application/zip":
                return ".zip";
            case "image/gif":
                return ".gif";
            case "image/jpeg":
                return ".jpeg";
            case "image/jpg":
                return ".jpg";
            case "image/png":
                return ".png";
            case "image/x-png":
                return ".pngx";
            case "text/comma-separated-values":
                return ".csv";
            case "text/plain":
                return ".txt";
            case "text/rtf":
                return ".rtf";
            case "text/xml":
                return ".xml";
            default:
                return ".bin";
                
        }
    }
    
    public async Task<List<FileType>> GetAllowedTypesAsync()
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Files/Types");

        try
        {
            var response = await client.GetAsync<List<FileType>>(request);

            if (response == null)
            {
                Logger.Error("Error listing file types");
                throw new RestComunicationException($"Error listing file types ");
            }

            return response;
            
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error downloading file message: {Message}", ex.Message);
            throw new RestComunicationException("Error downloading file", ex);
        }
    }
    
    
    public void DeleteFile(string uniqueName)
    {
        using var client = RestService.GetClient();
        var request = new RestRequest($"/Files/{uniqueName}");
        
        try
        {
            var response = client.Delete(request);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                Logger.Error("Error deleting file {UniqueName}: {StatusCode}", uniqueName, response.StatusCode);
                throw new RestComunicationException($"Error deleting file {uniqueName}");
            }
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error deleting file message: {Message}", ex.Message);
            throw new RestComunicationException("Error deleting file", ex);
        }
    }

    public async Task<FileListing> UploadFileAsync(Uri filePath, int id, int userId, FileCollectionType type)
    {
        if (!filePath.IsFile || !File.Exists(filePath.LocalPath)) 
            throw new ArgumentException("Uri is not a file", nameof(filePath));

        
        // Evidence on an assessment answer has its own endpoint, which the generic completion route
        // refuses (GitHub #80, S44 D4) — and it has no FK below to set anyway.
        if (type == FileCollectionType.AssessmentRunAnswerFile)
            throw new ArgumentException("Assessment evidence is uploaded through IAssessmentEvidenceService",
                nameof(type));

        // T504: likewise a business process's documents, which the generic routes refuse.
        if (type == FileCollectionType.EntityDocumentFile)
            throw new ArgumentException("Business process documents are uploaded through IEntityDocumentsService",
                nameof(type));

        var content = await File.ReadAllBytesAsync(filePath.LocalPath);

        var typeObj = await ResolveUploadTypeAsync(filePath.AbsolutePath);

        // Metadata only — the content is streamed separately as chunks and reassembled server-side.
        var newFile = new DAL.Entities.NrFile()
        {
            Id = 0,
            ViewType = (int)type,
            Name = StringCleaner.CleanEmptyChars(Path.GetFileName(filePath.LocalPath)),
            Size = content.Length,
            Timestamp = DateTime.Now,
            User = userId,
            UniqueName = "",
            Type = typeObj!.Value.ToString(),
            Content = Array.Empty<byte>()
        };

        switch(type)
        {
            case(FileCollectionType.MitigationFile):
                newFile.MitigationId = id;
                break;
            case(FileCollectionType.RiskFile):
                newFile.RiskId = id;
                break;
            case(FileCollectionType.IncidentResponsePlanFile):
                newFile.IncidentResponsePlanId = id;
                break;
            case(FileCollectionType.IncidentResponsePlanTaskFile):
                newFile.IncidentResponsePlanTaskId = id;
                break;
            case(FileCollectionType.IncidentFile):
                newFile.IncidentId = id;
                break;
        }

        // Upload the content in chunks, then finalize so the server reassembles it, creates the
        // DB record and associates it with the target entity.
        var staged = await StageUploadAsync(content);

        using var client = RestService.GetClient();
        var request = new RestRequest("/Files/local/complete");
        request.AddQueryParameter("fileId", staged.FileId);
        request.AddQueryParameter("totalChunks", staged.TotalChunks.ToString());
        request.AddJsonBody(newFile);

        try
        {
            var response = await client.PostAsync<FileListing>(request);
            if (response == null)
            {
                Logger.Error("Error finalizing chunked file upload");
                throw new RestComunicationException($"Error adding file");
            }

            return response;

        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error finalizing chunked file upload message: {Message}", ex.Message);
            throw new RestComunicationException("Error adding file", ex);
        }
    }

    public async Task<FileType> ResolveUploadTypeAsync(string fileName)
    {
        var extension = Path.HasExtension(fileName) ? Path.GetExtension(fileName) : "";

        var atypes = await GetAllowedTypesAsync();

        var ftype = ConvertExtensionToType(extension);

        var typeObj = atypes.FirstOrDefault(ft => ft.Name == ftype) ?? atypes.FirstOrDefault(at => at.Value == 18);

        if (typeObj == null) throw new TypeNotAllowedException($"File {ftype} not allowed");

        return typeObj;
    }

    public async Task<StagedUpload> StageUploadAsync(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);

        // Sending the file as small chunks keeps each request well under the server's request-body limit.
        var fileId = await GetLocalIdAsync();

        var totalChunks = (int)Math.Ceiling((double)content.Length / UploadChunkSize);
        if (totalChunks == 0) totalChunks = 1; // always send at least one (possibly empty) chunk

        for (var i = 0; i < totalChunks; i++)
        {
            var offset = i * UploadChunkSize;
            var size = Math.Min(UploadChunkSize, content.Length - offset);
            var buffer = new byte[size];
            Array.Copy(content, offset, buffer, 0, size);

            await CreateChunkAsync(new FileChunk
            {
                FileId = fileId,
                ChunkNumber = i + 1, // server reassembles 1-based
                TotalChunks = totalChunks,
                ChunkData = Convert.ToBase64String(buffer)
            });
        }

        return new StagedUpload(fileId, totalChunks);
    }

    public async Task<NrFile> GetByIdAsync(int id)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Files/Id/{id}");
        try
        {
            var response = await client.GetAsync<NrFile>(request);

            if (response == null)
            {
                Logger.Error("Error getting file");
                throw new RestComunicationException($"Error getting file {id}");
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting file message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting file", ex);
        }
    }

    public async Task<string> GetLocalIdAsync()
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Files/local/id");
        try
        {
            var response = await client.GetAsync<string>(request);

            if (response == null)
            {
                Logger.Error("Error getting file id");
                throw new RestComunicationException($"Error getting file");
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error getting file id message: {Message}", ex.Message);
            throw new RestComunicationException("Error getting file id", ex);
        }
    }

    public async Task CreateChunkAsync(FileChunk chunk)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Files/local/chunk");
        try
        {
            request.AddJsonBody(chunk);
            
            var response = await client.PostAsync<string>(request);
            
            if (response == null)
            {
                Logger.Error("Error creating chunk");
                throw new RestComunicationException($"Error creating chunk");
            }
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error creating chunk message: {Message}", ex.Message);
            throw new RestComunicationException("Error creating chunk", ex);
        }
    }
    
    public async Task DownloadFileAsync(string uniqueName, Uri filePath)
    {
        using var client = RestService.GetClient();
        
        var request = new RestRequest($"/Files/{uniqueName}");

        try
        {
            var response = await client.GetAsync<NrFile>(request);

            if (response == null)
            {
                Logger.Error("Error downloading file");
                throw new RestComunicationException($"Error downloading file {uniqueName}");
            }
            
            var atypes = await GetAllowedTypesAsync();
            
            if (Path.HasExtension(filePath.AbsolutePath))
            {
                var extension = Path.GetExtension(filePath.AbsolutePath);
                var type = ConvertExtensionToType(extension);

                
                var fType = atypes.FirstOrDefault(at => at.Value.ToString() == response.Type);
                if (fType == null) throw new Exception("File type not allowed");
                
                if (type != fType.Name) filePath = new Uri(Path.ChangeExtension(filePath.AbsolutePath, ConvertTypeToExtension(fType.Name)));
            }
            else
            {
                var fType = atypes.FirstOrDefault(at => at.Value.ToString() == response.Type);
                if (fType == null) throw new Exception("File type not allowed");
                filePath = new Uri(Path.ChangeExtension(filePath.AbsolutePath, ConvertTypeToExtension(fType.Name)));
            }
            
            File.WriteAllBytes(filePath.LocalPath, response.Content);
            
            
        }
        catch (HttpRequestException ex)
        {
            Logger.Error("Error downloading file message: {Message}", ex.Message);
            throw new RestComunicationException("Error downloading file", ex);
        }
    }
}