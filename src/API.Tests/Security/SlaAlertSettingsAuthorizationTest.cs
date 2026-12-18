using System.Linq;
using System.Reflection;
using API.Controllers;
using API.Security;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace API.Tests.Security;

/// <summary>
/// T666: anyone who can see the register may read the deadline alert threshold, like the SLA policy rows; changing it
/// needs <c>configuration</c> on top, because switching the alert off silences every owner. Pinned by reflection;
/// ASP.NET Core requires every policy on the class and the action, so the write needs both permissions.
/// </summary>
[TestSubject(typeof(SlaConfigurationsController))]
public class SlaAlertSettingsAuthorizationTest
{
    private static MethodInfo Action(string name) =>
        typeof(SlaConfigurationsController).GetMethod(name, BindingFlags.Instance | BindingFlags.Public)!;

    [Fact]
    public void TestTheControllerRequiresTheRegisterPermission()
    {
        var attribute = Assert.Single(typeof(SlaConfigurationsController)
            .GetCustomAttributes<PermissionAuthorizeAttribute>(inherit: true));

        Assert.Equal("vulnerabilities", attribute.Permission);
    }

    [Fact]
    public void TestTheReadAddsNothingAndAllowsNoAnonymousCaller()
    {
        var read = Action(nameof(SlaConfigurationsController.GetAlertSettings));

        Assert.Empty(read.GetCustomAttributes<AuthorizeAttribute>(inherit: false));
        Assert.Empty(read.GetCustomAttributes<AllowAnonymousAttribute>(inherit: false));
    }

    [Fact]
    public void TestTheWriteRequiresTheConfigurationPermission()
    {
        var write = Action(nameof(SlaConfigurationsController.SetAlertSettings));

        Assert.Empty(write.GetCustomAttributes<AllowAnonymousAttribute>(inherit: false));
        var only = Assert.Single(write.GetCustomAttributes<AuthorizeAttribute>(inherit: false));
        Assert.Equal("configuration", Assert.IsType<PermissionAuthorizeAttribute>(only).Permission);
    }
}
