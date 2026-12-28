using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Model.Entities;
using Model.Exceptions;
using Model.File;
using RestSharp;
using Xunit;
using File = System.IO.File;

namespace ClientServices.Tests.Services;

/// <summary>
/// T504 — <see cref="EntityDocumentsRestService"/> over the stub HTTP backend: the routes and bodies it sends, the
/// chunked staging it reuses, the size check it makes before sending a byte, and how each refusal surfaces.
/// </summary>
[TestSubject(typeof(EntityDocumentsRestService))]
public class EntityDocumentsRestServiceTest : BaseServiceTest, IDisposable
{
    private readonly StubRestBackend _backend = new();
    private readonly IEntityDocumentsService _service;
    private readonly DirectoryInfo _tempDirectory = Directory.CreateTempSubdirectory("netrisk-entity-documents-test");

    public EntityDocumentsRestServiceTest()
    {
        _service = ResolveWith<IEntityDocumentsService>(_backend);
    }

    public void Dispose()
    {
        try
        {
            _tempDirectory.Delete(true);
        }
        catch (IOException)
        {
            // A leftover temp directory must never fail a test run.
        }
    }

    private Uri WriteTempFile(string fileName, byte[] content)
    {
        var path = Path.Combine(_tempDirectory.FullName, fileName);
        File.WriteAllBytes(path, content);
        return new Uri(path);
    }

    private static EntityDocument Document(string uniqueName = "u-1") => new()
    {
        Name = "procedure.pdf", UniqueName = uniqueName, Type = "application/pdf", OwnerId = 1, Size = 3,
        EntityId = 10, Timestamp = new DateTime(2026, 12, 14)
    };

    private void StubStaging()
    {
        _backend.OnGet("/Files/Types", new List<FileType>
        {
            new() { Value = 19, Name = "application/pdf" },
            new() { Value = 18, Name = "application/force-download" }
        });
        _backend.OnGet("/Files/local/id", "\"local-file-1\"");
        _backend.OnPost("/Files/local/chunk", "\"ok\"");
    }

    [Fact]
    public async Task TestGetDocumentsReadsTheList()
    {
        _backend.OnGet("/Entities/10/Documents", new List<EntityDocument> { Document("u-1"), Document("u-2") });

        var listed = await _service.GetDocumentsAsync(10);

        Assert.Equal(["u-1", "u-2"], listed.ConvertAll(d => d.UniqueName));
        Assert.Equal("GET /Entities/10/Documents", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestAProcessOutsideTheScopeIsNotFound()
    {
        _backend.OnStatus(Method.Get, "/Entities/99/Documents", HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.GetDocumentsAsync(99));
    }

    [Fact]
    public async Task TestAnUnreachableServerIsACommunicationFailure()
    {
        _backend.OnTransportFailure(Method.Get, "/Entities/10/Documents");

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetDocumentsAsync(10));
    }

    [Fact]
    public async Task TestUploadStagesTheChunksAndCompletesOnTheProcess()
    {
        StubStaging();
        _backend.OnPost("/Entities/10/Documents", Document(), HttpStatusCode.Created);
        var source = WriteTempFile("procedure.pdf", "pdf"u8.ToArray());

        var created = await _service.UploadDocumentAsync(10, source);

        Assert.Equal(10, created.EntityId);
        Assert.Equal("POST /Entities/10/Documents", _backend.Requests[^1].ToString());
        var body = _backend.Requests[^1].Body;
        Assert.Contains("\"fileId\":\"local-file-1\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"totalChunks\":1", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"type\":\"19\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"name\":\"procedure.pdf\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("content", body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The cap is checked locally, before a byte is sent. A sparse file keeps this test fast.</summary>
    [Fact]
    public async Task TestAFileOverTheCapIsRefusedBeforeAnythingIsSent()
    {
        var path = Path.Combine(_tempDirectory.FullName, "huge.pdf");
        using (var stream = File.Create(path))
            stream.SetLength(EntityDocumentPolicy.MaxDocumentBytes + 1);

        var thrown = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _service.UploadDocumentAsync(10, new Uri(path)));

        Assert.Equal("file", thrown.ParameterName);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestAnEmptyFileIsRefusedBeforeAnythingIsSent()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _service.UploadDocumentAsync(10, WriteTempFile("empty.pdf", [])));

        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestAMissingLocalFileIsAnArgumentError()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.UploadDocumentAsync(10, new Uri(Path.Combine(_tempDirectory.FullName, "gone.pdf"))));
    }

