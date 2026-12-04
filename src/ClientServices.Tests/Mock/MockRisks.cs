using System.Net;
using System.Text.Json;
using System.Threading;
using DAL.Entities;
using NSubstitute;
using RestSharp;

namespace ClientServices.Tests.Mock;

public static class MockRisks
{
    public static void ConfigureMocks(ref IRestClient mockClient)
    {
        mockClient.ExecuteAsync( Arg.Is<RestRequest>(rq => rq.Resource == "/Risks/1/IncidentResponsePlan"), Arg.Any<CancellationToken>())
            .Returns(new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                Content = JsonSerializer.Serialize(new IncidentResponsePlan
                {
                    Id = 1,
                    Name = "Test",
                    Description = "Test"
                }),
                ContentType = "application/json",
                ContentLength = 2
            });
        
        mockClient.ExecuteAsync( Arg.Is<RestRequest>(rq => rq.Resource == "/Risks/1/IncidentResponsePlan/1" && rq.Method == Method.Patch), Arg.Any<CancellationToken>())
            .Returns(new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed
            });
        mockClient.ExecuteAsync( Arg.Is<RestRequest>(rq => rq.Resource == "/Risks/2/IncidentResponsePlan/2" && rq.Method == Method.Patch), Arg.Any<CancellationToken>())
            .Returns(new RestResponse
            {
                StatusCode = HttpStatusCode.NotFound,
                ResponseStatus = ResponseStatus.Completed
            });

        // M72 D6: unlinking a plan. Like the PATCH above, the service sends it through the mutating client, which
        // this mock cannot stand in for; RisksRestServiceTest drives it through StubRestBackend. Kept for parity.
        mockClient.ExecuteAsync( Arg.Is<RestRequest>(rq => rq.Resource == "/Risks/1/IncidentResponsePlan" && rq.Method == Method.Delete), Arg.Any<CancellationToken>())
            .Returns(new RestResponse
            {
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed
            });
        mockClient.ExecuteAsync( Arg.Is<RestRequest>(rq => rq.Resource == "/Risks/2/IncidentResponsePlan" && rq.Method == Method.Delete), Arg.Any<CancellationToken>())
            .Returns(new RestResponse
            {
                StatusCode = HttpStatusCode.NotFound,
                ResponseStatus = ResponseStatus.Completed
            });
    }
}