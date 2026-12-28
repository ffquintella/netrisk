using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using Model.Entities;
using Model.Exceptions;
using RestSharp;
using Tools.String;
using File = System.IO.File;

namespace ClientServices.Services;

/// <summary>
/// REST client for the documentation files of a business process (T504). Every call goes through the
/// error-reporting client, as the assessment evidence client does, so a 400/403/409 reaches the caller with the
/// server's reason. The content is staged through <see cref="IFilesService.StageUploadAsync"/> — the chunked
/// transport every attachment uses — and completed by the documents endpoint. None of the writes is retried.
/// </summary>
public class EntityDocumentsRestService(IRestService restService, IFilesService filesService)
    : RestServiceBase(restService), IEntityDocumentsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static string Route(int entityId) => $"/Entities/{entityId}/Documents";

    public async Task<List<EntityDocument>> GetDocumentsAsync(int entityId) =>
        Read<List<EntityDocument>>(await ExecuteAsync(Route(entityId), Method.Get));

    public async Task<EntityDocument> UploadDocumentAsync(int entityId, Uri filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        if (!filePath.IsFile || !File.Exists(filePath.LocalPath))
            throw new ArgumentException("Uri is not a file", nameof(filePath));

        // The server enforces the same bound; checking here first spares the user an upload refused at the end.
        CheckSize(new FileInfo(filePath.LocalPath).Length);

        var content = await File.ReadAllBytesAsync(filePath.LocalPath);
        return await UploadDocumentAsync(entityId, Path.GetFileName(filePath.LocalPath), content);
    }

    public async Task<EntityDocument> UploadDocumentAsync(int entityId, string fileName, byte[] content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);
        CheckSize(content.LongLength);

        var type = await filesService.ResolveUploadTypeAsync(fileName);
        var staged = await filesService.StageUploadAsync(content);

        var request = new EntityDocumentUploadRequest
        {
            FileId = staged.FileId,
            TotalChunks = staged.TotalChunks,
            Name = StringCleaner.CleanEmptyChars(Path.GetFileName(fileName)),
            Type = type.Value.ToString()
        };

        return Read<EntityDocument>(await ExecuteAsync(Route(entityId), Method.Post, request));
    }

    public async Task<byte[]> GetDocumentContentAsync(int entityId, string uniqueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uniqueName);

        var route = $"/Files/{Uri.EscapeDataString(uniqueName)}";
        var file = Read<DAL.Entities.NrFile>(await ExecuteAsync(route, Method.Get));
        // The generic files route serves any file the caller may read: only this entity's document is answered here.
        if (file.DocumentedEntityId != entityId)
            throw new DataNotFoundException(route, route, new Exception("Not a document of this entity"));
        return file.Content ?? [];
    }

    private static void CheckSize(long length)
    {
        if (!EntityDocumentPolicy.IsSizeAccepted(length))
            throw new InvalidParameterException("file", length == 0
                ? "The file is empty."
                : $"The file is {length} bytes; the limit is {EntityDocumentPolicy.MaxDocumentBytes} bytes.");
    }

    public async Task DeleteDocumentAsync(int entityId, string uniqueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uniqueName);

        await ExecuteAsync($"{Route(entityId)}/{Uri.EscapeDataString(uniqueName)}", Method.Delete);
    }

    // --- transport --------------------------------------------------------------------------

    private static T Read<T>(RestResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.Content))
            throw new InvalidHttpRequestException("The server answered with an empty body.",
                response.ResponseUri?.AbsolutePath ?? "", response.Request.Method.ToString());

        return JsonSerializer.Deserialize<T>(response.Content, JsonOptions)
               ?? throw new InvalidHttpRequestException("The server answered with an unreadable body.",
                   response.ResponseUri?.AbsolutePath ?? "", response.Request.Method.ToString());
    }

    private async Task<RestResponse> ExecuteAsync(string route, Method method, object? body = null)
    {
        using var client = RestService.GetClient(reportErrorResponses: true);

        var request = new RestRequest(route);
        if (body != null) request.AddJsonBody(body);

        try
        {
            var response = await client.ExecuteAsync(request, method);

            // No status at all means the server was never reached — distinct from the server saying no.
            if (response.StatusCode == 0)
                throw new RestComunicationException($"Error calling {route}",
                    response.ErrorException ?? new HttpRequestException(response.ErrorMessage));

            Reject(route, method, response.StatusCode, response.Content);

            return response;
        }
        catch (HttpRequestException ex)
        {
            if (ex.StatusCode is { } status)
            {
                Reject(route, method, status, null);
                throw new InvalidHttpRequestException($"Error calling {route}", route, method.ToString());
            }

            Logger.Error("Error calling {Route} message:{Message}", route, ex.Message);
            throw new RestComunicationException($"Error calling {route}", ex);
        }
    }

    /// <summary>404 is a not-found; 400, 403 and 409 carry the server's reason; anything else is a failure.</summary>
    private void Reject(string route, Method method, HttpStatusCode status, string? content)
    {
        if (status == HttpStatusCode.NotFound)
            throw new DataNotFoundException(route, route, new Exception("Not found"));

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.Forbidden)
        {
            Logger.Warning("{Method} {Route} refused with {Status}", method, route, status);
            throw new InvalidHttpRequestException(
                string.IsNullOrWhiteSpace(content) ? $"Error calling {route}" : content, route,
                method.ToString()) { StatusCode = status }; // T660, T661: a refusal is told from a lost answer by its status
        }

        if (status is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
        {
            Logger.Error("Error calling {Route}: {Status}", route, status);
            throw new InvalidHttpRequestException($"Error calling {route}", route, method.ToString()) { StatusCode = status };
        }
    }
}
