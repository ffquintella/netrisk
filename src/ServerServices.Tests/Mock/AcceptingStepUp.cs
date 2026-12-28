using System.Threading;
using System.Threading.Tasks;
using ServerServices.Auth;

namespace ServerServices.Tests.Mock;

/// <summary>
/// An administrator whose security key always answers, for the tests about what an approval does once it is made. The step
/// itself — who is asked, and every way a proof is refused — is <c>PluginApprovalStepUpTest</c>'s, on the real service.
/// </summary>
public sealed class AcceptingStepUp : ISecurityKeyStepUpService
{
    public Task<StepUpChallenge?> BeginAsync(StepUpParty party, StepUpAction action, CancellationToken cancellationToken = default) =>
        Task.FromResult<StepUpChallenge?>(new StepUpChallenge("proof", "{}", 300));

    public Task<StepUpOutcome> RedeemAsync(StepUpParty party, StepUpAction action, string? proofId, string? assertionJson,
        CancellationToken cancellationToken = default) => Task.FromResult(StepUpOutcome.Accepted);
}
