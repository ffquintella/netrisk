using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Model.DTO;
using Model.Entities;
using Model.Exceptions;
using Model.File;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.Services;
using Xunit;

namespace ServerServices.Tests.ServiceTests;

/// <summary>
/// T504 — documentation files of a business process, against the in-memory database with the real scope filters.
/// The files service is a substitute that stores the row as <c>FilesService</c> would, so no chunk touches the disk.
/// </summary>
[TestSubject(typeof(EntityDocumentsService))]
public class EntityDocumentsServiceInMemoryTest : InMemoryServiceTestBase
{
    private const int Process = 10;
    private const int OtherProcess = 11;
    private const int Application = 12;
    private const string StagingId = "6f1c2c4e-0d7b-4a53-9a1e-2b9d8c7e5f10";

    private readonly IFilesService _files = Substitute.For<IFilesService>();
    private readonly EntityDocumentsService _svc;

    private static readonly User Manager = NewUser(1, "alice");

    public EntityDocumentsServiceInMemoryTest()
    {
        _files.GetFileTypes().Returns(new List<FileType>
        {
            new() { Value = 3, Name = "image/png" },
            new() { Value = 19, Name = "application/pdf" }
        });

        // Stands in for FilesService.CompleteChunkedUpload: persists the metadata it was handed, stamped as Create does.
        _files.CompleteChunkedUpload(Arg.Any<NrFile>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<User>(), Arg.Any<long>())
            .Returns(call =>
            {
                var file = call.Arg<NrFile>();
                file.Size = 3;
                file.Content = [1, 2, 3];
                file.User = call.Arg<User>().Value;
                file.Timestamp = DateTime.UtcNow;
                file.UniqueName = Guid.NewGuid().ToString("N");
                file.EntityId = file.DocumentedEntityId;
                SeedUnscoped(ctx => ctx.NrFiles.Add(file));
                return new FileListing
                {
                    Name = file.Name, UniqueName = file.UniqueName, Type = "application/pdf",
                    Timestamp = file.Timestamp, OwnerId = file.User
                };
            });

        _svc = new EntityDocumentsService(Serilog.Log.Logger, GetService<IDalService>(), _files);

        Seed(ctx =>
        {
            ctx.FileTypes.Add(new FileType { Value = 19, Name = "application/pdf" });
            ctx.Entities.Add(NewEntity(Process, EntityDocumentPolicy.BusinessProcessDefinition));
            ctx.Entities.Add(NewEntity(OtherProcess, EntityDocumentPolicy.BusinessProcessDefinition));
            ctx.Entities.Add(NewEntity(Application, "application"));
        });
    }

    private static Entity NewEntity(int id, string definition) => new()
    {
        Id = id, DefinitionName = definition, DefinitionVersion = "1", Status = "active",
        Created = new DateTime(2026, 1, 1), Updated = new DateTime(2026, 1, 1)
    };

    private static User NewUser(int id, string name) => new()
    {
        Value = id, Name = name, Login = name, Enabled = true, Type = "local", Salt = "s",
        Password = Encoding.UTF8.GetBytes("p"), Email = $"{name}@example.invalid"
    };

    private static EntityDocumentUploadRequest Upload(string name = "procedure.pdf", string type = "19",
        string fileId = StagingId, int chunks = 1) => new() { Name = name, Type = type, FileId = fileId, TotalChunks = chunks };

    private void SeedDocument(int entityId, string uniqueName) => SeedUnscoped(ctx => ctx.NrFiles.Add(new NrFile
    {
        Name = "flow.pdf", UniqueName = uniqueName, Type = "19", Content = [1], Size = 1, User = 1,
        Timestamp = DateTime.UtcNow, ViewType = (int)FileCollectionType.EntityDocumentFile,
        DocumentedEntityId = entityId, EntityId = entityId
    }));

    private List<NrFile> StoredFiles()
    {
        using var db = OpenContext();
        return db.NrFiles.IgnoreQueryFilters().AsNoTracking().ToList();
    }

    // --- attach ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAttachStoresTheDocumentOnTheProcess()
    {
        var created = await _svc.AttachDocumentAsync(Process, Upload(@"C:\Users\x\procedure.pdf"), Manager);

        Assert.Equal(Process, created.EntityId);
        Assert.Equal("procedure.pdf", created.Name);
        var stored = Assert.Single(StoredFiles());
        Assert.Equal(Process, stored.DocumentedEntityId);
        Assert.Equal((int)FileCollectionType.EntityDocumentFile, stored.ViewType);
        Assert.Equal("procedure.pdf", stored.Name);
        Assert.Equal(stored.Id, created.Id);
        _files.Received(1).CompleteChunkedUpload(Arg.Any<NrFile>(), StagingId, 1, Manager,
            EntityDocumentPolicy.MaxDocumentBytes);
    }

    /// <summary>The server, not the GUI, keeps documents to business processes.</summary>
    [Fact]
    public async Task TestAnEntityThatIsNotABusinessProcessIsRefused()
    {
        var thrown = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.AttachDocumentAsync(Application, Upload(), Manager));

