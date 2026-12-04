using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using API.Controllers;
using API.Security;
using API.Tests.Mock;
using DAL.Entities;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Model.Exceptions;
using Model.Risks;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace API.Tests.APITests;

[TestSubject(typeof(RisksController))]
public class RisksControllerTest: BaseControllerTest
{
    private readonly RisksController _risksController;

    public RisksControllerTest()
    {
        _risksController = _serviceProvider.GetRequiredService<RisksController>();
    }
    
    // Add tests here


    [Fact]
    public async Task TestGetOpenVulnerabilities()
    {
        // Arrange

        // Act
        var result = await _risksController.GetOpenVulnerabilities(1);
        
        // Assert
        Assert.NotNull(result);
        
        Assert.IsType<OkObjectResult>(result.Result);

        var okResult = (OkObjectResult)result.Result;
        
        var resultList = (List<Vulnerability>)okResult.Value;

        Assert.NotNull(resultList);
        Assert.Equal(2, resultList.Count);
    }

    [Fact]
    public async Task TestGetIncidentResponsePlan()
    {
        
        var result = await  _risksController.GetIncidentResponsePlan(1);

        Assert.NotNull(result);
        
        Assert.IsType<OkObjectResult>(result.Result);
        
        var okResult = (OkObjectResult)result.Result;
        var resultObj = (IncidentResponsePlan)okResult.Value;
        
        Assert.NotNull(resultObj);
        Assert.Equal(1, resultObj.Id);
    }

    [Fact]
    public async Task TestAssocianteRiskToIncidentResponsePlan()
    {
        var result = await _risksController.AssocianteRiskToIncidentResponsePlan(10,1);
        Assert.IsType<NotFoundResult>(result);
        
        result = await _risksController.AssocianteRiskToIncidentResponsePlan(1,100);
        Assert.IsType<NotFoundResult>(result);
        
        result = await _risksController.AssocianteRiskToIncidentResponsePlan(1,1);
        Assert.IsType<OkResult>(result);

    }

    /// <summary>
    /// M72 D5 (T465): the closure's author and date are the server's, not the body's. Before the fix
    /// <c>POST /Risks/{id}/Closure</c> stored whatever <c>UserId</c> and <c>ClosureDate</c> the client sent, so any
    /// caller with the close permission could write a closure in another user's name and at any date.
    /// The caller here is the mocked authenticated user (<c>testUser</c>, <c>Value = 1</c>).
    /// </summary>
    [Fact]
    public async Task TestCloseRiskStampsTheCallerNotTheBodyUser()
    {
        const int forgedUserId = 99;
        var forgedDate = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var risksService = Substitute.For<IRisksService>();
        risksService.GetRisk(5).Returns(new Risk
        {
            Id = 5, Subject = "Risk 5", Status = RiskHelper.GetRiskStatusName(RiskStatus.MitigationPlanned),
            ReferenceId = "REF-5", Assessment = "a", Notes = "n", RiskCatalogMapping = "", ThreatCatalogMapping = ""
        });
        risksService.CreateRiskClosure(Arg.Any<Closure>()).Returns(call => call.Arg<Closure>());

        var controller = ResolveController<RisksController>(s => s.AddSingleton(risksService));

        var before = DateTime.UtcNow;
        var result = await controller.CloseRisk(5, new Closure
        {
            // The body's Id is the caller's too: int.MaxValue would exhaust AUTO_INCREMENT, an existing id is a 500.
            Id = int.MaxValue, RiskId = 5, CloseReason = 1, Note = "done", UserId = forgedUserId, ClosureDate = forgedDate
        });
        var after = DateTime.UtcNow;

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var stored = Assert.IsType<Closure>(ok.Value);
        Assert.Equal(1, stored.UserId);
        Assert.NotEqual(forgedUserId, stored.UserId);
        Assert.InRange(stored.ClosureDate, before, after);
        Assert.Equal(DateTimeKind.Utc, stored.ClosureDate.Kind);

        // What reached the service is what is persisted: the stamp is applied before the write, not on the reply.
        risksService.Received(1).CreateRiskClosure(Arg.Is<Closure>(c =>
            c.UserId == 1 && c.ClosureDate >= before && c.ClosureDate <= after));
        // The identity is the database's to generate: zero reaches the service whatever the body said.
        risksService.Received(1).CreateRiskClosure(Arg.Is<Closure>(c => c.Id == 0));
        Assert.Equal(0, stored.Id);
    }

