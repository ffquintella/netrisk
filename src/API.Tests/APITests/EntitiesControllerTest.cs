using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using API.Controllers;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using Model.Exceptions;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

[TestSubject(typeof(EntitiesController))]
public class EntitiesControllerTest : BaseControllerTest
{
    private readonly IEntitiesService _entitiesService = Substitute.For<IEntitiesService>();
    private readonly EntitiesController _controller;

    public EntitiesControllerTest()
    {
        _controller = ResolveController<EntitiesController>(s => s.AddSingleton(_entitiesService));
    }

    private static Entity MakeEntity(int id, string definitionName)
    {
        return new Entity
        {
            Id = id,
            DefinitionName = definitionName,
            DefinitionVersion = "1.0",
            Status = "active",
            CreatedBy = 1,
            UpdatedBy = 1
        };
    }

    private static EntitiesProperty MakeProperty(int id, string type, string value)
    {
        return new EntitiesProperty
        {
            Id = id,
            Type = type,
            Value = value,
            Name = type,
            OldValue = string.Empty,
            Entity = 1
        };
    }

    #region GetConfiguration

    [Fact]
    public async Task TestGetConfiguration()
    {
        _entitiesService.GetEntitiesConfigurationAsync()
            .Returns(new EntitiesConfiguration { Version = "2.0" });

        var result = await _controller.GetConfiguration();

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var configuration = Assert.IsType<EntitiesConfiguration>(okResult.Value);

        Assert.Equal("2.0", configuration.Version);
    }

