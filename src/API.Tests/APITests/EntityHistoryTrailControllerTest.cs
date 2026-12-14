using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using DAL.Auditing;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Entities;
using NSubstitute;
using ServerServices.Governance;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// S68 (T512, T513) at the API: the generic trail no longer serves the entity map — its rows hold a person's email and
/// phone, and its read rule is the entity history's — and every /Entities write request is one change set, however many
/// saves the service makes for it. The history's own rules are <c>EntityRiskContextServiceTest</c>.
/// </summary>
[TestSubject(typeof(EntitiesController))]
public class EntityHistoryTrailControllerTest : BaseControllerTest
{
    private readonly IEntitiesService _entities = Substitute.For<IEntitiesService>();
    private readonly IAuditTrailService _auditTrail = Substitute.For<IAuditTrailService>();

    private T Resolve<T>() where T : ControllerBase
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "testUser")], "Bearer"))
        });

        return ResolveController<T>(s =>
        {
            s.AddSingleton(_entities);
            s.AddSingleton(_auditTrail);
            s.AddSingleton(accessor);
        });
    }

    [Theory]
    [InlineData(nameof(Entity), "/Entities/12/History")]
    [InlineData(nameof(EntitiesProperty), "/Entities/{entityId}/History")]
    public async Task TestTheGenericTrailRefusesTheEntityMap(string entityType, string route)
    {
        Assert.Contains(entityType, AuditTrailService.AuditedTypes);

        var result = await Resolve<AuditTrailController>().GetForRecord(entityType, 12);

        var bad = Assert.IsType<BadRequestObjectResult>(result.Result);
        var body = JsonDocument.Parse(JsonSerializer.Serialize(bad.Value)).RootElement;
        Assert.Equal(("use_entity_history", route),
            (body.GetProperty("error").GetString(), body.GetProperty("route").GetString()));
        await _auditTrail.DidNotReceive().GetForRecordAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task TestTheGenericTrailStillServesAnotherAuditedType()
    {
        _auditTrail.GetForRecordAsync(nameof(Risk), 1, 500).Returns(new List<AuditLog>());

        var result = await Resolve<AuditTrailController>().GetForRecord(nameof(Risk), 1);

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Fact]
    public void TestCreatingAnEntityIsOneChangeSet()
    {
        var seen = new List<string?>();
        _entities.CreateInstance(Arg.Any<int>(), "organizationUnit", Arg.Any<int>())
            .Returns(_ => { seen.Add(AuditCorrelation.CurrentId); return new Entity { Id = 55, DefinitionName = "organizationUnit" }; });
        _entities.When(s => s.UpdateEntity(Arg.Any<Entity>())).Do(_ => seen.Add(AuditCorrelation.CurrentId));

        var result = Resolve<EntitiesController>().Create(new EntityDto
            { DefinitionName = "organizationUnit", Status = "active", Parent = 1, EntitiesProperties = [] });

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(2, seen.Count);
        Assert.NotNull(seen[0]);
        Assert.Equal(seen[0], seen[1]);
        Assert.Null(AuditCorrelation.CurrentId);
    }

    [Fact]
    public void TestUpdatingAnEntityIsOneChangeSet()
    {
        var seen = new List<string?>();
        _entities.GetEntity(12).Returns(new Entity { Id = 12, DefinitionName = "organizationUnit", Status = "active" });
        _entities.ReplaceProperties(Arg.Any<Entity>(), Arg.Any<List<EntitiesPropertyDto>>())
            .Returns(_ => { seen.Add(AuditCorrelation.CurrentId); return []; });
        _entities.When(s => s.UpdateEntity(Arg.Any<Entity>())).Do(_ => seen.Add(AuditCorrelation.CurrentId));

        var result = Resolve<EntitiesController>().Update(12, new EntityDto
            { Id = 12, DefinitionName = "organizationUnit", Status = "inactive", Parent = 1, EntitiesProperties = [] });

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(2, seen.Count);
        Assert.NotNull(seen[0]);
        Assert.Equal(seen[0], seen[1]);
        Assert.Null(AuditCorrelation.CurrentId);
    }

    [Fact]
    public void TestDeletingAnEntityIsAChangeSetOfItsOwn()
    {
        var seen = new List<string?>();
        _entities.DeleteEntity(Arg.Any<int>()).Returns(ci =>
        {
            seen.Add(AuditCorrelation.CurrentId);
            return new Entity { Id = ci.Arg<int>() };
        });

        var controller = Resolve<EntitiesController>();
        Assert.IsType<OkResult>(controller.DeleteOne(12));
        Assert.IsType<OkResult>(controller.DeleteOne(13));

        Assert.Equal(2, seen.Count);
        Assert.All(seen, Assert.NotNull);
        Assert.NotEqual(seen[0], seen[1]);
        Assert.Null(AuditCorrelation.CurrentId);
    }
}