    // --- M72 D6 (T465/T467): the risk that supersedes a closed one -----------------------------------------------

    private const int Closing = 5;
    private const int OpenSuccessor = 6;
    private const int ClosedSuccessor = 7;
    private const int MissingSuccessor = 8;
    private const int InvisibleSuccessor = 9;
    private const int OutOfScopeSuccessor = 10;

    private static Risk RiskRow(int id, RiskStatus status) => new()
    {
        Id = id, Subject = $"Risk {id}", Status = RiskHelper.GetRiskStatusName(status), ReferenceId = $"REF-{id}",
        Assessment = "a", Notes = "n", RiskCatalogMapping = "", ThreatCatalogMapping = ""
    };

    /// <summary>
    /// A service where risk 5 is the one being closed, 6 an open successor and 7 a closed one. 8 does not exist. For a
    /// caller who is not an administrator the controller reads through <c>GetUserRisk</c>, as <c>GET /Risks/{id}</c>
    /// does: 9 exists but is not the caller's (<c>UserNotAuthorizedException</c>) and 10 is outside the caller's entity
    /// scope, which the scoped context reports as not found (<c>RisksServiceInMemoryTest.TestARiskOutsideTheCallerScopeIsNotFound</c>).
    /// </summary>
    private static IRisksService SupersedingRisks()
    {
        var risks = Substitute.For<IRisksService>();
        risks.GetRisk(Closing).Returns(RiskRow(Closing, RiskStatus.MitigationPlanned));
        risks.GetRisk(OpenSuccessor).Returns(RiskRow(OpenSuccessor, RiskStatus.MitigationPlanned));
        risks.GetRisk(ClosedSuccessor).Returns(RiskRow(ClosedSuccessor, RiskStatus.Closed));
        risks.GetRisk(MissingSuccessor).Returns(_ => throw new DataNotFoundException("Risk", "8"));
        risks.GetUserRisk(Arg.Any<User>(), OpenSuccessor).Returns(RiskRow(OpenSuccessor, RiskStatus.MitigationPlanned));
        risks.GetUserRisk(Arg.Any<User>(), MissingSuccessor).Returns(_ => throw new DataNotFoundException("Risk", "8"));
        risks.GetUserRisk(Arg.Any<User>(), InvisibleSuccessor)
            .Returns(_ => throw new UserNotAuthorizedException("testUser", 1, "risks"));
        risks.GetUserRisk(Arg.Any<User>(), OutOfScopeSuccessor).Returns(_ => throw new DataNotFoundException("Risk", "10"));
        risks.CreateRiskClosure(Arg.Any<Closure>()).Returns(call => call.Arg<Closure>());
        return risks;
    }

    private static Closure ClosureOf(int supersededBy) => new()
    {
        RiskId = Closing, CloseReason = 1, Note = "replaced", SupersededByRiskId = supersededBy
    };

    private static string Refusal(ActionResult<Closure> result)
    {
        var refused = Assert.IsType<UnprocessableEntityObjectResult>(result.Result);
        return JsonSerializer.Serialize(refused.Value);
    }

    private static string ErrorOf(string refusal) =>
        JsonDocument.Parse(refusal).RootElement.GetProperty("error").GetString()!;

    private static async Task AssertNothingWrittenAsync(IRisksService risks)
    {
        risks.DidNotReceiveWithAnyArgs().CreateRiskClosure(default!);
        risks.DidNotReceiveWithAnyArgs().DeleteRiskClosure(default);
        await risks.DidNotReceiveWithAnyArgs().SaveRiskAsync(default!);
        risks.DidNotReceiveWithAnyArgs().SaveRisk(default!);
    }

