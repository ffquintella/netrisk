using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Enums;
using JetBrains.Annotations;
using Model.Exceptions;
using Model.Findings;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>T666: the desktop client's read and write of the deadline alert threshold, on the API's wire format.</summary>
[TestSubject(typeof(FindingsAdminRestService))]
public class FindingsAdminSlaAlertRestServiceTest : BaseServiceTest
{
    private const string Route = "/SlaConfigurations/alerts";

    private readonly StubRestBackend _backend = new();
    private readonly IFindingsAdminService _service;

    public FindingsAdminSlaAlertRestServiceTest()
    {
        _service = ResolveWith<IFindingsAdminService>(_backend);
    }

    [Fact]
    public async Task TestTheThresholdIsReadFromTheServersNumericEnum()
    {
        // ASP.NET Core writes camelCase and enums as numbers: 3 is High.
        _backend.On(Method.Get, Route, "{\"minimumSeverity\":3}");

        var settings = await _service.GetSlaAlertSettingsAsync();

        Assert.Equal(SlaAlertThreshold.High, settings.MinimumSeverity);
    }

    [Fact]
    public async Task TestOffIsSentAsAPut()
    {
        _backend.On(Method.Put, Route, "{\"minimumSeverity\":-1}");

        var saved = await _service.SetSlaAlertSettingsAsync(new SlaAlertSettings
        {
            MinimumSeverity = SlaAlertThreshold.Off
        });

        Assert.Equal(SlaAlertThreshold.Off, saved.MinimumSeverity);
        Assert.Equal("PUT", _backend.LastRequest.Method.ToUpperInvariant());
        Assert.Contains("-1", _backend.LastRequest.Body);
    }

    [Fact]
    public async Task TestARefusedWriteKeepsTheServersExplanation()
    {
        _backend.On(Method.Put, Route,
            new { error = "invalid_parameter", parameterName = "threshold", message = "Unknown SLA alert threshold 9." },
            HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<InvalidHttpRequestException>(() =>
            _service.SetSlaAlertSettingsAsync(new SlaAlertSettings { MinimumSeverity = (SlaAlertThreshold)9 }));

        Assert.Contains("Unknown SLA alert threshold", ex.Message);
    }
}
