using System.Collections.Generic;
using System.Threading.Tasks;
using Model.Plugins;
using NSubstitute;
using ServerServices.Plugins.Approval;

namespace API.Tests.Mock;

/// <summary>
/// T607 (S79 D2): no manifest plugin is waiting and every plugin may be switched on, unless a test says otherwise. The
/// refusal is set to null explicitly: a substitute's default for a string is empty, which would read as a refusal.
/// </summary>
public static class MockedPluginApprovalService
{
    public static IPluginApprovalService Create()
    {
        var approvals = Substitute.For<IPluginApprovalService>();
        approvals.GetEnableRefusalAsync(Arg.Any<string>()).Returns(Task.FromResult<string?>(null));
        approvals.GetPendingAsync().Returns(Task.FromResult<IReadOnlyList<PluginApprovalRequestView>>([]));
        return approvals;
    }
}
