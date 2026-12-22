using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// T629, T630, T631 (S80): the three awaited deletions the agent's <c>delete_incident</c>, <c>delete_response_plan</c> and
/// <c>delete_response_plan_task</c> call, over the production-shaped client (it throws on any error response). Each
/// goes to its screen's route and is sent exactly once; a refusal is an exception that still carries the status the
/// server answered, which is what lets the agent tell a refusal (401/403) from a missing item (404), an invalid request
/// (400/409/422) and a server failure — and a transport failure carries none, so it is never mistaken for a refusal.
/// </summary>
[TestSubject(typeof(IncidentsRestService))]
[TestSubject(typeof(IncidentResponsePlansRestService))]
public class IncidentAndPlanDeleteRestServiceTest : BaseServiceTest
{
    private const string Incident = "/Incidents/12";
    private const string Plan = "/IncidentResponsePlans/3";
    private const string PlanTask = "/IncidentResponsePlans/3/Tasks/11";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IIncidentsService _incidents;
    private readonly IIncidentResponsePlansService _plans;

    public IncidentAndPlanDeleteRestServiceTest()
    {
        _incidents = ResolveWith<IIncidentsService>(_backend);
        _plans = ResolveWith<IIncidentResponsePlansService>(_backend);
    }

    public static TheoryData<string> Routes => new() { Incident, Plan, PlanTask };

    private Task Delete(string route) => route switch
    {
        Incident => _incidents.DeleteAsync(12),
        Plan => _plans.DeleteAsync(3),
        PlanTask => _plans.DeleteTaskAsync(3, 11),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    /// <summary>The status the exception chain carries, the way <c>AgentToolErrors.From</c> walks it.</summary>
    private static HttpStatusCode? StatusOf(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is HttpRequestException { StatusCode: { } http }) return http;
            if (e is InvalidHttpRequestException { StatusCode: { } invalid }) return invalid;
        }
        return null;
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task TestADeletionGoesToItsScreenRouteOnce(string route)
    {
        _backend.OnStatus(Method.Delete, route, HttpStatusCode.OK);

        await Delete(route);

        Assert.Equal(new[] { "DELETE " + route },
            _backend.Requests.Select(r => r.Method.ToUpperInvariant() + " " + r.Path));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task TestARefusedDeletionKeepsTheStatusTheServerAnswered(string route)
    {
        var statuses = new List<HttpStatusCode>
        {
            HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound,
            HttpStatusCode.Conflict, HttpStatusCode.InternalServerError
        };

        foreach (var status in statuses)
        {
            _backend.OnStatus(Method.Delete, route, status);
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => Delete(route));
            Assert.Equal(status, StatusOf(ex));
        }

        // One request per call: a deletion is never retried, not even on a 5xx.
        Assert.Equal(statuses.Count, _backend.Requests.Count);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task TestADeletionThatNeverReachesTheServerCarriesNoStatus(string route)
    {
        _backend.OnTransportFailure(Method.Delete, route);

        var ex = await Assert.ThrowsAsync<RestComunicationException>(() => Delete(route));

        Assert.Null(StatusOf(ex));
        Assert.Single(_backend.Requests);
    }
}
