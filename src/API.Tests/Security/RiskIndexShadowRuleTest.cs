using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using DAL.Enums;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Entities;
using Model.RiskIndex;
using NSubstitute;
using ServerServices.Interfaces;
using ServerServices.RiskIndex.Profiles;
using ServerServices.RiskIndex.Read;
using ServerServices.Security;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// M71 (S61 §10, §12 P-1): the shadow pilot's exemption is a closed list. A holder of <c>risk_index_view</c> alone reads the
/// reference indicators and their history while the index is in shadow — and every other value read of the controller,
/// the summary included, still answers 403 <c>risk_index_in_shadow</c>. Each action runs against the real read service, so
/// a new read that forgets the shadow check, or a name added to the list, fails here. The routes' policy is evaluated too.
/// </summary>
[TestSubject(typeof(RiskIndexShadowRule))]
public class RiskIndexShadowRuleTest
{
    private const string Login = "viewer", UserId = "43";

    /// <summary>The reads that carry no index value (or are operational) and so never pass through the shadow rule.</summary>
    private static readonly string[] NotValues =
    [
        nameof(RiskIndexController.GetLatest), nameof(RiskIndexController.GetSnapshotDates),
        nameof(RiskIndexController.GetPublication), nameof(RiskIndexController.GetSources), nameof(RiskIndexController.GetRuns)
    ];

    private static readonly string[] Exempt =
        [nameof(RiskIndexController.GetIndicators), nameof(RiskIndexController.GetIndicatorHistory)];

    private static IEnumerable<MethodInfo> Reads() => typeof(RiskIndexController)
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        .Where(m => m.GetCustomAttributes<HttpGetAttribute>().Any());