    /// <summary>
    /// The superseding risk must be another risk, one that exists and that the caller can see, and one that is not
    /// closed. A missing risk, a risk that is not the caller's and a risk outside the caller's entity scope are refused
    /// with the very same answer, so the refusal is not an oracle for which risk ids exist. Every refusal happens
    /// before anything is written.
    /// </summary>
    [Fact]
    public async Task TestSupersededByRefusesSelfMissingClosedAndOutOfScopeRisks()
    {
        var admin = SupersedingRisks();
        var asAdmin = ResolveController<RisksController>(s => s.AddSingleton(admin));

        Assert.Equal("superseded_by_self", ErrorOf(Refusal(await asAdmin.CloseRisk(Closing, ClosureOf(Closing)))));
        Assert.Equal("superseded_by_closed", ErrorOf(Refusal(await asAdmin.CloseRisk(Closing, ClosureOf(ClosedSuccessor)))));
        var missing = Refusal(await asAdmin.CloseRisk(Closing, ClosureOf(MissingSuccessor)));
        Assert.Equal("superseded_by_unavailable", ErrorOf(missing));
        await AssertNothingWrittenAsync(admin);

        var analyst = SupersedingRisks();
        var asAnalyst = ResolveController<RisksController>(s =>
        {
            s.AddSingleton(analyst);
            s.AddSingleton(MockedNonAdminUsersService.Build());
        });

        var missingForAnalyst = Refusal(await asAnalyst.CloseRisk(Closing, ClosureOf(MissingSuccessor)));
        var invisible = Refusal(await asAnalyst.CloseRisk(Closing, ClosureOf(InvisibleSuccessor)));
        var outOfScope = Refusal(await asAnalyst.CloseRisk(Closing, ClosureOf(OutOfScopeSuccessor)));

        Assert.Equal(missing, missingForAnalyst);
        Assert.Equal(missing, invisible);
        Assert.Equal(missing, outOfScope);
        Assert.Equal("superseded_by_self", ErrorOf(Refusal(await asAnalyst.CloseRisk(Closing, ClosureOf(Closing)))));

        // The non-administrator's reads went through the caller's visibility, never the unrestricted lookup.
        analyst.DidNotReceive().GetRisk(InvisibleSuccessor);
        analyst.DidNotReceive().GetRisk(OutOfScopeSuccessor);
        await AssertNothingWrittenAsync(analyst);
    }

    /// <summary>
    /// The happy path: an open risk the caller can see is stored as the successor. The navigation a body could carry
    /// is dropped before the write, so only the id reaches the store — a request cannot hand EF a risk graph.
    /// </summary>
    [Fact]
    public async Task TestSupersededByAcceptsAnOpenRiskTheCallerCanSee()
    {
        var risks = SupersedingRisks();
        var controller = ResolveController<RisksController>(s =>
        {
            s.AddSingleton(risks);
            s.AddSingleton(MockedNonAdminUsersService.Build());
        });

        var body = ClosureOf(OpenSuccessor);
        body.SupersededByRisk = RiskRow(99, RiskStatus.New);

        var result = await controller.CloseRisk(Closing, body);

        var stored = Assert.IsType<Closure>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(OpenSuccessor, stored.SupersededByRiskId);
        risks.Received(1).CreateRiskClosure(Arg.Is<Closure>(c =>
            c.SupersededByRiskId == OpenSuccessor && c.SupersededByRisk == null));
        risks.Received(1).GetUserRisk(Arg.Any<User>(), OpenSuccessor);
    }

    /// <summary>Without a successor nothing extra is read: the field is optional and an absent one changes nothing.</summary>
    [Fact]
    public async Task TestAClosureWithoutASuccessorReadsNoOtherRisk()
    {
        var risks = SupersedingRisks();
        var controller = ResolveController<RisksController>(s => s.AddSingleton(risks));

        var result = await controller.CloseRisk(Closing, new Closure { RiskId = Closing, CloseReason = 1, Note = "done" });

        Assert.IsType<OkObjectResult>(result.Result);
        risks.Received(1).CreateRiskClosure(Arg.Is<Closure>(c => c.SupersededByRiskId == null));
        risks.DidNotReceive().GetRisk(Arg.Is<int>(id => id != Closing));
        risks.DidNotReceiveWithAnyArgs().GetUserRisk(default!, default);
    }