        Assert.Equal("entityId", thrown.ParameterName);
        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task TestAMissingEntityIsNotFound()
    {
        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.AttachDocumentAsync(999, Upload(), Manager));
    }

    /// <summary>Out of scope reads as missing, and nothing is staged into the record.</summary>
    [Fact]
    public async Task TestAProcessOutsideTheCallersScopeIsNotFound()
    {
        ScopeTo(OtherProcess);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.AttachDocumentAsync(Process, Upload(), Manager));

        _files.DidNotReceiveWithAnyArgs().CompleteChunkedUpload(default!, default!, default, default!, default);
    }

    [Fact]
    public async Task TestAProcessInsideTheCallersScopeTakesTheDocument()
    {
        ScopeTo(Process);

        await _svc.AttachDocumentAsync(Process, Upload(), Manager);

        Assert.Single(StoredFiles());
    }

    [Theory]
    [InlineData("", "19", StagingId, 1, "name")]
    [InlineData("doc.pdf", "19", "../../etc", 1, "fileId")]
    [InlineData("doc.pdf", "19", StagingId, 0, "totalChunks")]
    [InlineData("doc.pdf", "77", StagingId, 1, "type")]
    [InlineData("doc.pdf", "", StagingId, 1, "type")]
    public async Task TestAnInvalidUploadIsRefusedBeforeTheDatabase(string name, string type, string fileId, int chunks,
        string parameter)
    {
        var thrown = await Assert.ThrowsAsync<InvalidParameterException>(() =>
            _svc.AttachDocumentAsync(Process, Upload(name, type, fileId, chunks), Manager));

        Assert.Equal(parameter, thrown.ParameterName);
        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task TestAMissingBodyIsRefused()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.AttachDocumentAsync(Process, null!, Manager));
    }

    [Fact]
    public async Task TestTheDocumentPastTheLimitIsRefused()
    {
        for (var i = 0; i < EntityDocumentPolicy.MaxDocumentsPerEntity; i++) SeedDocument(Process, $"u-{i}");

        var thrown = await Assert.ThrowsAsync<RuleBrokenException>(() =>
            _svc.AttachDocumentAsync(Process, Upload(), Manager));

        Assert.Equal(EntityDocumentsService.DocumentLimitRule, thrown.RuleName);
        Assert.Equal(EntityDocumentPolicy.MaxDocumentsPerEntity, StoredFiles().Count);
    }

    // --- list --------------------------------------------------------------------------------------

    [Fact]
    public async Task TestListReturnsOnlyThisProcesssDocumentsWithTheTypeName()
    {
        SeedDocument(Process, "u-1");
        SeedDocument(Process, "u-2");
        SeedDocument(OtherProcess, "u-3");

        var listed = await _svc.GetDocumentsAsync(Process);

        Assert.Equal(["u-1", "u-2"], listed.Select(d => d.UniqueName).OrderBy(u => u).ToList());
        // T660: each names its own nr_files row, by which an agent names it.
        Assert.All(listed, d => Assert.Equal(StoredFiles().Single(f => f.UniqueName == d.UniqueName).Id, d.Id));
        Assert.All(listed, d => Assert.Equal("application/pdf", d.Type));
        Assert.All(listed, d => Assert.Equal(Process, d.EntityId));
    }

    [Fact]
    public async Task TestListOutsideTheScopeIsNotFound()
    {
        SeedDocument(Process, "u-1");
        ScopeTo(OtherProcess);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.GetDocumentsAsync(Process));
    }

    [Fact]
    public async Task TestListOfANonProcessIsRefused()
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.GetDocumentsAsync(Application));
    }

    // --- delete ------------------------------------------------------------------------------------

    /// <summary>Anybody who may write to the process removes a document, not only its uploader.</summary>
    [Fact]
    public async Task TestDeleteRemovesTheDocumentWhoeverUploadedIt()
    {
        SeedDocument(Process, "u-1");
        SeedDocument(Process, "u-2");

        await _svc.DeleteDocumentAsync(Process, "u-1", NewUser(7, "bob"));

        Assert.Equal(["u-2"], StoredFiles().Select(f => f.UniqueName).ToList());
    }

    /// <summary>The route names the process, so it cannot reach another process's document.</summary>
    [Fact]
    public async Task TestDeleteCannotReachAnotherProcesssDocument()
    {
        SeedDocument(OtherProcess, "u-3");

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteDocumentAsync(Process, "u-3", Manager));

        Assert.Single(StoredFiles());
    }

    [Fact]
    public async Task TestDeleteOutsideTheScopeIsNotFound()
    {
        SeedDocument(Process, "u-1");
        ScopeTo(OtherProcess);

        await Assert.ThrowsAsync<DataNotFoundException>(() => _svc.DeleteDocumentAsync(Process, "u-1", Manager));

        Assert.Single(StoredFiles());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task TestDeleteRequiresAName(string uniqueName)
    {
        await Assert.ThrowsAsync<InvalidParameterException>(() => _svc.DeleteDocumentAsync(Process, uniqueName, Manager));
    }

    // --- the entity's own deletion -----------------------------------------------------------------

    /// <summary>Deleting a process takes its documents with it and leaves every other process's alone.</summary>
    [Fact]
    public void TestDeletingTheProcessDeletesItsDocuments()
    {
        SeedDocument(Process, "u-1");
        SeedDocument(Process, "u-2");
        SeedDocument(OtherProcess, "u-3");

        GetService<IEntitiesService>().DeleteEntity(Process);

        Assert.Equal(["u-3"], StoredFiles().Select(f => f.UniqueName).ToList());
    }
}
