using System;
using System.Collections.Generic;
using System.Linq;
using Model.Entities;
using Model.Plugins;

namespace Model.Findings;

/// <summary>
/// One scope as the catalogue describes it (T587, S77 D2): its description, the permission keys a token holding it must
/// be delegated (<see cref="Required"/>) and the ones it may also be (<see cref="Optional"/>). <see cref="OfferedAtIssuance"/>
/// is false for the system-provisioned plugin-sync scope and for <c>risks:read</c>, which no action declares (Q3).
/// <paramref name="Needs"/> (T719): the scopes a token holding this one must also hold, because this one only widens
/// what they do; empty for every scope but <c>entities:move</c>.
/// </summary>
public sealed record ApiTokenScopeDefinition(
    string Name,
    string DescriptionKey,
    string Description,
    IReadOnlyList<string> Required,
    IReadOnlyList<string> Optional,
    bool OfferedAtIssuance,
    bool DeclaredByNoAction,
    IReadOnlyList<string>? Needs = null)
{
    /// <summary>Every key a token holding this scope may be delegated: required and optional.</summary>
    public IEnumerable<string> Usable => Required.Concat(Optional);

    /// <summary>The scopes that must be granted with this one (T719); never null.</summary>
    public IReadOnlyList<string> NeededScopes => Needs ?? [];
}

/// <summary>
/// What each API token scope means and which permission keys it needs (T587, S77 D2). A delegated token holds only keys
/// its scopes use (D3 rule 2) and every key they require (rule 3); a request naming no keys gets the required ones.
/// </summary>
public static class ApiTokenScopeCatalog
{
    // The permission keys are those the actions declaring each scope demand ([PermissionAuthorize]); global_scope is the
    // one optional key: a delegated token is unrestricted only when it is delegated (D3 rule 4).
    private static readonly string[] OptionalGlobal = [GlobalScopePermission.PermissionKey];

    private static ApiTokenScopeDefinition Offered(string name, string descriptionKey, string description,
        params string[] required) =>
        new(name, descriptionKey, description, required, OptionalGlobal, OfferedAtIssuance: true, DeclaredByNoAction: false);

    public static IReadOnlyList<ApiTokenScopeDefinition> Entries { get; } =
    [
        Offered(ApiTokenScopes.EntitiesRead, "ApiTokenScopeEntitiesReadDesc",
            "List, search and read entities and their hierarchy.", "asset"),
        Offered(ApiTokenScopes.EntitiesWrite, "ApiTokenScopeEntitiesWriteDesc",
            "Create entities and change their descriptive fields.", "asset", EntityPermissions.Manage),
        Offered(ApiTokenScopes.EntitiesLinks, "ApiTokenScopeEntitiesLinksDesc",
            "Add and remove the people responsible for an entity and the applications linked to it.", "asset",
            EntityPermissions.Manage),
        // T719 (S82 D10): the move needs the keys of the write it widens, and the write scope itself.
        Offered(ApiTokenScopes.EntitiesMove, "ApiTokenScopeEntitiesMoveDesc",
            "Move an entity, with everything under it, to another parent inside the token's scope. Needs entities:write.",
            "asset", EntityPermissions.Manage) with { Needs = [ApiTokenScopes.EntitiesWrite] },
        Offered(ApiTokenScopes.HostsRead, "ApiTokenScopeHostsReadDesc",
            "List, search and read hosts and their services.", "hosts"),
        Offered(ApiTokenScopes.HostsWrite, "ApiTokenScopeHostsWriteDesc",
            "Create hosts, change their descriptive fields and add services.", "hosts", "hosts_create"),
        Offered(ApiTokenScopes.VulnerabilitiesRead, "ApiTokenScopeVulnerabilitiesReadDesc",
            "Read findings, including an import's own results.", "vulnerabilities"),
        Offered(ApiTokenScopes.VulnerabilitiesImport, "ApiTokenScopeVulnerabilitiesImportDesc",
            "Upload scan reports and read their results.", "vulnerabilities", "vulnerabilities_create"),
        Offered(ApiTokenScopes.VulnerabilitiesWrite, "ApiTokenScopeVulnerabilitiesWriteDesc",
            "Change a finding's triage status.", "vulnerabilities", "vulnerabilities_update"),
        new(ApiTokenScopes.RisksRead, "ApiTokenScopeRisksReadDesc",
            "Read the risk register. No action declares this scope yet, so a token holding only it reaches nothing.",
            ["riskmanagement"], OptionalGlobal, OfferedAtIssuance: false, DeclaredByNoAction: true),
        new(ApiTokenScopes.PluginsSync, "ApiTokenScopePluginsSyncDesc",
            "Download the plugins the API loaded, for another NetRisk server host. Provisioned by the API itself.",
            [PluginSyncPermissions.Sync], [], OfferedAtIssuance: false, DeclaredByNoAction: false)
    ];

    /// <summary>The entry for <paramref name="scope"/>, or null for a name outside the closed set.</summary>
    public static ApiTokenScopeDefinition? Find(string? scope) =>
        Entries.FirstOrDefault(e => string.Equals(e.Name, scope, StringComparison.OrdinalIgnoreCase));

    /// <summary>The keys <paramref name="scopes"/> require, each once, in the order of the scopes given.</summary>
    public static IReadOnlyList<string> RequiredFor(IEnumerable<string> scopes) =>
        scopes.Select(Find).OfType<ApiTokenScopeDefinition>().SelectMany(e => e.Required)
            .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// T719: each scope in <paramref name="scopes"/> paired with a scope it needs that <paramref name="scopes"/> lacks — for
    /// example <c>("entities:move", "entities:write")</c> — compared without regard to case; empty when nothing is missing.
    /// Issuance refuses such a set (<c>scope_needs_scope</c>) and the issue dialog says so before it is sent.
    /// </summary>
    public static IReadOnlyList<(string Scope, string Needs)> MissingCompanions(IEnumerable<string> scopes)
    {
        var granted = scopes.ToList();
        return granted.Select(Find).OfType<ApiTokenScopeDefinition>()
            .SelectMany(e => e.NeededScopes.Where(n => !granted.Contains(n, StringComparer.OrdinalIgnoreCase))
                .Select(n => (e.Name, n)))
            .Distinct().ToList();
    }

    /// <summary>The keys <paramref name="scopes"/> require or allow, each once.</summary>
    public static IReadOnlyList<string> UsableBy(IEnumerable<string> scopes) =>
        scopes.Select(Find).OfType<ApiTokenScopeDefinition>().SelectMany(e => e.Usable)
            .Distinct(StringComparer.Ordinal).ToList();
}
