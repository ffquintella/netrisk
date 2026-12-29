using System;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Topology;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// M112, T712 (S83) — <see cref="NetworkTopologyController"/>: every action carries a permission (reading the map is
/// <c>hosts</c>, declaring or deleting is <c>hosts_create</c> or <c>hosts_delete</c>), and how each refusal is answered. The rules and the
/// entity scope are <c>NetworkTopologyServiceInMemoryTest</c>'s.
/// </summary>
[TestSubject(typeof(NetworkTopologyController))]
public class NetworkTopologyControllerTest : BaseControllerTest
{
    private readonly INetworkTopologyService _service = Substitute.For<INetworkTopologyService>();

    private NetworkTopologyController Controller()
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "testUser")], "Bearer"))
        });

        return ResolveController<NetworkTopologyController>(s =>
        {
            s.AddSingleton(_service);
            s.AddSingleton(accessor);
        });
    }

    private static int Status(IActionResult? result) => result switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => throw new InvalidOperationException($"Unexpected result {result?.GetType().Name}")
    };

    private static MethodInfo[] Actions() => typeof(NetworkTopologyController)
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToArray();

    [Fact]
    public void TestEveryActionNamesItsPermissionAndNoneIsAnonymous()
    {
        var type = typeof(NetworkTopologyController);
        Assert.Equal("NetworkTopology", type.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Empty(type.GetCustomAttributes<AllowAnonymousAttribute>(true));

        var actions = Actions();
        Assert.Equal(13, actions.Length);
        foreach (var action in actions)
        {
            Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>());
            Assert.NotNull(Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>(false)) as PermissionAuthorizeAttribute);
        }
    }

    [Theory]
    [InlineData(nameof(NetworkTopologyController.GetGraph), "GET", "hosts")]
    [InlineData(nameof(NetworkTopologyController.GetLocations), "GET", "hosts")]
    [InlineData(nameof(NetworkTopologyController.GetSegments), "GET", "hosts")]
    [InlineData(nameof(NetworkTopologyController.CountMatches), "GET", "hosts")]
    [InlineData(nameof(NetworkTopologyController.CreateLocation), "POST", "hosts_create")]
    [InlineData(nameof(NetworkTopologyController.UpdateLocation), "PUT", "hosts_create")]
    [InlineData(nameof(NetworkTopologyController.CreateSegment), "POST", "hosts_create")]
    [InlineData(nameof(NetworkTopologyController.UpdateSegment), "PUT", "hosts_create")]
    [InlineData(nameof(NetworkTopologyController.DeleteLocation), "DELETE", "hosts_delete")]
    [InlineData(nameof(NetworkTopologyController.DeleteSegment), "DELETE", "hosts_delete")]
    [InlineData(nameof(NetworkTopologyController.GetLinks), "GET", "hosts")]
    [InlineData(nameof(NetworkTopologyController.CreateLink), "POST", "hosts_create")]
    [InlineData(nameof(NetworkTopologyController.DeleteLink), "DELETE", "hosts_delete")]
    public void TestReadingNeedsHostsAndChangingNeedsTheHostWritePermissions(string name, string verb, string permission)
    {
        var action = Actions().Single(m => m.Name == name);

        Assert.Equal(verb, Assert.Single(action.GetCustomAttribute<HttpMethodAttribute>()!.HttpMethods));
        Assert.Equal(permission, Assert.IsType<PermissionAuthorizeAttribute>(Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>(false))).Permission);
    }

    [Fact]
    public async Task TestTheGraphIsAnswered()
    {
        var graph = new TopologyGraph { RoutesCollected = true };
        _service.GetGraphAsync(Arg.Any<CancellationToken>()).Returns(graph);

        var result = await Controller().GetGraph();

        Assert.Same(graph, Assert.IsType<OkObjectResult>(result).Value);
    }

    [Fact]
    public async Task TestCreatingASegmentIsA201WithItsLocation()
    {
        _service.CreateSegmentAsync(Arg.Any<NetworkSegmentRequest>(), Arg.Any<CancellationToken>())
            .Returns(new NetworkSegmentDto { Id = 7, Name = "LAN", Cidr = "10.0.0.0/8" });

        var result = await Controller().CreateSegment(new NetworkSegmentRequest { Name = "LAN", Cidr = "10.0.0.0/8" });

        var created = Assert.IsType<CreatedResult>(result);
        Assert.Equal("NetworkTopology/Segments/7", created.Location);
    }

    [Fact]
    public async Task TestAnInvalidParameterIsABadRequestWithTheReason()
    {
        _service.CreateSegmentAsync(Arg.Any<NetworkSegmentRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidParameterException("cidr", "Not a network address."));

        var result = await Controller().CreateSegment(new NetworkSegmentRequest());

        Assert.Equal("Not a network address.", Assert.IsType<BadRequestObjectResult>(result).Value);
    }

    [Fact]
    public async Task TestADuplicateNetworkIsAConflict()
    {
        _service.CreateSegmentAsync(Arg.Any<NetworkSegmentRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DataAlreadyExistsException("netrisk", "network_segments", "10.0.0.0/8", "already declared"));

        Assert.Equal(StatusCodes.Status409Conflict, Status(await Controller().CreateSegment(new NetworkSegmentRequest())));
    }

    [Fact]
    public async Task TestAnUnknownItemIsANotFound()
    {
        _service.DeleteSegmentAsync(9, Arg.Any<CancellationToken>()).ThrowsAsync(new DataNotFoundException("NetworkSegment", "9"));

        Assert.IsType<NotFoundResult>(await Controller().DeleteSegment(9));
    }

    [Fact]
    public async Task TestADeleteIsA204()
    {
        Assert.IsType<NoContentResult>(await Controller().DeleteLocation(3));
        await _service.Received(1).DeleteLocationAsync(3, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestAnUnexpectedFailureIsA500()
    {
        _service.GetGraphAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));

        Assert.Equal(StatusCodes.Status500InternalServerError, Status(await Controller().GetGraph()));
    }

    [Fact]
    public async Task TestCreatingALinkIsA201AndADuplicateIsA409()
    {
        _service.CreateLinkAsync(Arg.Any<NetworkLinkRequest>(), Arg.Any<CancellationToken>())
            .Returns(new NetworkLinkDto { Id = 4, FromSegmentId = 1, ToSegmentId = 2 });
        var created = Assert.IsType<CreatedResult>(await Controller().CreateLink(new NetworkLinkRequest { FromSegmentId = 1, ToSegmentId = 2 }));
        Assert.Equal("NetworkTopology/Links/4", created.Location);

        _service.CreateLinkAsync(Arg.Any<NetworkLinkRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DataAlreadyExistsException("netrisk", "network_segment_links", "1-2", "linked"));
        Assert.Equal(StatusCodes.Status409Conflict, Status(await Controller().CreateLink(new NetworkLinkRequest())));
    }

    [Fact]
    public async Task TestDeletingAMissingLinkIsA404()
    {
        _service.DeleteLinkAsync(9, Arg.Any<CancellationToken>()).ThrowsAsync(new DataNotFoundException("NetworkSegmentLink", "9"));
        Assert.IsType<NotFoundResult>(await Controller().DeleteLink(9));
    }
}
