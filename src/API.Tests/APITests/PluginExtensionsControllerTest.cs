using System;
using System.Globalization;
using System.Threading.Tasks;
using API.Controllers;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Model.Exceptions;
using Model.Plugins;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Plugins.Extensions;
using Xunit;

namespace API.Tests.APITests;

/// <summary>
/// T615, T616 (S79 D4.4, D4.6): the endpoints hand the caller's culture and the request to the extension service, and map
/// each refusal to its status. What is offered and refused is <c>PluginUiCatalogProjectionTest</c>'s and
/// <c>PluginExtensionQueryTest</c>'s.
/// </summary>
[TestSubject(typeof(PluginExtensionsController))]
public class PluginExtensionsControllerTest : BaseControllerTest
{
    private readonly IPluginExtensionService _extensions = API.Tests.Mock.MockedPluginExtensionService.Create();
    private readonly PluginExtensionsController _controller;

    public PluginExtensionsControllerTest()
    {
        _controller = ResolveController<PluginExtensionsController>(s => s.AddSingleton(_extensions));
        _controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    private Task<ActionResult<PluginQueryResultView>> QueryAsync() =>
        _controller.Query("example.board", "board", "hosts", new PluginQueryInput());

    private void Refuse(string code, TimeSpan? retryAfter = null) =>
        _extensions.QueryAsync(default!, default!, default!, default, default!).ReturnsForAnyArgs<PluginQueryResultView>(_ =>
            throw new PluginQueryRefusedException(code, "a sentence of the host's") { RetryAfter = retryAfter });

    [Fact]
    public async Task TheCatalogueIsTheServicesAnswer()
    {
        var catalog = new PluginUiCatalogView { Items = { new PluginUiNavItemView { ItemId = "board" } } };
        _extensions.GetCatalogAsync(Arg.Any<CultureInfo>()).Returns(catalog);

        Assert.Same(catalog, Assert.IsType<OkObjectResult>((await _controller.Ui()).Result).Value);
    }

    /// <summary>The language the desktop shows wins over the profile's, and a header that names none does not.</summary>
    [Fact]
    public async Task TheCultureIsTheOneTheDesktopAsksFor()
    {
        _controller.Request.Headers.AcceptLanguage = "pt-BR";
        await _controller.Ui();
        await QueryAsync();

        await _extensions.Received(1).GetCatalogAsync(CultureInfo.GetCultureInfo("pt-BR"));
        await _extensions.Received(1).QueryAsync("example.board", "board", "hosts", Arg.Any<PluginQueryInput>(), CultureInfo.GetCultureInfo("pt-BR"));

        _extensions.ClearReceivedCalls();
        _controller.Request.Headers.AcceptLanguage = "not a language";
        await _controller.Ui();
        await _extensions.Received(1).GetCatalogAsync(Arg.Is<CultureInfo>(c => c.Name.StartsWith("en")));
    }

    /// <summary>A plugin that failed is an answer, not an error of this API.</summary>
    [Fact]
    public async Task AFailedPluginIsStill200()
    {
        var failed = new PluginQueryResultView { Outcome = PluginQueryOutcome.Failed };
        _extensions.QueryAsync(default!, default!, default!, default, default!).ReturnsForAnyArgs(failed);

        Assert.Same(failed, Assert.IsType<OkObjectResult>((await QueryAsync()).Result).Value);
    }

    [Theory]
    [InlineData(PluginQueryError.NotOffered, 403)]
    [InlineData(PluginQueryError.UnknownSource, 404)]
    [InlineData(PluginQueryError.InvalidInput, 422)]
    [InlineData(PluginQueryError.RateLimited, 429)]
    [InlineData("a_code_nobody_mapped", 403)]
    public async Task ARefusalHasItsStatusAndCode(string code, int status)
    {
        Refuse(code);

        var result = Assert.IsType<ObjectResult>((await QueryAsync()).Result);

        Assert.Equal(status, result.StatusCode);
        Assert.Equal(code, Assert.IsType<PluginQueryError>(result.Value).Code);
        Assert.False(_controller.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task ARateLimitedQuerySaysWhenToRetry()
    {
        Refuse(PluginQueryError.RateLimited, TimeSpan.FromSeconds(12.2));

        await QueryAsync();

        Assert.Equal("13", _controller.Response.Headers.RetryAfter.ToString());
    }
}
