using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using ClientServices.Interfaces;
using DAL.Enums;
using Model.Findings;

namespace GUIClient.Tests.Tools.ApiTokens;

/// <summary>
/// The token screens' fixtures (T592): the shipped resource files read as the desktop's localizer reads them, so a test
/// asserts the English a user sees and a missing key shows as its own name, and invented tokens and catalogues.
/// </summary>
internal static class ApiTokenTestSupport
{
    public static readonly string[] ResourceFiles = ["Localization.resx", "Localization.en-US.resx", "Localization.pt-BR.resx"];

    public static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Resources = new(Load);

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        var directory = new FileInfo(ThisFile()).Directory!;
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "src"))) directory = directory.Parent;

        var folder = Path.Combine(directory!.FullName, "src", "GUIClient", "Resources");
        return ResourceFiles.ToDictionary(f => f, f => XDocument.Load(Path.Combine(folder, f)).Root!.Elements("data")
            .Where(d => d.Attribute("name") != null)
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")?.Value ?? string.Empty,
                StringComparer.Ordinal));
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    /// <summary>The neutral resource, as <c>IStringLocalizer</c> answers: the key itself when it is missing.</summary>
    public static string English(string key) =>
        Resources.Value["Localization.resx"].TryGetValue(key, out var value) ? value : key;

    /// <summary>Whether <paramref name="key"/> is declared with a value in <paramref name="file"/>.</summary>
    public static bool Declares(string file, string key) =>
        Resources.Value[file].TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

    public static ApiTokenSummary Token(int id = 1, ApiTokenState? state = ApiTokenState.Active, string name = "cmdb-sync",
        bool legacy = false, params string[] scopes) => new()
    {
        Id = id, Name = name, KeyId = "3f9c1a2b", Scopes = scopes.Length == 0 ? ["hosts:read"] : scopes, UserId = 7,
        UserLogin = "svc-cmdb", UserName = "Service CMDB", CreatedById = 1, CreatedByLogin = "admin",
        CreatedAt = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc), ExpiresAt = Now.AddDays(41),
        InheritsUserPermissions = legacy, State = state, IsUsable = state is ApiTokenState.Active or ApiTokenState.ExpiringSoon,
        RevokedAt = state == ApiTokenState.Revoked ? Now.AddDays(-1) : null,
        RevocationReason = state == ApiTokenState.Revoked ? ApiTokenRevocationReason.Manual : null,
        DelegatedPermissions = legacy ? [] : ["hosts"], EffectivePermissions = legacy ? [] : ["hosts"],
        DormantPermissions = []
    };

    /// <summary>The offered part of the real catalogue, as <c>GET /ApiTokens/scope-catalog</c> serves it.</summary>
    public static List<ApiTokenScopeDefinition> Catalog() =>
        ApiTokenScopeCatalog.Entries.Where(e => e.Name != ApiTokenScopes.PluginsSync).ToList();

    /// <summary>What an owner holding <paramref name="keys"/> may delegate, with a 90-day default and 180-day ceiling.</summary>
    public static ApiTokenDelegable Delegable(bool global = false, params string[] keys) => new()
    {
        UserId = 7, GlobalScopeOfferable = global, DefaultLifetimeDays = 90, MaxLifetimeDays = 180, RotationOverlapHours = 24,
        Permissions = keys.Select(k => new ApiTokenDelegablePermission { Key = k, Name = k }).ToList()
    };
}
