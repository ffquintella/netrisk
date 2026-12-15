using System.Security.Claims;
using JetBrains.Annotations;
using Model.Findings;
using ServerServices.Security;
using Xunit;

namespace ServerServices.Tests.Security;

/// <summary>
/// S69, T528: who may write a shared findings view — the rule <c>PermissionAuthorizationHandler</c> applies to every
/// <c>[PermissionAuthorize]</c> (the <c>Admin</c> role claim or the permission claim), and nobody without a principal.
/// </summary>
[TestSubject(typeof(FindingFilterViewAccess))]
public class FindingFilterViewAccessTest
{
    private static ClaimsPrincipal Principal(params Claim[] claims) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "user"), .. claims], "Bearer"));

    [Fact]
    public void TestThePermissionClaimMayShare() =>
        Assert.True(FindingFilterViewAccess.MayShare(Principal(new Claim("Permission", FindingFilterViewRules.SharePermission))));

    [Fact]
    public void TestTheAdminRoleMayShare() =>
        Assert.True(FindingFilterViewAccess.MayShare(Principal(new Claim(ClaimTypes.Role, "Admin"))));

    /// <summary>
    /// The role named Administrator carries the permission as a claim (Data/132.sql grants it); the role name alone is
    /// not the Admin flag, exactly as for every <c>[PermissionAuthorize]</c>.
    /// </summary>
    [Fact]
    public void TestTheAdministratorRoleNameAloneMayNotShare() =>
        Assert.False(FindingFilterViewAccess.MayShare(Principal(new Claim(ClaimTypes.Role, "Administrator"))));

    [Fact]
    public void TestReadingFindingsIsNotSharing() =>
        Assert.False(FindingFilterViewAccess.MayShare(Principal(new Claim("Permission", "vulnerabilities"),
            new Claim("Permission", "vulnerabilities_update"))));

    [Fact]
    public void TestNoPrincipalMayNotShare() => Assert.False(FindingFilterViewAccess.MayShare(null));
}
