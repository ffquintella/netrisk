using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Model.RiskIndex;

namespace Model.Authentication;

/// <summary>
/// A module a user opens and whose records a permission guards. The names are the server's, not the desktop's views: the
/// desktop maps its own <c>AvaliableViews</c> onto these.
/// </summary>
public enum ApplicationModule
{
    Hosts = 1,
    Assessments = 2,
    Risks = 3,
    Entities = 4,
    Vulnerabilities = 5,
    Incidents = 6,
    RiskOverview = 7
}

/// <summary>
/// The permission each module's records need (T610, S79 D3.3): the one table the desktop's <c>ModuleAccess</c> enables
/// buttons by and the host's plugin data reader decides reads by, so a plugin can never reach a module that the same user
/// could not open. The API's controllers carry the keys in their attributes;
/// <c>API.Tests/Security/ModulePermissionPolicyTest</c> pins them to this table.
/// </summary>
public static class ModulePermissions
{
    public const string Hosts = "hosts";
    public const string Assessments = "assessments";
    public const string Risks = "riskmanagement";
    public const string Entities = "asset";
    public const string Vulnerabilities = "vulnerabilities";
    public const string Incidents = "incident_management";
    public const string RiskOverview = RiskIndexPermissions.View;

    /// <summary>Every module and its permission. There is no default: a module that is missing here is a defect.</summary>
    public static readonly IReadOnlyDictionary<ApplicationModule, string> All =
        new ReadOnlyDictionary<ApplicationModule, string>(new Dictionary<ApplicationModule, string>
        {
            [ApplicationModule.Hosts] = Hosts,
            [ApplicationModule.Assessments] = Assessments,
            [ApplicationModule.Risks] = Risks,
            [ApplicationModule.Entities] = Entities,
            [ApplicationModule.Vulnerabilities] = Vulnerabilities,
            [ApplicationModule.Incidents] = Incidents,
            [ApplicationModule.RiskOverview] = RiskOverview
        });

    /// <summary>The permission <paramref name="module"/> needs; throws for a value the table does not list.</summary>
    public static string For(ApplicationModule module) =>
        All.TryGetValue(module, out var permission)
            ? permission
            : throw new ArgumentOutOfRangeException(nameof(module), module, "No permission is declared for this module.");
}
