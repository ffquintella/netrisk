using System.Net;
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
/// M91 (T599, S78): the awaited host deletion delete_host uses — <c>IHostsService.Delete</c> is <c>async void</c>, so a
/// refusal was never seen. Over the production-shaped client (<c>ThrowsOnErrorResponses</c>) it is sent exactly once,
/// and a refusal arrives as the exception the agent tool maps by type, never as a success.
/// </summary>
[TestSubject(typeof(HostsRestService))]
public class HostDeleteRestServiceTest : BaseServiceTest
{
    private const string Route = "/Hosts/7";

    private readonly StubRestBackend _backend = new() { ThrowsOnErrorResponses = true };
    private readonly IHostsService _hosts;

    public HostDeleteRestServiceTest()
    {
        _hosts = ResolveWith<IHostsService>(_backend);
    }

    [Fact]
    public async Task TestDeletingAHostSendsOneDeleteAndCompletesWhenTheServerAnswers()
    {
        _backend.OnStatus(Method.Delete, Route, HttpStatusCode.OK);

        await _hosts.DeleteHostAsync(7);

        Assert.True(_backend.Sent(Method.Delete, Route));
        Assert.Single(_backend.Requests);
    }

    [Fact]
    public async Task TestARefusedHostDeletionIsTheExceptionOfItsStatus()
    {
        // 404: missing, or outside the caller's scope (the server's query filter) — one answer for both.
        _backend.OnStatus(Method.Delete, Route, HttpStatusCode.NotFound);
        await Assert.ThrowsAsync<DataNotFoundException>(() => _hosts.DeleteHostAsync(7));

        _backend.OnStatus(Method.Delete, Route, HttpStatusCode.Forbidden);
        var forbidden = await Assert.ThrowsAsync<InvalidHttpRequestException>(() => _hosts.DeleteHostAsync(7));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        _backend.OnStatus(Method.Delete, Route, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<RestComunicationException>(() => _hosts.DeleteHostAsync(7));

        _backend.OnTransportFailure(Method.Delete, Route);
        await Assert.ThrowsAsync<RestComunicationException>(() => _hosts.DeleteHostAsync(7));
        Assert.Equal(4, _backend.Requests.Count); // one request per call: a deletion is never retried
    }
}
