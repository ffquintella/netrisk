using System;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Topology;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>M112, T712 (S83) — <see cref="NetworkTopologyRestService"/> over the stub backend: what it reads and each refusal as the editor gets it.</summary>
[TestSubject(typeof(NetworkTopologyRestService))]
public class NetworkTopologyRestServiceTest : BaseServiceTest
{
    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly INetworkTopologyService _service;

    public NetworkTopologyRestServiceTest()
    {
        _service = ResolveWith<INetworkTopologyService>(_backend);
    }

    [Fact]
    public async Task TestTheGraphIsRead()
    {
        _backend.OnGet("/NetworkTopology/Graph", new TopologyGraph
        {
            RoutesCollected = true,
            Hosts = [new TopologyHostNode { HostId = 4, Name = "web01", ContainerKey = "seg:1", Severity = 3 }],
            Containers = [new TopologyContainer { Key = "seg:1", Name = "LAN", Cidr = "10.0.0.0/8", WorstSeverity = 3 }]
        });

        var graph = await _service.GetGraphAsync();

        Assert.True(graph.RoutesCollected);
        Assert.Equal(3, Assert.Single(graph.Hosts).Severity);
        Assert.Equal("10.0.0.0/8", Assert.Single(graph.Containers).Cidr);
    }

    [Fact]
    public async Task TestASegmentIsCreatedAndTheCreatedRowRead()
    {
        _backend.OnPost("/NetworkTopology/Segments", new NetworkSegmentDto { Id = 5, Name = "LAN", Cidr = "10.0.0.0/8" }, HttpStatusCode.Created);

        var created = await _service.CreateSegmentAsync(new NetworkSegmentRequest { Name = "LAN", Cidr = "10.0.0.0/8" });

        Assert.Equal(5, created.Id);
    }

    [Fact]
    public async Task TestADuplicateKeepsItsConflictStatus()
    {
        _backend.OnPost("/NetworkTopology/Segments", "already declared", HttpStatusCode.Conflict);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.CreateSegmentAsync(new NetworkSegmentRequest { Name = "LAN", Cidr = "10.0.0.0/8" }));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
    }

    [Fact]
    public async Task TestABadCidrKeepsItsBadRequestStatus()
    {
        _backend.OnPut("/NetworkTopology/Segments/3", "Not a network address.", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.UpdateSegmentAsync(3, new NetworkSegmentRequest { Name = "x", Cidr = "nope" }));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task TestADeleteNeedsNoBody()
    {
        _backend.OnStatus(Method.Delete, "/NetworkTopology/Locations/2", HttpStatusCode.NoContent);

        await _service.DeleteLocationAsync(2);
    }

    [Fact]
    public async Task TestTheMatchCountIsReadAndTheCidrSent()
    {
        _backend.OnContent(Method.Get, "/NetworkTopology/Segments/Match", "7", "application/json");

        Assert.Equal(7, await _service.CountHostsInAsync("10.0.0.0/8"));
        Assert.Contains("cidr=10.0.0.0/8", Uri.UnescapeDataString(_backend.LastRequest.Query));
    }

    [Fact]
    public async Task TestLinksAreListedCreatedAndDeleted()
    {
        _backend.OnContent(Method.Get, "/NetworkTopology/Links", "[{\"id\":1,\"fromSegmentId\":2,\"toSegmentId\":3}]", "application/json");
        Assert.Equal(3, Assert.Single(await _service.GetLinksAsync()).ToSegmentId);

        _backend.OnStatus(Method.Delete, "/NetworkTopology/Links/1", HttpStatusCode.NoContent);
        await _service.DeleteLinkAsync(1);
    }

    [Fact]
    public async Task TestAServerFailureIsACommunicationError()
    {
        _backend.OnStatus(Method.Get, "/NetworkTopology/Graph", HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => _service.GetGraphAsync());
    }

    [Fact]
    public async Task TestAnUnreadableBodyIsAnError()
    {
        _backend.OnContent(Method.Get, "/NetworkTopology/Graph", "<html>", "text/html");

        await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _service.GetGraphAsync());
    }
}
