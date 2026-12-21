using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.DI;
using ClientServices.Tests.Mock;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using NSubstitute;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// T458 (S61 §10.1): a server that requires the module's permission on <c>/Statistics</c> answers 403 to a user without
/// it. Every read answers that as an empty figure, keeps the session, and still raises a server error. Before, a 403 was
/// raised like a 500, and the synchronous import-sources read ran inside the sign-in event, so a user without
/// <c>vulnerabilities</c> had the event — and the sign-in command that raised it — fail on the dashboard's account.
/// </summary>
[TestSubject(typeof(StatisticsRestService))]
public class StatisticsRestServiceForbiddenTest : BaseServiceTest
{
    private readonly IAuthenticationService _authentication = Substitute.For<IAuthenticationService>();

    /// <summary>Each public read, the route it sends, and whether what it answered is the empty figure.</summary>
    private static readonly Dictionary<string, (string Route, Func<IStatisticsService, Task<bool>> AnswersEmpty)> Reads = new()
    {
        ["GetRisksOverTime"] = ("/Statistics/RisksOverTime", s => Task.FromResult(s.GetRisksOverTime().Count == 0)),
        ["GetRisksOverTimeAsync"] = ("/Statistics/RisksOverTime", async s => (await s.GetRisksOverTimeAsync()).Count == 0),
        ["GetVulnerabilityNumbersByTimeAsync"] = ("/Statistics/Vulnerabilities/NumbersByTime",
            async s => (await s.GetVulnerabilityNumbersByTimeAsync()) is { Open.Count: 0, Closed.Count: 0 }),
        ["GetVulnerabilitiesServerityByImportAsync"] = ("/Statistics/VulnerabilitiesSeverityByImport",
            async s => (await s.GetVulnerabilitiesServerityByImportAsync()).Count == 0),
        ["GetVulnerabilitiesDistribution"] = ("/Statistics/Vulnerabilities/Distribution",
            s => Task.FromResult(s.GetVulnerabilitiesDistribution().Count == 0)),
        ["GetVulnerabilitiesDistributionAsync"] = ("/Statistics/Vulnerabilities/Distribution",
            async s => (await s.GetVulnerabilitiesDistributionAsync()).Count == 0),
        ["GetVulnerabilityImportSources"] = ("/Statistics/Vulnerabilities/Sources",
            s => Task.FromResult(s.GetVulnerabilityImportSources().Count == 0)),
        ["GetVulnerabilitiesVerifiedPercentageAsync"] = ("/Statistics/Vulnerabilities/VerifiedPercentage",
            async s => await s.GetVulnerabilitiesVerifiedPercentageAsync() == 0f),
        ["GetRisksNumbersAsync"] = ("/Statistics/Risks/Numbers",
            async s => (await s.GetRisksNumbersAsync()) is { General.Total: 0, ByStatus.Statuses.Count: 0 }),
        ["GetRisksTopGroupsAsync"] = ("/Statistics/Risks/TopGroups", async s => (await s.GetRisksTopGroupsAsync()).Count == 0),
        ["GetRisksTopEntitiesAsync"] = ("/Statistics/Risks/TopEntities", async s => (await s.GetRisksTopEntitiesAsync()).Count == 0),
        ["GetVulnerabilityNumbers"] = ("/Statistics/Vulnerabilities/Numbers",
            s => Task.FromResult(s.GetVulnerabilityNumbers().Total == 0)),
        ["GetVulnerabilitiesNumbersByStatusAsync"] = ("/Statistics/Vulnerabilities/NumbersByStatus",
            async s => (await s.GetVulnerabilitiesNumbersByStatusAsync()).NumbersByStatus.Count == 0),
        ["GetSecurityControlStatistics"] = ("/Statistics/SecurityControls",
            s => Task.FromResult(s.GetSecurityControlStatistics().SecurityControls.Count == 0)),
        ["GetSecurityControlStatisticsAsync"] = ("/Statistics/SecurityControls",
            async s => (await s.GetSecurityControlStatisticsAsync()).SecurityControls.Count == 0),
        ["GetRisksVsCosts"] = ("/Statistics/RisksVsCosts", s => Task.FromResult(s.GetRisksVsCosts(0, 10).Count == 0)),
        ["GetRisksImpactVsProbability"] = ("/Statistics/RisksImpactVsProbability",
            s => Task.FromResult(s.GetRisksImpactVsProbability(0, 10).Count == 0)),
        ["GetEntitiesRiskValues"] = ("/Statistics/EntitiesRiskValues", s => Task.FromResult(s.GetEntitiesRiskValues().Count == 0))
    };

