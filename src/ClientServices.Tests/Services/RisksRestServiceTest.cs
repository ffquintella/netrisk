using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Tests.Mock;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

public class RisksRestServiceTest: BaseServiceTest
{
    private readonly IRisksService _risksService;
    
    public RisksRestServiceTest()
    {
        _risksService = _serviceProvider.GetRequiredService<IRisksService>();
    }
    
    [Fact]
    public async Task TestGetIncidentResponsePlanAsync()
    {

        var irps = await _risksService.GetIncidentResponsePlanAsync(1);
        
        Assert.NotNull(irps);
        Assert.Equal("Test", irps.Name);

        
    }

    [Fact]
    public async Task TestAssociateRiskToIncidentResponsePlanAsync()
    {
        // Resolved against StubRestBackend rather than the class-wide NSubstitute container: this is
        // a PATCH, so it now goes through RestServiceBase.MutatingClient, and MockSetup can only
        // stand in for GetReliableClient — IRestService.GetClient returns a concrete RestClient, so
        // its stub hands back null.
        using var backend = new StubRestBackend();
        var service = ResolveWith<IRisksService>(backend);

        backend.OnStatus(Method.Patch, "/Risks/1/IncidentResponsePlan/1", HttpStatusCode.OK);
        backend.OnStatus(Method.Patch, "/Risks/2/IncidentResponsePlan/2", HttpStatusCode.NotFound);

        await service.AssociateRiskToIncidentResponsePlanAsync(1,1);

        await Assert.ThrowsAsync<DataNotFoundException>(async () => await service.AssociateRiskToIncidentResponsePlanAsync(2,2));
    }

    /// <summary>
    /// M72 D6: unlinking sends <c>DELETE /Risks/{id}/IncidentResponsePlan</c> — through the mutating client, so not
    /// through <see cref="MockSetup"/> (see the test above) — and maps a missing risk to
    /// <see cref="DataNotFoundException"/>.
    /// </summary>
    [Fact]
    public async Task TestUnlinkIncidentResponsePlanAsync()
    {
        using var backend = new StubRestBackend();
        var service = ResolveWith<IRisksService>(backend);

        backend.OnStatus(Method.Delete, "/Risks/1/IncidentResponsePlan", HttpStatusCode.OK);
        backend.OnStatus(Method.Delete, "/Risks/2/IncidentResponsePlan", HttpStatusCode.NotFound);

        await service.UnlinkIncidentResponsePlanAsync(1);
        Assert.Equal("DELETE", backend.LastRequest.Method);
        Assert.Equal("/Risks/1/IncidentResponsePlan", backend.LastRequest.Path);

        await Assert.ThrowsAsync<DataNotFoundException>(async () => await service.UnlinkIncidentResponsePlanAsync(2));
    }

    /// <summary>
    /// A refusal is told apart from a failure: a 403 (the plan permission, or the third line) keeps its status, and a
    /// server error stays a communication error. Neither is reported as success.
    /// </summary>
    [Fact]
    public async Task TestUnlinkIncidentResponsePlanAsyncRaisesARefusalAndAFailure()
    {
        using var backend = new StubRestBackend();
        var service = ResolveWith<IRisksService>(backend);

        backend.OnStatus(Method.Delete, "/Risks/3/IncidentResponsePlan", HttpStatusCode.Forbidden);
        backend.OnStatus(Method.Delete, "/Risks/4/IncidentResponsePlan", HttpStatusCode.InternalServerError);

        var refused = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => service.UnlinkIncidentResponsePlanAsync(3));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        await Assert.ThrowsAsync<RestComunicationException>(() => service.UnlinkIncidentResponsePlanAsync(4));
    }
}