using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using ClientServices.Interfaces;
using ClientServices.Services;
using ClientServices.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Model.Assessments;
using Model.Exceptions;
using RestSharp;
using Xunit;

namespace ClientServices.Tests.Services;

/// <summary>
/// M85 (T535, T537, S71): the desktop's calls for typed answers — the entity a draft names, the entity options of a
/// question and the entity filter preview, with the server's refusal reason kept.
/// </summary>
[TestSubject(typeof(AssessmentsRestService))]
public class AssessmentsRestServiceAnswerTypesTest : BaseServiceTest
{
    private const string Options = "/Assessments/runs/10/questions/7/entity-options";
    private const string Preview = "/Assessments/entity-filter/preview";

    private readonly StubRestBackend _backend = new();
    private readonly IAssessmentsService _service;

    public AssessmentsRestServiceAnswerTypesTest()
    {
        _service = ResolveWith<IAssessmentsService>(_backend);
    }

    [Fact]
    public async Task TestADraftSendsTheEntityChosen()
    {
        _backend.On(Method.Patch, "/Assessments/runs/10/answers", new AssessmentRunAnswer
        {
            Id = 1, AssessmentRunId = 10, AssessmentQuestionId = 7, AnswerContentJson = "\"App (#42)\"", EntityId = 42
        });

        var saved = await _service.SaveDraftAnswerAsync(10, 7, "\"App (#42)\"", entityId: 42);

        Assert.Equal(42, saved!.EntityId);
        Assert.Matches(new System.Text.RegularExpressions.Regex("\"entityId\"\\s*:\\s*42\\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase), _backend.LastRequest.Body);
    }

    [Fact]
    public async Task TestTheEntityOptionsAreReadWithTheSearchAndLimit()
    {
        _backend.OnGet(Options, new List<AssessmentEntityOption> { new() { Id = 4, Name = "App Rio", Type = "application" } });

        var options = await _service.GetEntityOptionsAsync(10, 7, " rio ", 20);

        var option = Assert.Single(options);
        Assert.Equal("App Rio (#4)", option.Label);
        Assert.Contains("search=rio", _backend.LastRequest.Query);
        Assert.Contains("limit=20", _backend.LastRequest.Query);
    }

    [Fact]
    public async Task TestTheEntityOptionsAreEmptyWhenTheServerRefusesOrCannotBeReached()
    {
        _backend.OnStatus(Method.Get, Options, HttpStatusCode.BadRequest);
        Assert.Empty(await _service.GetEntityOptionsAsync(10, 7, null));

        _backend.OnTransportFailure(Method.Get, Options);
        Assert.Empty(await _service.GetEntityOptionsAsync(10, 7, null));
    }

    [Fact]
    public async Task TestThePreviewReturnsTheCount()
    {
        _backend.On(Method.Post, Preview, new AssessmentEntityFilterPreview { Count = 12 });

        var preview = await _service.PreviewEntityFilterAsync("{\"types\":[\"application\"]}");

        Assert.Equal(12, preview.Count);
        Assert.Contains("application", _backend.LastRequest.Body);
    }

    [Fact]
    public async Task TestARefusedFilterRaisesTheServersReason()
    {
        _backend.On(Method.Post, Preview,
            new { error = "invalid_parameter", parameterName = "entityFilterJson", message = "Mapping 'owner' not found" },
            HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<InvalidParameterException>(() => _service.PreviewEntityFilterAsync("{\"filter\":\"owner==x\"}"));

        Assert.Equal("Mapping 'owner' not found", ex.Message);
    }

    [Fact]
    public async Task TestAFailedPreviewIsAnInvalidOperation()
    {
        _backend.OnStatus(Method.Post, Preview, HttpStatusCode.InternalServerError);
        await Assert.ThrowsAsync<System.InvalidOperationException>(() => _service.PreviewEntityFilterAsync(null));

        _backend.OnTransportFailure(Method.Post, Preview);
        await Assert.ThrowsAsync<System.InvalidOperationException>(() => _service.PreviewEntityFilterAsync(null));
    }
}
