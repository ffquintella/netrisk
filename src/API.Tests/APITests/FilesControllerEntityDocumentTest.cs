using System;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T504 — the generic <c>/Files</c> write routes refuse a business process's documents. Each would otherwise skip the
/// process's write rule (<c>entities_manage</c> and its scope) for the uploader-or-administrator rule, or attach a file
/// to a process with no type check, cap or limit. In every case the files service must not be reached.
/// </summary>
[TestSubject(typeof(FilesController))]
public class FilesControllerEntityDocumentTest : BaseControllerTest
{
    private readonly IFilesService _files = Substitute.For<IFilesService>();
    private readonly FilesController _controller;

    public FilesControllerEntityDocumentTest()
    {
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.ContentRootPath.Returns(System.IO.Path.GetTempPath());
        environment.WebRootPath.Returns(System.IO.Path.GetTempPath());

        _controller = ResolveController<FilesController>(s =>
        {
            s.AddSingleton(_files);
            s.AddSingleton(environment);
            s.AddSingleton(MockedFileAccessAuthorizer.Create());
        });
    }

    /// <summary>Owned by the mocked logged-in user (1), so the ownership guards let it through to ours.</summary>
    private static NrFile Document(int? entityId = 10) => new()
    {
        Id = 7, Name = "flow.pdf", UniqueName = "u-7", Type = "19", Size = 3, User = 1,
        Content = [1, 2, 3], Timestamp = DateTime.UtcNow, DocumentedEntityId = entityId
    };

    private static void AssertRefused(IActionResult? result)
    {
        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains(FilesController.EntityDocumentRouteError, JsonSerializer.Serialize(bad.Value));
    }

    [Fact]
    public async Task TestCreateRefusesADocument()
    {
        AssertRefused((await _controller.CreateFile(Document())).Result);

        _files.DidNotReceiveWithAnyArgs().Create(default!, default!);
    }

    [Fact]
    public async Task TestCompletingAnUploadRefusesADocument()
    {
        AssertRefused((await _controller.CompleteLocalFile(Document(), "upload-1", 1)).Result);

        _files.DidNotReceiveWithAnyArgs().CompleteChunkedUpload(default!, default!, default, default!);
        _files.DidNotReceiveWithAnyArgs().CompleteChunkedUpload(default!, default!, default, default!, default);
    }

    [Fact]
    public void TestSavingCannotMoveAFileOntoAProcess()
    {
        AssertRefused(_controller.SaveFile("u-7", Document()).Result);

        _files.DidNotReceiveWithAnyArgs().Save(default!, default!);
    }

    /// <summary>The uploader rule would let a manager who lost the process's scope remove its documentation.</summary>
    [Fact]
    public void TestDeletingADocumentIsRefused()
    {
        _files.GetByUniqueName("u-7").Returns(Document());

        AssertRefused(_controller.DeleteFile("u-7"));

        _files.DidNotReceiveWithAnyArgs().DeleteByUniqueName(default!);
    }

    /// <summary>The guard is specific: an ordinary attachment still goes through.</summary>
    [Fact]
    public void TestAnOrdinaryFileIsStillDeleted()
    {
        _files.GetByUniqueName("u-7").Returns(Document(entityId: null));

        Assert.IsType<OkResult>(_controller.DeleteFile("u-7"));

        _files.Received(1).DeleteByUniqueName("u-7");
    }
}
