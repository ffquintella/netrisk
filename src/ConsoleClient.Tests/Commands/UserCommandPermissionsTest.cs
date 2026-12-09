using System.Collections.Generic;
using System.Linq;
using ConsoleClient.Commands;
using DAL.Entities;
using JetBrains.Annotations;
using Model.DecisionCycle;
using NSubstitute;
using ServerServices.Interfaces;
using Xunit;

namespace ConsoleClient.Tests.Commands;

/// <summary>
/// Stage 9.9 (S50 R10) — the first administrator is created here with "every permission". From schema 98 on, every
/// permission includes the third-line marker, which restricts rather than grants: swept up with the rest it would make
/// that administrator read-only on every write of the API. The bulk grant leaves it out; it is given through the role.
/// </summary>
[TestSubject(typeof(UserCommand))]
public class UserCommandPermissionsTest
{
    private static IPermissionsService Permissions()
    {
        var service = Substitute.For<IPermissionsService>();
        service.GetAllPermissions().Returns(new List<Permission>
        {
            new() { Id = 16, Key = "riskmanagement", Name = "Risk management", Description = "" },
            new() { Id = 17, Key = "submit_risks", Name = "Submit risks", Description = "" },
            new() { Id = 99, Key = ThirdLineAssurance.PermissionKey, Name = "Third line", Description = "" }
        });
        service.GetDefaultPermissions().Returns(new List<Permission>
        {
            new() { Id = 17, Key = "submit_risks", Name = "Submit risks", Description = "" }
        });
        return service;
    }

    /// <summary>An administrator gets every permission but the third-line marker.</summary>
    [Fact]
    public void TestAnAdministratorGetsEverythingButTheThirdLineMarker()
    {
        var granted = UserCommand.InitialPermissions(admin: true, Permissions());

        Assert.Equal(new[] { "riskmanagement", "submit_risks" }, granted.Select(p => p.Key));
    }

    /// <summary>Anyone else gets the defaults, as before.</summary>
    [Fact]
    public void TestEveryoneElseGetsTheDefaults() =>
        Assert.Equal(new[] { "submit_risks" }, UserCommand.InitialPermissions(admin: false, Permissions()).Select(p => p.Key));

    /// <summary>
    /// T410 (S58): nor <c>global_scope</c>. The administrator is global already; a direct grant would keep them global
    /// after the admin flag is taken away.
    /// </summary>
    [Fact]
    public void TestAnAdministratorIsNotGivenGlobalScopeByTheBulkGrant()
    {
        var service = Permissions();
        service.GetAllPermissions().Returns(new List<Permission>
        {
            new() { Id = 16, Key = "riskmanagement", Name = "Risk management", Description = "" },
            new() { Id = 98, Key = Model.Entities.GlobalScopePermission.PermissionKey, Name = "Global", Description = "" },
            new() { Id = 99, Key = ThirdLineAssurance.PermissionKey, Name = "Third line", Description = "" }
        });

        Assert.Equal(new[] { "riskmanagement" }, UserCommand.InitialPermissions(admin: true, service).Select(p => p.Key));
    }

    /// <summary>
    /// T463 (S40 §11.4.1): nor <c>risk_index_exceptional_publish</c>. It counts only as a deliberate, direct grant; the
    /// first administrator's "every permission" would otherwise hand them the approval without the rite.
    /// </summary>
    [Fact]
    public void TestAnAdministratorIsNotGivenTheExceptionalPublishPermissionByTheBulkGrant()
    {
        var service = Permissions();
        service.GetAllPermissions().Returns(new List<Permission>
        {
            new() { Id = 16, Key = "riskmanagement", Name = "Risk management", Description = "" },
            new() { Id = 97, Key = Model.Entities.ExceptionalPublishPermission.PermissionKey, Name = "Exception", Description = "" },
            new() { Id = 98, Key = Model.Entities.GlobalScopePermission.PermissionKey, Name = "Global", Description = "" },
            new() { Id = 99, Key = ThirdLineAssurance.PermissionKey, Name = "Third line", Description = "" }
        });

        Assert.Equal(new[] { "riskmanagement" }, UserCommand.InitialPermissions(admin: true, service).Select(p => p.Key));
    }

    /// <summary>The key's own bulk-grant rule: it alone is excluded.</summary>
    [Fact]
    public void TestOnlyTheExceptionalPublishKeyIsExcludedByItsRule()
    {
        Assert.False(Model.Entities.ExceptionalPublishPermission.IsBulkGrantable(Model.Entities.ExceptionalPublishPermission.PermissionKey));
        Assert.True(Model.Entities.ExceptionalPublishPermission.IsBulkGrantable("risk_index_approve"));
        Assert.True(Model.Entities.ExceptionalPublishPermission.IsBulkGrantable(null));
    }

    /// <summary>
    /// T496 (S66): nor <c>risk_administrator</c>. The governance override is never implied by administration, so the first
    /// administrator's "every permission" must not hand it over.
    /// </summary>
    [Fact]
    public void TestAnAdministratorIsNotGivenTheRiskAdministratorPermissionByTheBulkGrant()
    {
        var service = Permissions();
        service.GetAllPermissions().Returns(new List<Permission>
        {
            new() { Id = 16, Key = "riskmanagement", Name = "Risk management", Description = "" },
            new() { Id = 17, Key = "close_risks", Name = "Close risks", Description = "" },
            new() { Id = 96, Key = Model.Entities.RiskAdministratorPermission.PermissionKey, Name = "Risk admin", Description = "" }
        });

        Assert.Equal(new[] { "riskmanagement", "close_risks" },
            UserCommand.InitialPermissions(admin: true, service).Select(p => p.Key));
        Assert.False(Model.Entities.RiskAdministratorPermission.IsBulkGrantable(Model.Entities.RiskAdministratorPermission.PermissionKey));
        Assert.True(Model.Entities.RiskAdministratorPermission.IsBulkGrantable("close_risks"));
    }

    /// <summary>The rule itself: the marker is the only key no bulk grant may include.</summary>
    [Fact]
    public void TestOnlyTheMarkerIsExcludedFromBulkGrants()
    {
        Assert.False(ThirdLineAssurance.IsBulkGrantable(ThirdLineAssurance.PermissionKey));
        Assert.True(ThirdLineAssurance.IsBulkGrantable("riskmanagement"));
        Assert.True(ThirdLineAssurance.IsBulkGrantable(null));
    }
}