    private static ClaimsPrincipal Principal(params string[] permissions)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, Login), new(ClaimTypes.Role, "analyst"), new(ClaimTypes.Sid, UserId) };
        claims.AddRange(permissions.Select(p => new Claim("Permission", p)));
        claims.AddRange(EntityScopeClaims.ForUser(isAdmin: false, permissions, []));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    /// <summary>The controller over the real read service, an empty database (no publication: shadow) and a view-only caller.</summary>
    private static RiskIndexController Controller()
    {
        var http = new DefaultHttpContext { User = Principal(RiskIndexPermissions.View) };
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        var users = Substitute.For<IUsersService>();
        users.GetUser(Login).Returns(new User { Value = int.Parse(UserId), Login = Login, Name = Login, Lang = "en" });

        var read = new RiskIndexReadService(new InMemoryDalService(Guid.NewGuid().ToString()), new RiskIndexReadCache(),
            new RiskIndexDerivedBudget(), Substitute.For<Serilog.ILogger>(), Substitute.For<IPermissionsService>());
        return new RiskIndexController(Substitute.For<Serilog.ILogger>(), accessor, users, read)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    /// <summary>Each parameter's default, with a valid value where the default alone would be refused for another reason.</summary>
    private static object? Argument(ParameterInfo parameter) => parameter.Name switch
    {
        "key" => RiskIndexReferenceIndicatorKeys.V1Cri,
        "reference" => "1",
        "kind" => RiskIndexObjectKind.Host,
        "tab" => RiskIndexTabGroup.Devices,
        _ when parameter.HasDefaultValue => parameter.DefaultValue,
        _ when parameter.ParameterType == typeof(CancellationToken) => CancellationToken.None,
        _ => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null
    };

    private static async Task<IActionResult?> InvokeAsync(RiskIndexController controller, MethodInfo action)
    {
        var task = (Task)action.Invoke(controller, action.GetParameters().Select(Argument).ToArray())!;
        await task;
        var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
        return (IActionResult?)result.GetType().GetProperty("Result")!.GetValue(result);
    }

    private static string? Error(IActionResult? result) =>
        System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(((ObjectResult)result!).Value))
            .RootElement.GetProperty("error").GetString();

    [Fact]
    public void TestTheExemptionIsExactlyTheTwoIndicatorReads()
    {
        Assert.Equal([nameof(IRiskIndexReadService.GetIndicatorHistoryAsync), nameof(IRiskIndexReadService.GetIndicatorsAsync)],
            RiskIndexShadowRule.ExemptReads.Order(StringComparer.Ordinal));
        Assert.True(RiskIndexShadowRule.IsExempt(nameof(IRiskIndexReadService.GetIndicatorsAsync)));
        Assert.False(RiskIndexShadowRule.IsExempt(nameof(IRiskIndexReadService.GetSummaryAsync)));
        Assert.False(RiskIndexShadowRule.IsExempt("getindicatorsasync"));
        Assert.False(RiskIndexShadowRule.IsExempt(null));
    }

    [Fact]
    public async Task TestAViewerReadsOnlyTheIndicatorsInShadow()
    {
        var reads = Reads().Where(m => !NotValues.Contains(m.Name)).ToList();
        Assert.Contains(reads, m => m.Name == nameof(RiskIndexController.GetSummary));
        Assert.All(Exempt, name => Assert.Contains(reads, m => m.Name == name));

        var answered = new List<string>();
        foreach (var action in reads)
        {
            var result = await InvokeAsync(Controller(), action);
            if (Exempt.Contains(action.Name))
            {
                Assert.IsType<OkObjectResult>(result);
                continue;
            }

            var refusal = Assert.IsType<ObjectResult>(result);
            if (refusal.StatusCode != StatusCodes.Status403Forbidden || Error(refusal) != RiskIndexErrors.InShadow)
                answered.Add($"{action.Name}: {refusal.StatusCode}");
        }

        Assert.Empty(answered);
    }

    [Fact]
    public async Task TestTheExemptReadsSayTheIndexIsInShadow()
    {
        var indicators = Assert.IsType<RiskIndexReferenceIndicatorsDto>(
            Assert.IsType<OkObjectResult>((await Controller().GetIndicators()).Result).Value);
        var history = Assert.IsType<RiskIndexReferenceIndicatorHistoryDto>(Assert.IsType<OkObjectResult>(
            (await Controller().GetIndicatorHistory(RiskIndexReferenceIndicatorKeys.SscRating)).Result).Value);

        Assert.Equal(RiskIndexPublicationState.Shadow, indicators.Publication);
        Assert.Equal(RiskIndexPublicationState.Shadow, history.Publication);
    }

    // --- the routes' policy, evaluated as the middleware does (the ExceptionalPublishPolicyTest harness) -------------

    private static IAuthorizationPolicyProvider Provider()
    {
        var faceId = Substitute.For<IFaceIDService>();
        faceId.IsFaceIDPluginEnabled().Returns(false);
        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        return (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            faceId, Substitute.For<IPluginsService>())!;
    }

    private static async Task<bool> AllowedAsync(ClaimsPrincipal principal, MethodInfo action)
    {
        var data = typeof(RiskIndexController).GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)).Cast<IAuthorizeData>().ToList();
        var policy = await AuthorizationPolicy.CombineAsync(Provider(), data);
        Assert.NotNull(policy);

        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = int.Parse(UserId), Enabled = true, Name = Login, Login = Login, Email = "viewer@example.test",
                Type = "local", Password = "secret"u8.ToArray()
            });
            db.SaveChanges();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        var authorization = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        return (await authorization.AuthorizeAsync(principal, http, policy!)).Succeeded;
    }

    [Theory]
    [InlineData(nameof(RiskIndexController.GetIndicators))]
    [InlineData(nameof(RiskIndexController.GetIndicatorHistory))]
    [InlineData(nameof(RiskIndexController.GetSummary))]
    public async Task TestTheM71RoutesAdmitAViewerAndRefuseEveryoneElse(string name)
    {
        var action = typeof(RiskIndexController).GetMethod(name)!;

        Assert.True(await AllowedAsync(Principal(RiskIndexPermissions.View), action));
        Assert.False(await AllowedAsync(Principal("riskmanagement", "assets"), action));
        Assert.False(await AllowedAsync(Principal(), action));
    }
}
