using System;
using System.Threading.Tasks;
using API.Controllers;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Findings;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

/// <summary>T666: <c>/SlaConfigurations/alerts</c> — the HTTP contract of the deadline alert threshold.</summary>
[TestSubject(typeof(SlaConfigurationsController))]
public class SlaAlertSettingsControllerTest : BaseControllerTest
{
    private static SlaConfigurationsController Controller(ISlaService? sla = null) =>
        ResolveController<SlaConfigurationsController>(services =>
        {
            if (sla != null) services.AddSingleton(sla);
        });

    [Fact]
    public async Task TestReadReturnsTheThresholdInForce()
    {
        var result = await Controller().GetAlertSettings();

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(SlaAlertThreshold.All, Assert.IsType<SlaAlertSettings>(ok.Value).MinimumSeverity);
    }

    [Theory]
    [InlineData(SlaAlertThreshold.Off)]
    [InlineData(SlaAlertThreshold.High)]
    public async Task TestWriteStoresTheThresholdAndReturnsIt(SlaAlertThreshold threshold)
    {
        var sla = Substitute.For<ISlaService>();
        sla.SetAlertThresholdAsync(threshold, Arg.Any<int?>()).Returns(Task.FromResult(threshold));

        var result = await Controller(sla).SetAlertSettings(new SlaAlertSettings { MinimumSeverity = threshold });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(threshold, Assert.IsType<SlaAlertSettings>(ok.Value).MinimumSeverity);
        await sla.Received(1).SetAlertThresholdAsync(threshold, Arg.Any<int?>());
    }

    [Fact]
    public async Task TestAMissingBodyIsABadRequest()
    {
        var result = await Controller().SetAlertSettings(null!);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task TestAnUndefinedThresholdIsABadRequest()
    {
        var result = await Controller().SetAlertSettings(new SlaAlertSettings
        {
            MinimumSeverity = (SlaAlertThreshold)9
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task TestAnUnexpectedFailureIsAServerError()
    {
        var sla = Substitute.For<ISlaService>();
        sla.GetAlertThresholdAsync().ThrowsAsync(new InvalidOperationException("database down"));
        sla.SetAlertThresholdAsync(Arg.Any<SlaAlertThreshold>(), Arg.Any<int?>())
            .ThrowsAsync(new InvalidOperationException("database down"));

        var read = await Controller(sla).GetAlertSettings();
        var write = await Controller(sla).SetAlertSettings(new SlaAlertSettings());

        Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<StatusCodeResult>(read.Result).StatusCode);
        Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<StatusCodeResult>(write.Result).StatusCode);
    }
}
