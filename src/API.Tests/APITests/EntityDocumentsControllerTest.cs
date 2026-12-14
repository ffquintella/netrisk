using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;
using M = API.Tests.Mock.MockedEntityDocumentsService;

namespace API.Tests.APITests;

/// <summary>
/// T504 — the documentation endpoints of a business process: who the attributes admit (reading for any valid user,
/// writing with <c>entities_manage</c>), each happy path, and each domain exception onto its status code.
/// </summary>
[TestSubject(typeof(EntityDocumentsController))]
public class EntityDocumentsControllerTest : BaseControllerTest
{
    private readonly IEntityDocumentsService _service = M.Create();
    private readonly EntityDocumentsController _controller;

    public EntityDocumentsControllerTest()
    {
        _controller = ResolveController<EntityDocumentsController>(s => s.AddSingleton(_service));
    }

    private static EntityDocumentUploadRequest Upload() => new()
    {
        FileId = "6f1c2c4e-0d7b-4a53-9a1e-2b9d8c7e5f10", TotalChunks = 1, Name = "procedure.pdf", Type = "19"
    };

    private static int StatusOf(IActionResult? result) => result switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => -1
    };

    // --- the gate ----------------------------------------------------------------------------------

    [Fact]
    public void TestEveryActionNeedsAValidUserAndNoneIsAnonymous()
    {
        var type = typeof(EntityDocumentsController);

        Assert.Contains(type.GetCustomAttributes<AuthorizeAttribute>(), a => a.Policy == "RequireValidUser");
        Assert.Empty(type.GetCustomAttributes<AllowAnonymousAttribute>());
        Assert.All(type.GetMethods(), m => Assert.Empty(m.GetCustomAttributes<AllowAnonymousAttribute>()));
    }

    /// <summary>Attaching and removing are edits of the entity, so they need what editing it needs.</summary>
    [Theory]
    [InlineData(nameof(EntityDocumentsController.AttachDocument))]
    [InlineData(nameof(EntityDocumentsController.DeleteDocument))]
    public void TestTheWritesRequireEntitiesManage(string action)
    {
        var method = typeof(EntityDocumentsController).GetMethod(action)!;
        var permission = Assert.Single(method.GetCustomAttributes<PermissionAuthorizeAttribute>());

        Assert.Equal(EntityPermissions.Manage, permission.Permission);
    }

    [Fact]
    public void TestTheListAsksNoPermissionBeyondAValidUser()
    {
        var method = typeof(EntityDocumentsController).GetMethod(nameof(EntityDocumentsController.GetDocuments))!;

        Assert.Empty(method.GetCustomAttributes<PermissionAuthorizeAttribute>());
    }

    // --- list --------------------------------------------------------------------------------------

    [Fact]
    public async Task TestGetDocumentsListsTheProcesssDocuments()
    {
        var result = await _controller.GetDocuments(M.Process);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var list = Assert.IsType<List<EntityDocument>>(ok.Value);
        Assert.Equal(["u-1", "u-2"], list.Select(d => d.UniqueName));
    }

    [Theory]
    [InlineData(M.Invalid, StatusCodes.Status400BadRequest)]
    [InlineData(M.Missing, StatusCodes.Status404NotFound)]
    [InlineData(M.Broken, StatusCodes.Status500InternalServerError)]
    public async Task TestGetDocumentsMapsFailures(int entityId, int status)
    {
        Assert.Equal(status, StatusOf((await _controller.GetDocuments(entityId)).Result));
    }

    // --- attach ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestAttachDocumentReturnsCreated()
    {
        var result = await _controller.AttachDocument(M.Process, Upload());

        var created = Assert.IsType<CreatedResult>(result.Result);
        var document = Assert.IsType<EntityDocument>(created.Value);
        Assert.Equal(M.Process, document.EntityId);
        Assert.Equal("Files/u-1", created.Location);
        await _service.Received(1).AttachDocumentAsync(M.Process, Arg.Any<EntityDocumentUploadRequest>(), Arg.Any<User>());
    }

    [Fact]
    public async Task TestAttachDocumentWithoutABodyIsBadRequest()
    {
        var result = await _controller.AttachDocument(M.Process, null);

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result.Result));
        await _service.DidNotReceiveWithAnyArgs().AttachDocumentAsync(default, default!, default!);
    }

    [Theory]
    [InlineData(M.Invalid, StatusCodes.Status400BadRequest)]
    [InlineData(M.Missing, StatusCodes.Status404NotFound)]
    [InlineData(M.Full, StatusCodes.Status409Conflict)]
    [InlineData(M.Broken, StatusCodes.Status500InternalServerError)]
    public async Task TestAttachDocumentMapsFailures(int entityId, int status)
    {
        Assert.Equal(status, StatusOf((await _controller.AttachDocument(entityId, Upload())).Result));
    }

    [Fact]
    public async Task TestTheLimitNamesItsRule()
    {
        var result = await _controller.AttachDocument(M.Full, Upload());

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("document_limit_reached", JsonSerializer.Serialize(conflict.Value));
    }

    // --- delete ------------------------------------------------------------------------------------

    [Fact]
    public async Task TestDeleteDocumentReturnsOk()
    {
        Assert.IsType<OkResult>(await _controller.DeleteDocument(M.Process, "u-1"));

        await _service.Received(1).DeleteDocumentAsync(M.Process, "u-1", Arg.Any<User>());
    }

    [Theory]
    [InlineData(M.Invalid, StatusCodes.Status400BadRequest)]
    [InlineData(M.Missing, StatusCodes.Status404NotFound)]
    [InlineData(M.Broken, StatusCodes.Status500InternalServerError)]
    public async Task TestDeleteDocumentMapsFailures(int entityId, int status)
    {
        Assert.Equal(status, StatusOf(await _controller.DeleteDocument(entityId, "u-1")));
    }
}
