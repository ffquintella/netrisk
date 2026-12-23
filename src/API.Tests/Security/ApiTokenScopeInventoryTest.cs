using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using API.Controllers;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Model.Findings;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T585 (S77 D4): the declarations the confinement reads. Every scope an action declares is one a token can hold, the
/// token administration is closed to tokens, <c>risks:read</c> is declared nowhere (Q3), and every <c>/Systemic/v1</c>
/// action declares exactly one scope and a permission (T588, T589), Whoami pinned on its own.
/// </summary>
[TestSubject(typeof(RequireApiScopeAttribute))]
public class ApiTokenScopeInventoryTest
{
    private static IEnumerable<Type> Controllers() =>
        typeof(ApiBaseController).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t));

    private static IEnumerable<(Type Controller, MethodInfo Action)> Actions() =>
        Controllers().SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
            .Select(m => (c, m)));

    private static List<RequireApiScopeAttribute> Declared(Type controller, MethodInfo action) =>
        controller.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true)).ToList();

    /// <summary>A declared scope no token can be issued with would make its action unreachable, or a typo of another.</summary>
    [Fact]
    public void TestEveryDeclaredScopeIsOneATokenCanHold()
    {
        var unknown = Actions()
            .SelectMany(a => Declared(a.Controller, a.Action).SelectMany(d => d.Scopes)
                .Where(s => !ApiTokenScopes.All.Contains(s, StringComparer.Ordinal))
                .Select(s => $"{a.Controller.Name}.{a.Action.Name}: {s}"))
            .ToList();

        Assert.True(unknown.Count == 0, "Undeclarable scopes:\n  " + string.Join("\n  ", unknown));
        Assert.True(Actions().Count(a => Declared(a.Controller, a.Action).Any(d => d.Scopes.Count > 0)) >= 8);
    }

    /// <summary>A token never manages tokens: the controller carries the bare attribute, which declares no scope.</summary>
    [Fact]
    public void TestTheTokenAdministrationIsClosedToTokens()
    {
        var declared = typeof(ApiTokensController).GetCustomAttributes<RequireApiScopeAttribute>(inherit: true).ToList();

        var bare = Assert.Single(declared);
        Assert.Empty(bare.Scopes);
        Assert.DoesNotContain(Actions().Where(a => a.Controller == typeof(ApiTokensController)),
            a => a.Action.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true).Any(d => d.Scopes.Count > 0));
    }

    /// <summary>
    /// T590 (S77 threat model, "a token minting tokens"): the self-service token controller is closed to tokens the same
    /// way — the bare attribute on the class, no action declaring a scope — and behind <c>api_tokens_own</c>.
    /// </summary>
    [Fact]
    public void TestTheSelfServiceTokenManagementIsClosedToTokens()
    {
        var mine = Assert.Single(Controllers(), c => c.GetCustomAttributes<RouteAttribute>(inherit: true)
            .Any(r => string.Equals(r.Template, "ApiTokens/mine", StringComparison.OrdinalIgnoreCase)));

        var bare = Assert.Single(mine.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true));
        Assert.Empty(bare.Scopes);
        var actions = Actions().Where(a => a.Controller == mine).ToList();
        Assert.True(actions.Count >= 6, $"{mine.Name} has {actions.Count} action(s)");
        Assert.DoesNotContain(actions,
            a => a.Action.GetCustomAttributes<RequireApiScopeAttribute>(inherit: true).Any(d => d.Scopes.Count > 0));
        var permission = Assert.Single(mine.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true));
        Assert.Equal(ApiTokenPolicy.OwnTokensPermission, permission.Permission);
    }

    /// <summary>Q3: <c>risks:read</c> is still parsed but no action declares it, so a token holding it alone reaches nothing.</summary>
    [Fact]
    public void TestNoActionDeclaresRisksRead()
    {
        var declaring = Actions()
            .Where(a => Declared(a.Controller, a.Action).Any(d => d.Scopes.Contains(ApiTokenScopes.RisksRead)))
            .Select(a => $"{a.Controller.Name}.{a.Action.Name}")
            .ToList();

        Assert.True(declaring.Count == 0, "These actions declare risks:read:\n  " + string.Join("\n  ", declaring));
    }

    private static List<Type> SystemicControllers() =>
        Controllers()
            .Where(c => c.GetCustomAttributes<RouteAttribute>(inherit: true)
                .Any(r => r.Template.StartsWith("Systemic/v1", StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>
    /// Every <c>/Systemic/v1</c> action declares exactly one scope and at least one permission (D6), Whoami and the batch
    /// excepted: each is pinned on its own, by <see cref="TestWhoamiIsOneReadReachableByEverySystemicScopeOnly"/> and
    /// <see cref="TestTheBatchDeclaresBothWriteScopesAndEveryPermissionItsItemsNeed"/>.
    /// </summary>
    [Fact]
    public void TestEverySystemicActionDeclaresOneScopeAndAPermission()
    {
        var systemic = SystemicControllers().Where(c => c != typeof(API.Controllers.Systemic.SystemicWhoamiController) &&
                                                        c != typeof(API.Controllers.Systemic.SystemicBatchController)).ToList();
        var checkedActions = Actions().Where(a => systemic.Contains(a.Controller)).ToList();

        // D6 rows 1-11: six entity actions and five host actions, plus S82 D1.5's upserts by external identity of an
        // entity (T681) and of a host (T682), and D4's four link actions (T686, T687); an exemption that swallowed them
        // would pass vacuously.
        Assert.Equal(17, checkedActions.Count);
        foreach (var (controller, action) in checkedActions)
        {
            var scopes = Declared(controller, action).SelectMany(d => d.Scopes).Distinct().ToList();
            Assert.True(scopes.Count == 1, $"{controller.Name}.{action.Name} declares {scopes.Count} scope(s)");
            Assert.True(controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                    .Concat(action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)).Any(),
                $"{controller.Name}.{action.Name} declares no permission");
        }
    }

    /// <summary>
    /// T686, T687 (S82 D4, Q1): the four link actions declare <c>entities:links</c> and nothing else — never
    /// <c>entities:write</c>, so a token that keeps descriptive data cannot link people — and the entity permissions.
    /// </summary>
    [Fact]
    public void TestTheLinkActionsDeclareOnlyTheLinkScope()
    {
        var controller = typeof(API.Controllers.Systemic.SystemicEntitiesController);
        var links = Actions().Where(a => a.Controller == controller && Declared(a.Controller, a.Action)
            .Any(d => d.Scopes.Contains(ApiTokenScopes.EntitiesLinks))).ToList();

        Assert.Equal(["AddApplications", "AddResponsible", "RemoveApplications", "RemoveResponsible"],
            links.Select(a => a.Action.Name).Order().ToList());
        foreach (var (_, action) in links)
        {
            Assert.Equal([ApiTokenScopes.EntitiesLinks], Declared(controller, action).SelectMany(d => d.Scopes).ToList());
            Assert.Equal(["asset", Model.Entities.EntityPermissions.Manage],
                controller.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                    .Concat(action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true))
                    .Select(p => p.Permission).Order().ToList());
        }
        // Whoami, pinned below, is the one read every systemic scope reaches; no write admits both.
        Assert.DoesNotContain(Actions().Where(a => a.Controller != typeof(API.Controllers.Systemic.SystemicWhoamiController)),
            a => Declared(a.Controller, a.Action)
                .Any(d => d.Scopes.Contains(ApiTokenScopes.EntitiesLinks) && d.Scopes.Contains(ApiTokenScopes.EntitiesWrite)));
    }

    /// <summary>
    /// T691 (S82 D7): the batch is one POST declaring <c>entities:write</c> and <c>hosts:write</c> as two attributes of one
    /// scope each (an AND: a token needs both), never the link scope, and exactly the permissions its four single routes
    /// declare together, written out here by hand. Each operation maps to the single route it stands for.
    /// </summary>
    [Fact]
    public void TestTheBatchDeclaresBothWriteScopesAndEveryPermissionItsItemsNeed()
    {
        var batch = typeof(API.Controllers.Systemic.SystemicBatchController);
        var (_, action) = Assert.Single(Actions(), a => a.Controller == batch);

        Assert.IsType<HttpPostAttribute>(Assert.Single(action.GetCustomAttributes<HttpMethodAttribute>(inherit: true)));
        var declared = Declared(batch, action);
        Assert.Equal(2, declared.Count);
        Assert.All(declared, d => Assert.Single(d.Scopes));
        Assert.Equal([ApiTokenScopes.EntitiesWrite, ApiTokenScopes.HostsWrite],
            declared.SelectMany(d => d.Scopes).Order().ToList());
        Assert.Equal(["asset", Model.Entities.EntityPermissions.Manage, "hosts", "hosts_create"],
            batch.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true)
                .Concat(action.GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true))
                .Select(p => p.Permission).Order().ToList());

        var routes = API.Controllers.Systemic.SystemicBatchAuthorization.SingleRoutes;
        Assert.Equal(("SystemicEntitiesController", "UpsertByExternal"),
            (routes[ServerServices.Systemic.SystemicBatchOp.PutEntity].DeclaringType!.Name, routes[ServerServices.Systemic.SystemicBatchOp.PutEntity].Name));
        Assert.Equal(("SystemicEntitiesController", "Update"),
            (routes[ServerServices.Systemic.SystemicBatchOp.PatchEntity].DeclaringType!.Name, routes[ServerServices.Systemic.SystemicBatchOp.PatchEntity].Name));
        Assert.Equal(("SystemicHostsController", "UpsertByExternal"),
            (routes[ServerServices.Systemic.SystemicBatchOp.PutHost].DeclaringType!.Name, routes[ServerServices.Systemic.SystemicBatchOp.PutHost].Name));
        Assert.Equal(("SystemicHostsController", "Update"),
            (routes[ServerServices.Systemic.SystemicBatchOp.PatchHost].DeclaringType!.Name, routes[ServerServices.Systemic.SystemicBatchOp.PatchHost].Name));
        Assert.Equal(["asset", Model.Entities.EntityPermissions.Manage],
            API.Controllers.Systemic.SystemicBatchAuthorization.Permissions(ServerServices.Systemic.SystemicBatchOp.PutEntity).Order().ToList());
        Assert.Equal(["hosts", "hosts_create"],
            API.Controllers.Systemic.SystemicBatchAuthorization.Permissions(ServerServices.Systemic.SystemicBatchOp.PatchHost).Order().ToList());
        Assert.Equal([ApiTokenScopes.HostsWrite],
            API.Controllers.Systemic.SystemicBatchAuthorization.Scopes(ServerServices.Systemic.SystemicBatchOp.PutHost).SelectMany(s => s.Scopes).ToList());
    }

    /// <summary>
    /// D6 row 12: Whoami is a single GET behind <c>RequireValidUser</c> that names, in one attribute, exactly the scopes a
    /// systemic token can be issued with — never <c>risks:read</c> (Q3) nor <c>plugins:sync</c> (T406) — and nothing
    /// else on the controller widens or narrows it.
    /// </summary>
    [Fact]
    public void TestWhoamiIsOneReadReachableByEverySystemicScopeOnly()
    {
        var whoami = typeof(API.Controllers.Systemic.SystemicWhoamiController);
        var expected = ApiTokenScopes.All.Except([ApiTokenScopes.RisksRead, ApiTokenScopes.PluginsSync]).Order().ToList();

        Assert.Contains(whoami, SystemicControllers());
        var (_, action) = Assert.Single(Actions(), a => a.Controller == whoami);
        Assert.IsType<HttpGetAttribute>(Assert.Single(action.GetCustomAttributes<HttpMethodAttribute>(inherit: true)));
        var declared = Assert.Single(Declared(whoami, action));
        Assert.Equal(expected, declared.Scopes.Order().ToList());
        Assert.Equal(expected, API.Controllers.Systemic.SystemicWhoamiController.Scopes.Order().ToList());
        var authorize = Assert.Single(whoami.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(inherit: true));
        Assert.Equal("RequireValidUser", authorize.Policy);
        Assert.Empty(action.GetCustomAttributes<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>(inherit: true));
    }
}