    /// <summary>
    /// The reads that keep a 403 a refusal (T459): the dashboard's <c>controls.security</c> panel must tell "no access"
    /// from "no controls" (S61 §6.6), so it reads through a method that raises the refusal instead of emptying it.
    /// </summary>
    private static readonly Dictionary<string, (string Route, Func<IStatisticsService, Task> Read)> Refusing = new()
    {
        ["GetSecurityControlStatisticsOrRefusalAsync"] = ("/Statistics/SecurityControls",
            s => s.GetSecurityControlStatisticsOrRefusalAsync())
    };

    public static TheoryData<string, bool> RefusingReadsOnBothClients()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in Refusing.Keys)
        {
            data.Add(name, true);
            data.Add(name, false);
        }
        return data;
    }

    public static TheoryData<string, bool> ReadsOnBothClients()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in Reads.Keys)
        {
            // The production client raises any non-2xx (ThrowOnAnyError); the plain one lets RestSharp's helper decide.
            data.Add(name, true);
            data.Add(name, false);
        }
        return data;
    }

    private IStatisticsService Over(StubRestBackend backend) => ServiceRegistration
        .GetServiceProvider(s =>
        {
            s.AddSingleton<IRestService>(backend);
            s.AddSingleton(_authentication);
        })
        .GetRequiredService<IStatisticsService>();

    /// <summary>Every read is in exactly one list: a new one must decide whether its 403 is an empty figure or a refusal.</summary>
    [Fact]
    public void TestEveryPublicReadIsCovered()
    {
        var reads = typeof(IStatisticsService).GetMethods();
        Assert.Equal(reads.Length, Reads.Count + Refusing.Count);
        Assert.All(reads, m => Assert.True(Reads.ContainsKey(m.Name) ^ Refusing.ContainsKey(m.Name), m.Name));
    }

    [Theory]
    [MemberData(nameof(RefusingReadsOnBothClients))]
    public async Task TestARefusingReadRaisesA403AsForbiddenAndKeepsTheSession(string read, bool throwsOnErrorResponses)
    {
        var (route, call) = Refusing[read];
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, route, HttpStatusCode.Forbidden);

        var raised = await Assert.ThrowsAsync<RestComunicationException>(() => call(Over(backend)));

        Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<System.Net.Http.HttpRequestException>(raised.InnerException).StatusCode);
        Assert.True(backend.Sent(Method.Get, route));
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    [Theory]
    [MemberData(nameof(RefusingReadsOnBothClients))]
    public async Task TestARefusingReadDiscardsTheSessionOnA401(string read, bool throwsOnErrorResponses)
    {
        var (route, call) = Refusing[read];
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, route, HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<RestComunicationException>(() => call(Over(backend)));

        _authentication.Received(1).DiscardAuthenticationToken();
    }

    [Theory]
    [MemberData(nameof(RefusingReadsOnBothClients))]
    public async Task TestARefusingReadRaisesA500(string read, bool throwsOnErrorResponses)
    {
        var (route, call) = Refusing[read];
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, route, HttpStatusCode.InternalServerError);

        var raised = await Assert.ThrowsAsync<RestComunicationException>(() => call(Over(backend)));

        Assert.NotEqual(HttpStatusCode.Forbidden, (raised.InnerException as System.Net.Http.HttpRequestException)?.StatusCode);
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    [Theory]
    [MemberData(nameof(ReadsOnBothClients))]
    public async Task TestA403IsAnEmptyFigureAndKeepsTheSession(string read, bool throwsOnErrorResponses)
    {
        var (route, answersEmpty) = Reads[read];
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, route, HttpStatusCode.Forbidden);

        Assert.True(await answersEmpty(Over(backend)));

        Assert.True(backend.Sent(Method.Get, route));
        _authentication.DidNotReceive().DiscardAuthenticationToken();
    }

    /// <summary>Only the refusal is quiet: a server error still reaches the caller, as it did before.</summary>
    [Theory]
    [MemberData(nameof(ReadsOnBothClients))]
    public async Task TestA500IsStillRaised(string read, bool throwsOnErrorResponses)
    {
        var (route, answersEmpty) = Reads[read];
        var backend = new StubRestBackend { ThrowsOnErrorResponses = throwsOnErrorResponses };
        backend.OnStatus(Method.Get, route, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<RestComunicationException>(() => answersEmpty(Over(backend)));
    }
}