    // --- M72 D6: the response plan link, unlinked by DELETE, both routes behind the plan permission ----------------

    [Fact]
    public async Task TestUnlinkIncidentResponsePlan()
    {
        Assert.IsType<OkResult>(await _risksController.UnlinkIncidentResponsePlan(1));
        Assert.IsType<NotFoundResult>(await _risksController.UnlinkIncidentResponsePlan(10));
    }

    [Fact]
    public async Task TestUnlinkingAPlanRequiresThePlanPermission() =>
        await AssertNeedsRiskManagementAndThePlanPermission(nameof(RisksController.UnlinkIncidentResponsePlan), "DELETE");

    [Fact]
    public async Task TestLinkingAPlanRequiresThePlanPermission() =>
        await AssertNeedsRiskManagementAndThePlanPermission(nameof(RisksController.AssocianteRiskToIncidentResponsePlan),
            "PATCH");

    /// <summary>
    /// Evaluates the policy the framework builds for the action — the class's <c>RequireValidUser</c> combined with
    /// every attribute on the action, exactly as the authorization middleware combines them — against the real
    /// <c>PermissionPolicyProvider</c> and handlers: the risk audience alone is refused, the plan permission alone is
    /// refused, both together are admitted.
    /// </summary>
    private static async Task AssertNeedsRiskManagementAndThePlanPermission(string actionName, string verb)
    {
        var action = typeof(RisksController).GetMethod(actionName)!;
        Assert.Contains(action.GetCustomAttributes<HttpMethodAttribute>(), h => h.HttpMethods.Contains(verb));
        Assert.Empty(action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true));

        var data = typeof(RisksController).GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
            .Cast<IAuthorizeData>()
            .ToList();
        Assert.Contains(data, d => d.Policy == "RequireRiskmanagement");
        Assert.Contains(data, d => d.Policy == "Permissionincident-response-plans");

        var policy = await AuthorizationPolicy.CombineAsync(PolicyProvider(), data);
        Assert.NotNull(policy);

        var authorization = AuthorizationService();
        async Task<bool> Allows(params Claim[] claims)
        {
            var http = new DefaultHttpContext();
            http.Request.Method = verb;
            var user = new ClaimsPrincipal(new ClaimsIdentity(
                claims.Prepend(new Claim(ClaimTypes.Name, "analyst")), "Bearer"));
            return (await authorization.AuthorizeAsync(user, http, policy!)).Succeeded;
        }

        Assert.False(await Allows(new Claim("Permission", "riskmanagement")));
        Assert.False(await Allows(new Claim(ClaimTypes.Role, "Administrator")));
        Assert.False(await Allows(new Claim("Permission", "incident-response-plans")));
        Assert.False(await Allows());

        Assert.True(await Allows(new Claim("Permission", "riskmanagement"), new Claim("Permission", "incident-response-plans")));
        Assert.True(await Allows(new Claim(ClaimTypes.Role, "Administrator"), new Claim(ClaimTypes.Role, "Admin")));
    }

    private static IAuthorizationPolicyProvider PolicyProvider()
    {
        var faceId = Substitute.For<IFaceIDService>();
        faceId.IsFaceIDPluginEnabled().Returns(false);

        var type = typeof(ApiBaseController).Assembly.GetType("API.Security.PermissionPolicyProvider")!;
        return (IAuthorizationPolicyProvider)Activator.CreateInstance(type,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
            faceId, Substitute.For<IPluginsService>())!;
    }

    private static IAuthorizationService AuthorizationService()
    {
        var dal = new InMemoryDalService(Guid.NewGuid().ToString());
        using (var db = dal.GetContext())
        {
            db.Users.Add(new User
            {
                Value = 1, Enabled = true, Name = "analyst", Login = "analyst", Email = "a@x.test", Type = "local",
                Password = "secret"u8.ToArray(), RoleId = 1
            });
            db.SaveChanges();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler>(new ValidUserRequirementHandler(dal));
        services.AddSingleton<IAuthorizationHandler>(
            new PermissionAuthorizationHandler(NullLogger<PermissionAuthorizationHandler>.Instance));
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }
}