    [Fact]
    public async Task TestGetConfigurationReturns500OnError()
    {
        _entitiesService.GetEntitiesConfigurationAsync()
            .Returns<Task<EntitiesConfiguration>>(_ => throw new Exception("boom"));

        var result = await _controller.GetConfiguration();

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);
    }

    #endregion

    #region ListAll

    [Fact]
    public async Task TestListAll()
    {
        _entitiesService.GetEntitiesAsync("host", true).Returns(Task.FromResult(new List<Entity>
        {
            MakeEntity(1, "host"),
            MakeEntity(2, "host")
        }));

        var result = await _controller.ListAll("host", true);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var entities = Assert.IsType<List<Entity>>(okResult.Value);

        Assert.Equal(2, entities.Count);
        Assert.Equal("host", entities[0].DefinitionName);
    }

    [Fact]
    public async Task TestListAllWithDefaultArguments()
    {
        _entitiesService.GetEntitiesAsync(null, false).Returns(Task.FromResult(new List<Entity> { MakeEntity(1, "host") }));

        var result = await _controller.ListAll();

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var entities = Assert.IsType<List<Entity>>(okResult.Value);

        Assert.Single(entities);
    }

    [Fact]
    public async Task TestListAllUnknownDefinitionReturns404()
    {
        _entitiesService.GetEntitiesAsync("missing", false)
            .Returns<Task<List<Entity>>>(_ => throw new EntityDefinitionNotFoundException("missing"));

        var result = await _controller.ListAll("missing");

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status404NotFound, statusResult.StatusCode);
    }

    [Fact]
    public async Task TestListAllReturns500OnError()
    {
        _entitiesService.GetEntitiesAsync("boom", false)
            .Returns<Task<List<Entity>>>(_ => throw new Exception("boom"));

        var result = await _controller.ListAll("boom");

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);
    }

    #endregion

    #region DeleteOne

    [Fact]
    public void TestDeleteOne()
    {
        _entitiesService.DeleteEntity(1).Returns(MakeEntity(1, "host"));

        var result = _controller.DeleteOne(1);

        Assert.IsType<OkResult>(result);
        _entitiesService.Received(1).DeleteEntity(1);
    }

    [Fact]
    public void TestDeleteOneNotFoundReturns404()
    {
        _entitiesService.DeleteEntity(999)
            .Returns<Entity>(_ => throw new DataNotFoundException("entities", "999"));

        var result = _controller.DeleteOne(999);

        var statusResult = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, statusResult.StatusCode);
    }

    [Fact]
    public void TestDeleteOneReturns500OnError()
    {
        _entitiesService.DeleteEntity(2).Returns<Entity>(_ => throw new Exception("boom"));

        var result = _controller.DeleteOne(2);

        var statusResult = Assert.IsType<StatusCodeResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);
    }

    #endregion

    #region GetOne

    [Fact]
    public void TestGetOne()
    {
        _entitiesService.GetEntity(1).Returns(MakeEntity(1, "host"));

        var result = _controller.GetOne(1);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var entity = Assert.IsType<Entity>(okResult.Value);

        Assert.Equal(1, entity.Id);
        Assert.Equal("host", entity.DefinitionName);
    }

    [Fact]
    public void TestGetOneReturns404WhenTheEntityIsMissing()
    {
        // T572: was a 500, so a client could not tell "no such entity" from a failure and read the whole map instead.
        _entitiesService.GetEntity(999)
            .Returns<Entity>(_ => throw new DataNotFoundException("entities", "999"));

        var result = _controller.GetOne(999);

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status404NotFound, statusResult.StatusCode);
    }

    [Fact]
    public void TestGetOneReturns500OnError()
    {
        _entitiesService.GetEntity(998).Returns<Entity>(_ => throw new Exception("boom"));

        var result = _controller.GetOne(998);

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);
    }

    #endregion

    #region Update

    [Fact]
    public void TestUpdateWithoutProperties()
    {
        var entity = MakeEntity(1, "host");
        _entitiesService.GetEntity(1).Returns(entity);

        var dto = new EntityDto
        {
            Id = 1,
            DefinitionName = "host",
            Status = "inactive",
            Parent = 3,
            EntitiesProperties = new List<EntitiesPropertyDto>()
        };

        var result = _controller.Update(1, dto);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var updated = Assert.IsType<Entity>(okResult.Value);

        Assert.Equal("inactive", updated.Status);
        Assert.Equal(3, updated.Parent!.Value);
        Assert.Equal(1, updated.UpdatedBy);
        _entitiesService.Received(1).UpdateEntity(entity);
    }

    /// <summary>
    /// The payload reaches the service untouched — including the row ids, which the reconcile
    /// deliberately ignores. The controller used to decide per property whether to create, update
    /// or delete it, and got all three wrong (see EntityPropertyReconcileTests).
    /// </summary>
    [Fact]
    public void TestUpdateHandsTheWholePropertySetToTheService()
    {
        var entity = MakeEntity(1, "host");
        _entitiesService.GetEntity(1).Returns(entity);

        var properties = new List<EntitiesPropertyDto>
        {
            new EntitiesPropertyDto { Id = 10, Type = "name", Value = "server-a", Name = "name" },
            new EntitiesPropertyDto { Id = 0, Type = "ip", Value = "10.0.0.1", Name = "ip" },
            // Two rows of one type: a multi-valued property, resolved from the definition now.
            new EntitiesPropertyDto { Id = 11, Type = "ip", Value = "10.0.0.2", Name = "ip" }
        };

        var dto = new EntityDto
        {
            Id = 1,
            DefinitionName = "host",
            Status = "active",
            EntitiesProperties = properties
        };

        var result = _controller.Update(1, dto);

        Assert.IsType<OkObjectResult>(result.Result);

        _entitiesService.Received(1).ValidatePropertyList("host", properties);
        _entitiesService.Received(1).ReplaceProperties(entity, properties);
        _entitiesService.Received(1).UpdateEntity(entity);

        // Reconciling is the service's job now; the controller no longer deletes anything by type.
        _entitiesService.DidNotReceive().TryDeleteEntitiesProperty(Arg.Any<string>(), Arg.Any<int>());
        _entitiesService.DidNotReceive().UpdateEntity(Arg.Is<Entity>(e => e != entity));
    }

    /// <summary>An entity that does not exist is a 404, not the 500 this used to answer.</summary>
    [Fact]
    public void TestUpdateReturns404WhenTheEntityIsMissing()
    {
        _entitiesService.GetEntity(999)
            .Returns<Entity>(_ => throw new DataNotFoundException("entities", "999"));

        var dto = new EntityDto
        {
            Id = 999,
            DefinitionName = "host",
            Status = "active",
            EntitiesProperties = new List<EntitiesPropertyDto>()
        };

        var result = _controller.Update(999, dto);

        Assert.IsType<NotFoundResult>(result.Result);
        _entitiesService.DidNotReceive().UpdateEntity(Arg.Any<Entity>());
    }

    /// <summary>
    /// A property set that does not validate is a 400: the reconcile reads an omitted property as
    /// "cleared", so a payload that is merely incomplete must never reach it.
    /// </summary>
    [Fact]
    public void TestUpdateReturns400OnInvalidPropertyList()
    {
        var entity = MakeEntity(1, "host");
        _entitiesService.GetEntity(1).Returns(entity);
        _entitiesService
            .When(x => x.ValidatePropertyList("host", Arg.Any<List<EntitiesPropertyDto>>()))
            .Do(_ => throw new Exception("Property name is required"));

        var dto = new EntityDto
        {
            Id = 1,
            DefinitionName = "host",
            Status = "active",
            EntitiesProperties = new List<EntitiesPropertyDto>()
        };

        var result = _controller.Update(1, dto);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Equal("Property name is required", badRequest.Value);
        _entitiesService.DidNotReceive().ReplaceProperties(Arg.Any<Entity>(), Arg.Any<List<EntitiesPropertyDto>>());
        _entitiesService.DidNotReceive().UpdateEntity(Arg.Any<Entity>());
    }

    [Fact]
    public void TestUpdateReturns500OnError()
    {
        var entity = MakeEntity(1, "host");
        _entitiesService.GetEntity(1).Returns(entity);
        _entitiesService.ReplaceProperties(entity, Arg.Any<List<EntitiesPropertyDto>>())
            .Returns<List<EntitiesProperty>>(_ => throw new Exception("boom"));

        var dto = new EntityDto
        {
            Id = 1,
            DefinitionName = "host",
            Status = "active",
            EntitiesProperties = new List<EntitiesPropertyDto>()
        };

        var result = _controller.Update(1, dto);

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);
    }

    #endregion

    #region Create

    [Fact]
    public void TestCreateWithoutParent()
    {
        var created = MakeEntity(5, "host");
        _entitiesService.CreateInstance(1, "host", 0).Returns(created);

        var properties = new List<EntitiesPropertyDto>
        {
            new EntitiesPropertyDto { Id = 0, Type = "name", Value = "server-a", Name = "name" }
        };

        var dto = new EntityDto
        {
            DefinitionName = "host",
            Status = "active",
            EntitiesProperties = properties
        };

        var result = _controller.Create(dto);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var entity = Assert.IsType<Entity>(okResult.Value);

        Assert.Equal(5, entity.Id);
        _entitiesService.Received(1).ValidatePropertyList("host", properties);
        _entitiesService.Received(1).UpdateEntity(created);
    }

    [Fact]
    public void TestCreateWithParent()
    {
        var created = MakeEntity(6, "host");
        _entitiesService.CreateInstance(1, "host", 4).Returns(created);

        var dto = new EntityDto
        {
            DefinitionName = "host",
            Status = "active",
            Parent = 4,
            EntitiesProperties = new List<EntitiesPropertyDto>()
        };

        var result = _controller.Create(dto);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var entity = Assert.IsType<Entity>(okResult.Value);

        Assert.Equal(6, entity.Id);
        _entitiesService.Received(1).CreateInstance(1, "host", 4);
        _entitiesService.Received(1).UpdateEntity(created);
    }

    [Fact]
    public void TestCreateReturns500OnInvalidPropertyList()
    {
        _entitiesService
            .When(x => x.ValidatePropertyList("broken", Arg.Any<List<EntitiesPropertyDto>>()))
            .Do(_ => throw new EntityDefinitionNotFoundException("broken"));

        var dto = new EntityDto
        {
            DefinitionName = "broken",
            Status = "active",
            EntitiesProperties = new List<EntitiesPropertyDto>()
        };

        var result = _controller.Create(dto);

        var statusResult = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);
    }

    #endregion
}