    [Fact]
    public async Task TestTheLimitSurfacesItsRule()
    {
        StubStaging();
        _backend.OnPost("/Entities/10/Documents",
            new { error = "document_limit_reached", message = "At most 50" }, HttpStatusCode.Conflict);

        var thrown = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.UploadDocumentAsync(10, WriteTempFile("procedure.pdf", "pdf"u8.ToArray())));

        Assert.Contains("document_limit_reached", thrown.Message);
    }

    [Fact]
    public async Task TestDeleteNamesTheProcessAndTheDocument()
    {
        _backend.OnStatus(Method.Delete, "/Entities/10/Documents/u-1", HttpStatusCode.OK);

        await _service.DeleteDocumentAsync(10, "u-1");

        Assert.Equal("DELETE /Entities/10/Documents/u-1", _backend.LastRequest.ToString());
    }

    [Fact]
    public async Task TestADeleteWithoutEntitiesManageIsRefused()
    {
        _backend.OnStatus(Method.Delete, "/Entities/10/Documents/u-1", HttpStatusCode.Forbidden);

        var thrown = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.DeleteDocumentAsync(10, "u-1"));
        // T660: the status too, so an agent's deletion tells this refusal from a lost answer.
        Assert.Equal(HttpStatusCode.Forbidden, thrown.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task TestDeleteRequiresAName(string uniqueName)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.DeleteDocumentAsync(10, uniqueName));

        Assert.Empty(_backend.Requests);
    }

    /// <summary>The generic upload refuses the type, as the server's generic routes do.</summary>
    [Fact]
    public async Task TestTheGenericUploadRefusesADocument()
    {
        var files = ResolveWith<IFilesService>(_backend);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            files.UploadFileAsync(WriteTempFile("procedure.pdf", "pdf"u8.ToArray()), 10, 1,
                FileCollectionType.EntityDocumentFile));

        Assert.Empty(_backend.Requests);
    }

    // --- T521: the bytes overload and the in-memory content read ---------------------------------------------------

    [Fact]
    public async Task TestUploadingBytesSendsExactlyThoseBytesUnderTheGivenName()
    {
        StubStaging();
        _backend.OnPost("/Entities/10/Documents", Document(), HttpStatusCode.Created);
        var content = "%PDF-1.4 exactly these bytes"u8.ToArray();

        var created = await _service.UploadDocumentAsync(10, "procedure.pdf", content);

        Assert.Equal(10, created.EntityId);
        var chunk = Assert.Single(_backend.Requests, r => r.ToString() == "POST /Files/local/chunk");
        Assert.Contains(Convert.ToBase64String(content), chunk.Body, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"procedure.pdf\"", _backend.Requests[^1].Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TestUploadingEmptyOrOversizedBytesSendsNothing()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _service.UploadDocumentAsync(10, "a.pdf", []));
        await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _service.UploadDocumentAsync(10, "a.pdf", new byte[EntityDocumentPolicy.MaxDocumentBytes + 1]));
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task TestTheContentOfADocumentIsReadInMemoryOnlyForItsOwnEntity()
    {
        var content = "%PDF-1.4 stored"u8.ToArray();
        _backend.OnGet("/Files/u-1", new NrFile { Name = "procedure.pdf", UniqueName = "u-1", Content = content, DocumentedEntityId = 10 });
        _backend.OnGet("/Files/u-2", new NrFile { Name = "other.pdf", UniqueName = "u-2", Content = content, DocumentedEntityId = 11 });

        Assert.Equal(content, await _service.GetDocumentContentAsync(10, "u-1"));
        await Assert.ThrowsAsync<DataNotFoundException>(() => _service.GetDocumentContentAsync(10, "u-2"));
    }
}
