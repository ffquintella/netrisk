using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using ClientServices.Interfaces;
using GUIClient.Tools.Filtering;
using Microsoft.Extensions.Localization;
using Model.Authentication;
using NSubstitute;

namespace GUIClient.Tests.Tools.Filtering;

/// <summary>
/// The client's real neutral strings, read from <c>GUIClient/Resources/Localization.resx</c> — so a chip's wording is
/// asserted as a user reads it, and a key with no string shows up as its own name.
/// </summary>
internal sealed class ResxLocalizer : IStringLocalizer
{
    private static readonly Lazy<Dictionary<string, string>> Strings = new(Load);

    public LocalizedString this[string name] =>
        Strings.Value.TryGetValue(name, out var value)
            ? new LocalizedString(name, value)
            : new LocalizedString(name, name, resourceNotFound: true);

    public LocalizedString this[string name, params object[] arguments] =>
        new(name, string.Format(this[name].Value, arguments));

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) =>
        Strings.Value.Select(s => new LocalizedString(s.Key, s.Value));

    private static Dictionary<string, string> Load()
    {
        var path = Path.Combine(RepoRoot(), "src", "GUIClient", "Resources", "Localization.resx");
        return XDocument.Load(path).Root!.Elements("data")
            .Where(d => d.Attribute("name") is not null)
            .GroupBy(d => d.Attribute("name")!.Value)
            .ToDictionary(g => g.Key, g => g.First().Element("value")?.Value ?? string.Empty, StringComparer.Ordinal);
    }

    private static string RepoRoot([CallerFilePath] string thisFile = "")
    {
        var directory = new FileInfo(thisFile).Directory;
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

/// <summary>The client's local key/value store, in memory.</summary>
internal sealed class InMemoryConfiguration : IMutableConfigurationService
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public bool IsInitialized => true;

    public void Initialize() { }

    public string? GetConfigurationValue(string name) => Values.GetValueOrDefault(name);

    public Task<string?> GetConfigurationValueAsync(string name) => Task.FromResult(Values.GetValueOrDefault(name));

    public void SetConfigurationValue(string name, string value) => Values[name] = value;

    public void RemoveConfigurationValue(string name) => Values.Remove(name);

    public void SaveAuthenticatedUser(AuthenticatedUserInfo user) { }

    public AuthenticatedUserInfo? GetAuthenticatedUser() => null;
}

internal static class FilterHelperFixture
{
    public static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    public const string StateKey = "vulnerabilityFilter";

    public static FilterHelperViewModel Create(IFilterHelperBackend backend, InMemoryConfiguration configuration) =>
        new(new ResxLocalizer(), FindingFilterFields.Catalog, FindingQuickFilters.All, backend, configuration, StateKey,
            "vulnerabilities", () => Now);

    /// <summary>A backend that lists no views and answers no facets, as a substitute.</summary>
    public static IFilterHelperBackend EmptyBackend()
    {
        var backend = Substitute.For<IFilterHelperBackend>();
        backend.GetViewsAsync().Returns(Task.FromResult<List<Model.Findings.FindingFilterViewDto>?>([]));
        backend.GetFacetsAsync(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(Task.FromResult<List<Model.Findings.FindingFacet>?>([]));
        return backend;
    }

    public static AuthenticatedUserInfo Analyst(params string[] extra) => new()
    {
        UserName = "analyst", UserId = 7, UserRole = "User",
        UserPermissions = ["vulnerabilities", ..extra]
    };

    public static AuthenticatedUserInfo ThirdLine() => new()
    {
        UserName = "auditor", UserId = 9, UserRole = "User",
        UserPermissions = ["vulnerabilities", Model.DecisionCycle.ThirdLineAssurance.PermissionKey]
    };

    public static AuthenticatedUserInfo Administrator() => new()
    {
        UserName = "admin", UserId = 1, UserRole = "Admin", IsAdmin = true, UserPermissions = []
    };
}
