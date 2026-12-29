using System;
using System.Linq;
using JetBrains.Annotations;
using Model.Entities;
using Model.Findings;
using Model.Plugins;
using Xunit;

namespace ServerServices.Tests.Systemic;

/// <summary>
/// T587 (S77 D2): every scope has a catalogue entry naming its description and the permission keys it requires and
/// allows, the four systemic scopes need the permissions their module needs, and the parser is unchanged. [R]: seen
/// failing on the code before the change (an empty catalogue).
/// </summary>
[TestSubject(typeof(ApiTokenScopeCatalog))]
public class ApiTokenScopeCatalogTest
{
    /// <summary>[R] One entry per scope a token can hold, each with a description key, a description and a required key.</summary>
    [Fact]
    public void TestEveryScopeHasACompleteEntry()
    {
        Assert.Equal(ApiTokenScopes.All.OrderBy(s => s, StringComparer.Ordinal),
            ApiTokenScopeCatalog.Entries.Select(e => e.Name).OrderBy(s => s, StringComparer.Ordinal));

        foreach (var entry in ApiTokenScopeCatalog.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.DescriptionKey), entry.Name);
            Assert.False(string.IsNullOrWhiteSpace(entry.Description), entry.Name);
            Assert.NotEmpty(entry.Required);
            Assert.Empty(entry.Required.Intersect(entry.Optional));
        }

        Assert.Equal(ApiTokenScopeCatalog.Entries.Count,
            ApiTokenScopeCatalog.Entries.Select(e => e.DescriptionKey).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>[R] The systemic scopes need what their desktop module needs (S77 D2), and only those keys.</summary>
    [Theory]
    [InlineData(ApiTokenScopes.EntitiesRead, "asset")]
    [InlineData(ApiTokenScopes.EntitiesWrite, "asset", EntityPermissions.Manage)]
    [InlineData(ApiTokenScopes.EntitiesLinks, "asset", EntityPermissions.Manage)]
    [InlineData("entities:move", "asset", EntityPermissions.Manage)]
    [InlineData(ApiTokenScopes.HostsRead, "hosts")]
    [InlineData(ApiTokenScopes.HostsWrite, "hosts", "hosts_create")]
    [InlineData(ApiTokenScopes.VulnerabilitiesRead, "vulnerabilities")]
    [InlineData(ApiTokenScopes.VulnerabilitiesImport, "vulnerabilities", "vulnerabilities_create")]
    [InlineData(ApiTokenScopes.VulnerabilitiesWrite, "vulnerabilities", "vulnerabilities_update")]
    [InlineData(ApiTokenScopes.RisksRead, "riskmanagement")]
    [InlineData(ApiTokenScopes.PluginsSync, PluginSyncPermissions.Sync)]
    public void TestEachScopeRequiresItsPermissions(string scope, params string[] required)
    {
        var entry = ApiTokenScopeCatalog.Find(scope);

        Assert.NotNull(entry);
        Assert.Equal(required, entry!.Required);
    }

    /// <summary>[R] Global scope is optional for every scope a person may be issued, and never for the plugin-sync one.</summary>
    [Fact]
    public void TestGlobalScopeIsOptionalExceptForPluginSync()
    {
        foreach (var entry in ApiTokenScopeCatalog.Entries.Where(e => e.Name != ApiTokenScopes.PluginsSync))
            Assert.Equal([GlobalScopePermission.PermissionKey], entry.Optional);

        Assert.Empty(ApiTokenScopeCatalog.Find(ApiTokenScopes.PluginsSync)!.Optional);
    }

    /// <summary>[R] Q3 and S57: <c>risks:read</c> is flagged as declared by no action, and neither it nor plugin sync is offered.</summary>
    [Fact]
    public void TestRisksReadIsFlaggedAndPluginSyncIsNotOffered()
    {
        var risks = ApiTokenScopeCatalog.Find(ApiTokenScopes.RisksRead)!;
        Assert.True(risks.DeclaredByNoAction);
        Assert.False(risks.OfferedAtIssuance);
        Assert.False(ApiTokenScopeCatalog.Find(ApiTokenScopes.PluginsSync)!.OfferedAtIssuance);

        Assert.All(ApiTokenScopeCatalog.Entries.Where(e => e.Name is not (ApiTokenScopes.RisksRead or ApiTokenScopes.PluginsSync)),
            e => Assert.True(e.OfferedAtIssuance && !e.DeclaredByNoAction, e.Name));
    }

    /// <summary>[R] The keys a set of scopes requires and allows, which issuance checks a delegation against.</summary>
    [Fact]
    public void TestRequiredAndUsableKeysOfSeveralScopes()
    {
        string[] scopes = [ApiTokenScopes.HostsWrite, ApiTokenScopes.EntitiesRead];

        Assert.Equal(["hosts", "hosts_create", "asset"], ApiTokenScopeCatalog.RequiredFor(scopes));
        Assert.Equal(["hosts", "hosts_create", GlobalScopePermission.PermissionKey, "asset"],
            ApiTokenScopeCatalog.UsableBy(scopes));
        Assert.Empty(ApiTokenScopeCatalog.RequiredFor(["no:such"]));
    }

    /// <summary>
    /// [R] T719 (S82 D10): <c>entities:move</c> is offered at issuance, declared by an action (Whoami), and needs
    /// <c>entities:write</c> beside it — the only scope that needs another — and the parser keeps it.
    /// </summary>
    [Fact]
    public void TestTheMoveScopeIsOfferedAndNeedsTheWriteScope()
    {
        var move = ApiTokenScopeCatalog.Find("entities:move");

        Assert.NotNull(move);
        Assert.True(move!.OfferedAtIssuance);
        Assert.False(move.DeclaredByNoAction);
        Assert.Equal([ApiTokenScopes.EntitiesWrite], move.NeededScopes);
        Assert.All(ApiTokenScopeCatalog.Entries.Where(e => e.Name != "entities:move"), e => Assert.Empty(e.NeededScopes));
        Assert.Equal([("entities:move", ApiTokenScopes.EntitiesWrite)],
            ApiTokenScopeCatalog.MissingCompanions(["entities:read", "entities:move"]));
        Assert.Empty(ApiTokenScopeCatalog.MissingCompanions(["entities:move", "ENTITIES:WRITE"]));
        Assert.Empty(ApiTokenScopeCatalog.MissingCompanions([ApiTokenScopes.EntitiesWrite]));
        Assert.Equal(["entities:write", "entities:move"], ApiTokenScopes.Parse("entities:write, Entities:Move"));
    }

    /// <summary>The parser is unchanged: it keeps the new names and still drops an unknown one.</summary>
    [Fact]
    public void TestParsingKeepsTheNewScopesAndDropsUnknownNames()
    {
        Assert.Equal([ApiTokenScopes.EntitiesRead, ApiTokenScopes.HostsWrite],
            ApiTokenScopes.Parse("entities:read, HOSTS:WRITE, hosts:admin"));
        Assert.Equal(["hosts:admin"], ApiTokenScopes.Unknown("entities:read,hosts:admin"));
    }
}
